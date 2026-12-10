using RehearsalSpace.Models;
namespace RehearsalSpace.Services;
public interface IStateStore
{
    T Read<T>(Func<State,T> action);
    T Write<T>(Func<State,T> action);
}

public sealed class RuleException(string message,int status=422):Exception(message) {public int Status {get;}=status;}
public static class Rules {
 public static DateTime Now => TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow,OperatingSystem.IsWindows()?"FLE Standard Time":"Europe/Kyiv");
 public static void Require(bool condition,string message,int status=422) {if(!condition) throw new RuleException(message,status);}
 public static bool Live(Booking b)=>b.Status is "Pending" or "Confirmed";
 public static void ValidateSlot(State s,Guid roomId,DateTime start,DateTime end,int people) {
  var room=s.Rooms.SingleOrDefault(r=>r.Id==roomId&&r.Active);Require(room!=null,"Приміщення недоступне.",404);
  Require(start.Kind!=DateTimeKind.Utc&&end.Kind!=DateTimeKind.Utc,"Оберіть місцевий час студії.");
  Require(start>Now,"Оберіть майбутній час.");Require(end>start&&end.Date==start.Date,"Бронювання має починатися й завершуватися в один день.");
  Require(start.Second==0&&end.Second==0&&start.Minute%30==0&&end.Minute%30==0,"Час обирається з кроком 30 хвилин.");
  Require((end-start).TotalMinutes>=60,"Мінімальна тривалість — одна година.");Require(start.Date<=Now.Date.AddDays(s.Settings.MaxAdvanceDays),"Дата перевищує горизонт бронювання.");
  Require(people>=1&&people<=room!.Capacity,"Кількість учасників перевищує місткість залу.");
  var hours=s.Settings.Hours.Single(h=>h.Day==(int)start.DayOfWeek);
  Require(hours.Open&&start.TimeOfDay>=TimeSpan.Parse(hours.From)&&end.TimeOfDay<=TimeSpan.Parse(hours.To),"Обраний час поза графіком роботи.");
  Require(!s.Bookings.Any(b=>b.RoomId==roomId&&Live(b)&&b.Start<end&&b.End>start)&&!s.Blocks.Any(b=>b.RoomId==roomId&&b.Start<end&&b.End>start),"Обраний час уже зайнято.",409);
 }
}
