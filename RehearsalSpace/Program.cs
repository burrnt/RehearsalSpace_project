using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;
using RehearsalSpace.Models;
using RehearsalSpace.Services;
using static RehearsalSpace.Services.Rules;
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<IStateStore, SqlStateStore>();
builder.Services.AddSingleton<PasswordHasher<User>>();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.Cookie.Name = "Rehearsal.Session"; o.Cookie.HttpOnly = true; o.Cookie.SameSite = SameSiteMode.Strict; o.ExpireTimeSpan = TimeSpan.FromHours(8); o.SlidingExpiration = true;
    o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; }; o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };
    o.Events.OnValidatePrincipal = c => { var id = c.Principal?.FindFirstValue(ClaimTypes.NameIdentifier); var valid = c.HttpContext.RequestServices.GetRequiredService<IStateStore>().Read(s => s.Users.Any(u => u.Id.ToString() == id && u.Active && u.Role == c.Principal!.FindFirstValue(ClaimTypes.Role))); if (!valid) c.RejectPrincipal(); return Task.CompletedTask; };
});
builder.Services.AddAuthorization();
builder.Services.AddRateLimiter(o => { o.RejectionStatusCode = 429; o.AddPolicy("auth", c => RateLimitPartition.GetFixedWindowLimiter(c.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new FixedWindowRateLimiterOptions { PermitLimit = 12, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })); });
var app = builder.Build();
app.Use(async (c, next) =>
{
    try
    {
        c.Response.Headers["X-Content-Type-Options"] = "nosniff"; c.Response.Headers["X-Frame-Options"] = "DENY"; c.Response.Headers["Referrer-Policy"] = "same-origin";
        c.Response.Headers["Content-Security-Policy"] = "default-src 'self'; style-src 'self'; script-src 'self'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";
        if (c.Request.Path.StartsWithSegments("/api")) { c.Response.Headers.CacheControl = "no-store"; if (c.Request.Method is not ("GET" or "HEAD" or "OPTIONS")) Require(c.Request.Headers["X-Requested-With"] == "Studio", "Недійсний запит.", 403); }
        await next();
    }
    catch (RuleException ex) { c.Response.StatusCode = ex.Status; await c.Response.WriteAsJsonAsync(new { message = ex.Message }); }
    catch (Microsoft.Data.SqlClient.SqlException ex)
    {
        app.Logger.LogError(ex, "SQL Server operation failed");
        c.Response.StatusCode = ex.Number is 2601 or 2627 or 547 ? 409 : 503;
        var message = ex.Number switch
        {
            2601 or 2627 => "Запис із такими даними вже існує.",
            547 => "Операція порушує зв’язки або правила бази даних.",
            208 or 207 => "Структура бази даних не відповідає проєкту. Перевірте створені таблиці.",
            1205 or 1222 or -2 => "База даних зайнята. Повторіть операцію.",
            _ => "Не вдалося підключитися до SQL Server. Перевірте сервер і базу RehearsalSpaceDb."
        };
        await c.Response.WriteAsJsonAsync(new { message });
    }
    catch (BadHttpRequestException) { c.Response.StatusCode = 400; await c.Response.WriteAsJsonAsync(new { message = "Перевірте введені дані." }); }
    catch (Exception ex) { app.Logger.LogError(ex, "Request failed"); c.Response.StatusCode = 500; await c.Response.WriteAsJsonAsync(new { message = "Не вдалося виконати операцію. Спробуйте ще раз." }); }
});
app.UseDefaultFiles(); app.UseStaticFiles(); app.UseRateLimiter(); app.UseAuthentication(); app.UseAuthorization();
Guid U(HttpContext c) => Guid.Parse(c.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
bool Admin(HttpContext c) => c.User.IsInRole("Admin");
object PublicUser(User u) => new { u.Id, u.Name, u.Email, u.Phone, u.Role, u.Active };
void ValidRegistration(Registration d) { Require(!string.IsNullOrWhiteSpace(d.Name) && d.Name.Trim().Length <= 100, "Вкажіть ім’я (до 100 символів)."); Require(d.Email.Length <= 180 && System.Net.Mail.MailAddress.TryCreate(d.Email, out var m) && m.Address == d.Email, "Вкажіть коректну електронну адресу."); ValidPassword(d.Password); Require(d.Phone.Length <= 30, "Номер телефону задовгий."); }
void ValidPassword(string pass) => Require(pass.Length >= 10 && pass.Length <= 128 && pass.Any(char.IsLetter) && pass.Any(char.IsDigit), "Пароль: 10–128 символів, літери та цифри.");
async Task SignIn(HttpContext c, User u) => await c.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, u.Id.ToString()), new Claim(ClaimTypes.Name, u.Name), new Claim(ClaimTypes.Role, u.Role) }, CookieAuthenticationDefaults.AuthenticationScheme)));
app.MapGet("/api/session", (HttpContext c, IStateStore db) => db.Read(s => new { setupRequired = s.Users.Count == 0, user = c.User.Identity?.IsAuthenticated == true ? PublicUser(s.Users.Single(u => u.Id == U(c))) : null, settings = s.Settings }));
app.MapPost("/api/setup", async (Registration d, HttpContext c, IStateStore db, PasswordHasher<User> hash) => { ValidRegistration(d); var u = db.Write(s => { Require(s.Users.Count == 0, "Адміністратора вже створено.", 409); var u = new User { Name = d.Name.Trim(), Email = d.Email.Trim().ToLowerInvariant(), Phone = d.Phone.Trim(), Role = "Admin" }; u.PasswordHash = hash.HashPassword(u, d.Password); s.Users.Add(u); return u; }); await SignIn(c, u); return Results.Ok(PublicUser(u)); }).RequireRateLimiting("auth");
app.MapPost("/api/register", async (Registration d, HttpContext c, IStateStore db, PasswordHasher<User> hash) => { ValidRegistration(d); var u = db.Write(s => { Require(s.Users.Count > 0, "Спершу налаштуйте студію.", 409); Require(!s.Users.Any(u => u.Email.Equals(d.Email.Trim(), StringComparison.OrdinalIgnoreCase)), "Ця електронна адреса вже зареєстрована.", 409); var u = new User { Name = d.Name.Trim(), Email = d.Email.Trim().ToLowerInvariant(), Phone = d.Phone.Trim() }; u.PasswordHash = hash.HashPassword(u, d.Password); s.Users.Add(u); return u; }); await SignIn(c, u); return Results.Ok(PublicUser(u)); }).RequireRateLimiting("auth");
app.MapPost("/api/login", async (Credentials d, HttpContext c, IStateStore db, PasswordHasher<User> hash) => { var u = db.Read(s => s.Users.SingleOrDefault(u => u.Email.Equals(d.Email.Trim(), StringComparison.OrdinalIgnoreCase))); Require(u != null && u.Active && hash.VerifyHashedPassword(u, u.PasswordHash, d.Password) != PasswordVerificationResult.Failed, "Неправильна адреса або пароль.", 401); await SignIn(c, u!); return Results.Ok(PublicUser(u!)); }).RequireRateLimiting("auth");
app.MapPost("/api/logout", async (HttpContext c) => { await c.SignOutAsync(); return Results.Ok(); }).RequireAuthorization();
app.MapGet("/api/catalog", (IStateStore db) => db.Read(s => new { rooms = s.Rooms.Where(r => r.Active), equipment = s.Equipment }));
app.MapGet("/api/availability", (Guid roomId, DateTime date, IStateStore db) => db.Read(s => new { busy = s.Bookings.Where(b => b.RoomId == roomId && Live(b) && b.Start.Date == date.Date).Select(b => new { b.Start, b.End }).Concat(s.Blocks.Where(b => b.RoomId == roomId && b.Start < date.Date.AddDays(1) && b.End > date.Date).Select(b => new { b.Start, b.End })) }));
var member = app.MapGroup("/api").RequireAuthorization();
member.MapGet("/bookings", (HttpContext c, IStateStore db) => db.Read(s => s.Bookings.Where(b => Admin(c) || b.UserId == U(c)).OrderByDescending(b => b.Start).Select(b => new { booking = b, room = s.Rooms.FirstOrDefault(r => r.Id == b.RoomId)?.Name, client = Admin(c) ? s.Users.FirstOrDefault(u => u.Id == b.UserId)?.Name : null })));
member.MapPost("/bookings", (BookingInput d, HttpContext c, IStateStore db) => db.Write<IResult>(s =>
{
    Require(d.RequestId != Guid.Empty, "Відсутній ідентифікатор запиту.");
    var existing = s.Bookings.SingleOrDefault(b => b.Id == d.RequestId);
    if (existing != null)
    {
        Require(existing.UserId == U(c) && existing.RoomId == d.RoomId && existing.Start == d.Start && existing.End == d.End && existing.People == d.People && existing.Note == (d.Note?.Trim() ?? ""), "Ідентифікатор уже використаний іншим запитом.", 409);
        return Results.Ok(existing);
    }
    ValidateSlot(s, d.RoomId, d.Start, d.End, d.People); Require((d.Note?.Length ?? 0) <= 1000, "Примітка: до 1000 символів."); var room = s.Rooms.Single(r => r.Id == d.RoomId); var b = new Booking { Id = d.RequestId, UserId = U(c), RoomId = d.RoomId, Start = DateTime.SpecifyKind(d.Start, DateTimeKind.Unspecified), End = DateTime.SpecifyKind(d.End, DateTimeKind.Unspecified), People = d.People, Note = d.Note?.Trim() ?? "", HourlyRate = room.HourlyRate, Total = decimal.Round(room.HourlyRate * (decimal)(d.End - d.Start).TotalHours, 2, MidpointRounding.AwayFromZero) }; s.Bookings.Add(b); return Results.Created($"/api/bookings/{b.Id}", b);
}));
member.MapPost("/bookings/{id:guid}/cancel", (Guid id, HttpContext c, IStateStore db) => db.Write(s => { var b = s.Bookings.SingleOrDefault(b => b.Id == id); Require(b != null, "Бронювання не знайдено.", 404); Require(Admin(c) || b!.UserId == U(c), "Доступ заборонено.", 403); Require(Live(b!), "Бронювання вже завершено або скасовано.", 409); Require(Admin(c) || b!.Start >= Now.AddHours(s.Settings.CancelHours), $"Скасувати можна не пізніше ніж за {s.Settings.CancelHours} год до початку.", 409); Require(b!.Payments.Sum(p => p.Amount) == 0, "Спершу адміністратор має зареєструвати повернення оплати.", 409); b.Status = "Cancelled"; return Results.Ok(); }));
member.MapPut("/profile", (ProfileInput d, HttpContext c, IStateStore db) => db.Write(s => { Require(!string.IsNullOrWhiteSpace(d.Name) && d.Name.Length <= 100 && d.Phone.Length <= 30, "Перевірте ім’я та телефон."); var u = s.Users.Single(u => u.Id == U(c)); u.Name = d.Name.Trim(); u.Phone = d.Phone.Trim(); return Results.Ok(PublicUser(u)); }));
member.MapPut("/password", (PasswordInput d, HttpContext c, IStateStore db, PasswordHasher<User> hash) => db.Write(s => { ValidPassword(d.NewPassword); var u = s.Users.Single(u => u.Id == U(c)); Require(hash.VerifyHashedPassword(u, u.PasswordHash, d.CurrentPassword) != PasswordVerificationResult.Failed, "Поточний пароль неправильний."); u.PasswordHash = hash.HashPassword(u, d.NewPassword); return Results.Ok(); }));
var admin = app.MapGroup("/api/admin").RequireAuthorization(p => p.RequireRole("Admin"));
admin.MapGet("/data", (IStateStore db) => db.Read(s => new { s.Rooms, s.Equipment, s.Blocks, users = s.Users.Select(PublicUser), s.Settings }));
admin.MapPut("/rooms/{id:guid}", (Guid id, Room d, IStateStore db) => db.Write(s => { Require(!string.IsNullOrWhiteSpace(d.Name) && d.Name.Length <= 100 && d.Description.Length <= 3000, "Перевірте назву й опис."); Require(decimal.Round(d.HourlyRate, 2) == d.HourlyRate && decimal.Round(d.Area, 2) == d.Area, "Тариф і площа: не більше двох знаків після коми."); Require(d.Capacity is > 0 and <= 200 && d.HourlyRate > 0 && d.HourlyRate <= 100000 && d.Area >= 0, "Перевірте місткість, площу та тариф."); Require(d.EquipmentIds.All(i => s.Equipment.Any(e => e.Id == i)), "Обладнання не знайдено."); Require(!s.Rooms.Any(r => r.Id != id && r.Name.Equals(d.Name.Trim(), StringComparison.OrdinalIgnoreCase)), "Зал із такою назвою вже існує.", 409); Require(!s.Bookings.Any(b => b.RoomId == id && Live(b) && b.End > Now && (!d.Active || b.People > d.Capacity)), "Є активні бронювання, несумісні зі змінами.", 409); d.Id = id; d.Name = d.Name.Trim(); s.Rooms.RemoveAll(r => r.Id == id); s.Rooms.Add(d); return Results.Ok(d); }));
admin.MapDelete("/rooms/{id:guid}", (Guid id, IStateStore db) => db.Write(s => { Require(!s.Bookings.Any(b => b.RoomId == id), "Зал має історію бронювань. Скористайтеся архівуванням.", 409); Require(s.Rooms.RemoveAll(r => r.Id == id) > 0, "Зал не знайдено.", 404); s.Blocks.RemoveAll(b => b.RoomId == id); return Results.Ok(); }));
admin.MapPut("/equipment/{id:guid}", (Guid id, Equipment d, IStateStore db) => db.Write(s => { Require(!string.IsNullOrWhiteSpace(d.Name) && d.Name.Length <= 100 && d.Description.Length <= 500, "Перевірте назву й опис."); d.Id = id; s.Equipment.RemoveAll(e => e.Id == id); s.Equipment.Add(d); return Results.Ok(); }));
admin.MapDelete("/equipment/{id:guid}", (Guid id, IStateStore db) => db.Write(s => { s.Equipment.RemoveAll(e => e.Id == id); foreach (var r in s.Rooms) r.EquipmentIds.Remove(id); return Results.Ok(); }));
admin.MapPost("/blocks", (Block d, IStateStore db) => db.Write(s => { Require(s.Rooms.Any(r => r.Id == d.RoomId), "Оберіть зал."); Require(d.End > d.Start && d.Start > Now && d.Reason.Length <= 200, "Перевірте період і причину."); Require(!s.Bookings.Any(b => b.RoomId == d.RoomId && Live(b) && b.Start < d.End && b.End > d.Start), "Є бронювання в цьому періоді.", 409); d.Id = Guid.NewGuid(); s.Blocks.Add(d); return Results.Ok(); }));
admin.MapDelete("/blocks/{id:guid}", (Guid id, IStateStore db) => db.Write(s => { s.Blocks.RemoveAll(b => b.Id == id); return Results.Ok(); }));
admin.MapPut("/settings", (Settings d, IStateStore db) => db.Write(s => { Require(!string.IsNullOrWhiteSpace(d.StudioName) && d.StudioName.Length <= 100 && d.Address.Length <= 300 && d.Phone.Length <= 30, "Перевірте реквізити."); Require(d.CancelHours is >= 0 and <= 168 && d.MaxAdvanceDays is >= 1 and <= 365, "Перевірте правила бронювання."); Require(d.Hours.Count == 7 && d.Hours.Select(h => h.Day).Distinct().Count() == 7 && d.Hours.All(h => h.Day is >= 0 and <= 6 && TimeSpan.TryParse(h.From, out var a) && TimeSpan.TryParse(h.To, out var b) && a >= TimeSpan.Zero && b < TimeSpan.FromDays(1) && a < b), "Перевірте графік роботи."); Require(!s.Bookings.Any(b => Live(b) && b.End > Now && !d.Hours.Any(h => h.Day == (int)b.Start.DayOfWeek && h.Open && b.Start.TimeOfDay >= TimeSpan.Parse(h.From) && b.End.TimeOfDay <= TimeSpan.Parse(h.To))), "Новий графік суперечить активним бронюванням.", 409); s.Settings = d; return Results.Ok(); }));
admin.MapPut("/users/{id:guid}", (Guid id, UserInput d, HttpContext c, IStateStore db) => db.Write(s => { Require(id != U(c), "Не можна змінити власну роль або заблокувати себе."); Require(d.Role is "Admin" or "Client", "Невідома роль."); var u = s.Users.SingleOrDefault(u => u.Id == id); Require(u != null, "Користувача не знайдено.", 404); u!.Active = d.Active; u.Role = d.Role; return Results.Ok(); }));
admin.MapPost("/bookings/{id:guid}/status", (Guid id, StatusInput d, IStateStore db) => db.Write(s => { var b = s.Bookings.SingleOrDefault(b => b.Id == id); Require(b != null, "Бронювання не знайдено.", 404); Require((b!.Status == "Pending" && d.Status == "Confirmed" && b.Start > Now) || (b.Status == "Confirmed" && d.Status == "Completed" && b.End <= Now) || (Live(b) && d.Status == "NoShow" && b.Start <= Now), "Цей перехід статусу недоступний.", 409); Require(d.Status != "Completed" || b.Payments.Sum(p => p.Amount) == b.Total, "Перед завершенням зареєструйте повну оплату.", 409); b.Status = d.Status; return Results.Ok(); }));
admin.MapPost("/bookings/{id:guid}/payments", (Guid id, PaymentInput d, IStateStore db) => db.Write(s =>
{
    var b = s.Bookings.SingleOrDefault(b => b.Id == id); Require(b != null, "Бронювання не знайдено.", 404); Require(d.RequestId != Guid.Empty, "Відсутній ідентифікатор запиту.");
    var previous = s.Bookings.SelectMany(x => x.Payments.Select(p => new { BookingId = x.Id, Payment = p })).SingleOrDefault(x => x.Payment.Id == d.RequestId);
    if (previous != null) { Require(previous.BookingId == id && previous.Payment.Amount == d.Amount && previous.Payment.Method == d.Method, "Ідентифікатор уже використаний іншим запитом.", 409); return Results.Ok(); }
    Require(d.Method is "Cash" or "Transfer", "Оберіть спосіб оплати."); var paid = b!.Payments.Sum(p => p.Amount); Require(d.Amount != 0 && decimal.Round(d.Amount, 2) == d.Amount && paid + d.Amount >= 0 && paid + d.Amount <= b.Total, "Сума перевищує вартість або залишок повернення."); Require(d.Amount < 0 || Live(b), "Оплата недоступна для цього статусу.", 409); b.Payments.Add(new Payment { Id = d.RequestId, Amount = d.Amount, Method = d.Method }); return Results.Ok();
}));
admin.MapGet("/report", (DateTime from, DateTime to, IStateStore db) => db.Read(s => { Require(to >= from && (to - from).TotalDays <= 366, "Оберіть період до одного року."); var list = s.Bookings.Where(b => b.Start.Date >= from.Date && b.Start.Date <= to.Date).ToList(); return new { bookings = list.Select(b => new { b.Id, room = s.Rooms.FirstOrDefault(r => r.Id == b.RoomId)?.Name, b.Start, b.End, b.Status, b.Total, paid = b.Payments.Sum(p => p.Amount) }), count = list.Count, hours = list.Where(b => b.Status != "Cancelled").Sum(b => (b.End - b.Start).TotalHours), charged = list.Where(b => b.Status != "Cancelled").Sum(b => b.Total), received = s.Bookings.SelectMany(b => b.Payments).Where(p => TimeZoneInfo.ConvertTimeBySystemTimeZoneId(p.CreatedUtc, OperatingSystem.IsWindows() ? "FLE Standard Time" : "Europe/Kyiv").Date >= from.Date && TimeZoneInfo.ConvertTimeBySystemTimeZoneId(p.CreatedUtc, OperatingSystem.IsWindows() ? "FLE Standard Time" : "Europe/Kyiv").Date <= to.Date).Sum(p => p.Amount) }; }));
app.MapFallbackToFile("index.html");
app.Run();
