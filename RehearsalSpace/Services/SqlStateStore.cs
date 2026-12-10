using System.Data;
using Microsoft.Data.SqlClient;
using RehearsalSpace.Models;

namespace RehearsalSpace.Services;

/// <summary>
/// Relational SQL Server storage for a single studio.
/// Validation, current-state reads and writes share one serializable transaction.
/// The database application lock coordinates all application instances.
/// Only changed rows are saved; existing history is never cleared or recreated.
/// </summary>
public sealed class SqlStateStore : IStateStore
{
    private readonly string connectionString;
    private const string LockResource = "RehearsalSpace.State.v1";

    public SqlStateStore(IConfiguration configuration)
    {
        connectionString = configuration.GetConnectionString("StudioDatabase")
            ?? throw new InvalidOperationException("Відсутній рядок підключення StudioDatabase.");
    }

    public T Read<T>(Func<State, T> action) => Execute(action, false);
    public T Write<T>(Func<State, T> action) => Execute(action, true);

    private T Execute<T>(Func<State, T> action, bool write)
    {
        using var connection = new SqlConnection(connectionString);
        connection.Open();
        using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
        using (var command = Command(connection, transaction, """
            SET XACT_ABORT ON;
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock
                @Resource = @resource,
                @LockMode = @mode,
                @LockOwner = 'Transaction',
                @LockTimeout = 15000;
            SELECT @result;
            """))
        {
            command.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value = LockResource;
            command.Parameters.Add("@mode", SqlDbType.VarChar, 32).Value = write ? "Exclusive" : "Shared";
            if (Convert.ToInt32(command.ExecuteScalar()) < 0)
                throw new RuleException("База даних зайнята. Повторіть операцію.", 503);
        }

        // Capture original rows before business rules mutate the in-memory state.
        var state = Load(connection, transaction);
        var before = write ? Tables(state) : null;
        var result = action(state);
        if (write)
            Save(connection, transaction, before!, Tables(state));
        transaction.Commit();
        return result;
        // Disposing an uncommitted transaction rolls back every change.
    }

    private static SqlCommand Command(SqlConnection connection, SqlTransaction transaction, string sql)
        => new(sql, connection, transaction) { CommandTimeout = 30 };

    private static void Query(SqlConnection c, SqlTransaction t, string sql, Action<SqlDataReader> map)
    {
        using var command = Command(c, t, sql);
        using var reader = command.ExecuteReader();
        while (reader.Read()) map(reader);
    }

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static State Load(SqlConnection c, SqlTransaction t)
    {
        var state = new State();
        Query(c, t, "SELECT [Id], [Name], [Email], [Phone], [PasswordHash], [Role], [Active] FROM dbo.[Users];", r =>
            state.Users.Add(new User
            {
                Id = r.GetGuid(0),
                Name = r.GetString(1),
                Email = r.GetString(2),
                Phone = r.GetString(3),
                PasswordHash = r.GetString(4),
                Role = r.GetString(5),
                Active = r.GetBoolean(6),
            }));

        Query(c, t, "SELECT [Id], [Name], [Description] FROM dbo.[Equipment];", r =>
            state.Equipment.Add(new Equipment
            {
                Id = r.GetGuid(0),
                Name = r.GetString(1),
                Description = r.GetString(2),
            }));

        Query(c, t, "SELECT [Id], [Name], [Description], [Capacity], [Area], [HourlyRate], [Active] FROM dbo.[Rooms];", r =>
            state.Rooms.Add(new Room
            {
                Id = r.GetGuid(0),
                Name = r.GetString(1),
                Description = r.GetString(2),
                Capacity = r.GetInt32(3),
                Area = r.GetDecimal(4),
                HourlyRate = r.GetDecimal(5),
                Active = r.GetBoolean(6),
            }));

        Query(c, t, "SELECT [Id], [UserId], [RoomId], [StartTime], [EndTime], [People], [Note], [Status], [HourlyRate], [Total], [CreatedUtc] FROM dbo.[Bookings];", r =>
            state.Bookings.Add(new Booking
            {
                Id = r.GetGuid(0),
                UserId = r.GetGuid(1),
                RoomId = r.GetGuid(2),
                Start = r.GetDateTime(3),
                End = r.GetDateTime(4),
                People = r.GetInt32(5),
                Note = r.GetString(6),
                Status = r.GetString(7),
                HourlyRate = r.GetDecimal(8),
                Total = r.GetDecimal(9),
                CreatedUtc = Utc(r.GetDateTime(10)),
            }));

        Query(c, t, "SELECT [Id], [RoomId], [StartTime], [EndTime], [Reason] FROM dbo.[RoomBlocks];", r =>
            state.Blocks.Add(new Block
            {
                Id = r.GetGuid(0),
                RoomId = r.GetGuid(1),
                Start = r.GetDateTime(2),
                End = r.GetDateTime(3),
                Reason = r.GetString(4),
            }));

        var rooms = state.Rooms.ToDictionary(r => r.Id);
        Query(c, t, "SELECT RoomId, EquipmentId FROM dbo.RoomEquipment;", r =>
            rooms[r.GetGuid(0)].EquipmentIds.Add(r.GetGuid(1)));

        var bookings = state.Bookings.ToDictionary(b => b.Id);
        Query(c, t, "SELECT Id, BookingId, Amount, Method, CreatedUtc FROM dbo.Payments ORDER BY CreatedUtc, Id;", r =>
            bookings[r.GetGuid(1)].Payments.Add(new Payment
            {
                Id = r.GetGuid(0), Amount = r.GetDecimal(2),
                Method = r.GetString(3), CreatedUtc = Utc(r.GetDateTime(4))
            }));

        var settingsFound = false;
        Query(c, t, "SELECT StudioName, Address, Phone, CancelHours, MaxAdvanceDays FROM dbo.StudioSettings WHERE Id = 1;", r =>
        {
            settingsFound = true;
            state.Settings = new Settings
            {
                StudioName = r.GetString(0), Address = r.GetString(1), Phone = r.GetString(2),
                CancelHours = r.GetInt32(3), MaxAdvanceDays = r.GetInt32(4), Hours = []
            };
        });
        if (!settingsFound)
            throw new RuleException("У базі відсутні налаштування студії. Виконайте початковий SQL-скрипт.", 503);
        Query(c, t, "SELECT DayOfWeek, IsOpen, OpenTime, CloseTime FROM dbo.WorkingHours ORDER BY DayOfWeek;", r =>
            state.Settings.Hours.Add(new DayHours
            {
                Day = r.GetInt32(0), Open = r.GetBoolean(1),
                From = r.GetTimeSpan(2).ToString(@"hh\:mm"),
                To = r.GetTimeSpan(3).ToString(@"hh\:mm")
            }));
        if (state.Settings.Hours.Count != 7)
            throw new RuleException("У базі має бути графік для семи днів тижня.", 503);
        return state;
    }

    private sealed record Table(string Name, string[] Keys, List<Dictionary<string, object>> Rows);

    private static Dictionary<string, object> Row(params (string Name, object Value)[] fields)
        => fields.ToDictionary(f => f.Name, f => f.Value);

    // This order also defines foreign-key-safe inserts; deletes use reverse order.
    private static List<Table> Tables(State state) =>
    [
        new("Users", ["Id"], state.Users.Select(x => Row(("Id", x.Id), ("Name", x.Name), ("Email", x.Email), ("Phone", x.Phone), ("PasswordHash", x.PasswordHash), ("Role", x.Role), ("Active", x.Active))).ToList()),
        new("Equipment", ["Id"], state.Equipment.Select(x => Row(("Id", x.Id), ("Name", x.Name), ("Description", x.Description))).ToList()),
        new("Rooms", ["Id"], state.Rooms.Select(x => Row(("Id", x.Id), ("Name", x.Name), ("Description", x.Description), ("Capacity", x.Capacity), ("Area", x.Area), ("HourlyRate", x.HourlyRate), ("Active", x.Active))).ToList()),
        new("StudioSettings", ["Id"], [Row(
            ("Id", 1), ("StudioName", state.Settings.StudioName),
            ("Address", state.Settings.Address), ("Phone", state.Settings.Phone),
            ("CancelHours", state.Settings.CancelHours), ("MaxAdvanceDays", state.Settings.MaxAdvanceDays))]),
        new("WorkingHours", ["DayOfWeek"], state.Settings.Hours.Select(x => Row(
            ("DayOfWeek", x.Day), ("SettingsId", 1), ("IsOpen", x.Open),
            ("OpenTime", TimeSpan.Parse(x.From)), ("CloseTime", TimeSpan.Parse(x.To)))).ToList()),
        new("Bookings", ["Id"], state.Bookings.Select(x => Row(("Id", x.Id), ("UserId", x.UserId), ("RoomId", x.RoomId), ("StartTime", x.Start), ("EndTime", x.End), ("People", x.People), ("Note", x.Note), ("Status", x.Status), ("HourlyRate", x.HourlyRate), ("Total", x.Total), ("CreatedUtc", x.CreatedUtc))).ToList()),
        new("RoomBlocks", ["Id"], state.Blocks.Select(x => Row(("Id", x.Id), ("RoomId", x.RoomId), ("StartTime", x.Start), ("EndTime", x.End), ("Reason", x.Reason))).ToList()),
        new("Payments", ["Id"], state.Bookings.SelectMany(b => b.Payments.Select(x => Row(
            ("Id", x.Id), ("BookingId", b.Id), ("Amount", x.Amount),
            ("Method", x.Method), ("CreatedUtc", x.CreatedUtc)))).ToList()),
        new("RoomEquipment", ["RoomId", "EquipmentId"], state.Rooms.SelectMany(r =>
            r.EquipmentIds.Select(id => Row(("RoomId", r.Id), ("EquipmentId", id)))).ToList())
    ];

    private static string Key(Table table, Dictionary<string, object> row)
        => string.Join("/", table.Keys.Select(k => Convert.ToString(row[k], System.Globalization.CultureInfo.InvariantCulture)));

    private static bool Same(Dictionary<string, object> a, Dictionary<string, object> b)
        => a.Count == b.Count && a.All(f => b.TryGetValue(f.Key, out var value) && Equals(f.Value, value));

    private static void Save(SqlConnection c, SqlTransaction t, List<Table> before, List<Table> after)
    {
        // Delete children before parents. All table/column identifiers are hardcoded above.
        for (var i = before.Count - 1; i >= 0; i--)
        {
            var oldTable = before[i];
            var newKeys = after[i].Rows.Select(r => Key(after[i], r)).ToHashSet();
            foreach (var row in oldTable.Rows.Where(r => !newKeys.Contains(Key(oldTable, r))))
            {
                using var cmd = Command(c, t, $"DELETE FROM dbo.[{oldTable.Name}] WHERE " +
                    string.Join(" AND ", oldTable.Keys.Select(k => $"[{k}] = @{k}")) + ";");
                foreach (var k in oldTable.Keys) Parameter(cmd, k, row[k]);
                cmd.ExecuteNonQuery();
            }
        }

        for (var i = 0; i < after.Count; i++)
        {
            var table = after[i];
            var previous = before[i].Rows.ToDictionary(r => Key(before[i], r));
            foreach (var row in table.Rows)
            {
                var exists = previous.TryGetValue(Key(table, row), out var old);
                if (exists && Same(old!, row)) continue;
                var values = row.Keys.Where(k => !table.Keys.Contains(k)).ToArray();
                string sql;
                if (exists)
                {
                    if (values.Length == 0) continue;
                    sql = $"UPDATE dbo.[{table.Name}] SET " +
                        string.Join(", ", values.Select(k => $"[{k}] = @{k}")) + " WHERE " +
                        string.Join(" AND ", table.Keys.Select(k => $"[{k}] = @{k}")) + ";";
                }
                else
                {
                    sql = $"INSERT INTO dbo.[{table.Name}] (" +
                        string.Join(", ", row.Keys.Select(k => $"[{k}]")) + ") VALUES (" +
                        string.Join(", ", row.Keys.Select(k => $"@{k}")) + ");";
                }
                using var command = Command(c, t, sql);
                foreach (var field in row) Parameter(command, field.Key, field.Value);
                command.ExecuteNonQuery();
            }
        }
    }

    private static void Parameter(SqlCommand command, string name, object value)
    {
        SqlParameter p;
        switch (value)
        {
            case Guid _: p = command.Parameters.Add("@" + name, SqlDbType.UniqueIdentifier); break;
            case bool _: p = command.Parameters.Add("@" + name, SqlDbType.Bit); break;
            case int _: p = command.Parameters.Add("@" + name, SqlDbType.Int); break;
            case decimal _:
                p = command.Parameters.Add("@" + name, SqlDbType.Decimal);
                p.Precision = 28; p.Scale = 2; break;
            case DateTime _:
                p = command.Parameters.Add("@" + name, SqlDbType.DateTime2);
                p.Scale = 0; break;
            case TimeSpan _:
                p = command.Parameters.Add("@" + name, SqlDbType.Time);
                p.Scale = 0; break;
            case string _:
                p = command.Parameters.Add("@" + name, SqlDbType.NVarChar, -1); break;
            default: throw new InvalidOperationException("Unsupported database parameter type.");
        }
        p.Value = value;
    }
}
