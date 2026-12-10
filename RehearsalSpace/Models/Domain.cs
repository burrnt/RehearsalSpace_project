namespace RehearsalSpace.Models;
public class User { public Guid Id {get;set;}=Guid.NewGuid(); public string Name {get;set;}=""; public string Email {get;set;}=""; public string Phone {get;set;}=""; public string PasswordHash {get;set;}=""; public string Role {get;set;}="Client"; public bool Active {get;set;}=true; }
public class Equipment { public Guid Id {get;set;}=Guid.NewGuid(); public string Name {get;set;}=""; public string Description {get;set;}=""; }
public class Room { public Guid Id {get;set;}=Guid.NewGuid(); public string Name {get;set;}=""; public string Description {get;set;}=""; public int Capacity {get;set;}=1; public decimal Area {get;set;} public decimal HourlyRate {get;set;} public bool Active {get;set;}=true; public List<Guid> EquipmentIds {get;set;}=[]; }
public class DayHours { public int Day {get;set;} public bool Open {get;set;}=true; public string From {get;set;}="09:00"; public string To {get;set;}="22:00"; }
public class Settings { public string StudioName {get;set;}="Репетиційний простір"; public string Address {get;set;}=""; public string Phone {get;set;}=""; public int CancelHours {get;set;}=12; public int MaxAdvanceDays {get;set;}=90; public List<DayHours> Hours {get;set;}=Enumerable.Range(0,7).Select(d=>new DayHours{Day=d}).ToList(); }
public class Block { public Guid Id {get;set;}=Guid.NewGuid(); public Guid RoomId {get;set;} public DateTime Start {get;set;} public DateTime End {get;set;} public string Reason {get;set;}=""; }
public class Payment { public Guid Id {get;set;}=Guid.NewGuid(); public decimal Amount {get;set;} public string Method {get;set;}="Cash"; public DateTime CreatedUtc {get;set;}=DateTime.UtcNow; }
public class Booking { public Guid Id {get;set;}=Guid.NewGuid(); public Guid UserId {get;set;} public Guid RoomId {get;set;} public DateTime Start {get;set;} public DateTime End {get;set;} public int People {get;set;} public string Note {get;set;}=""; public string Status {get;set;}="Pending"; public decimal HourlyRate {get;set;} public decimal Total {get;set;} public DateTime CreatedUtc {get;set;}=DateTime.UtcNow; public List<Payment> Payments {get;set;}=[]; }
public class State { public List<User> Users {get;set;}=[]; public List<Room> Rooms {get;set;}=[]; public List<Equipment> Equipment {get;set;}=[]; public List<Booking> Bookings {get;set;}=[]; public List<Block> Blocks {get;set;}=[]; public Settings Settings {get;set;}=new(); }
public record Credentials(string Email,string Password);
public record Registration(string Name,string Email,string Phone,string Password);
public record ProfileInput(string Name,string Phone);
public record PasswordInput(string CurrentPassword,string NewPassword);
public record BookingInput(Guid RoomId,DateTime Start,DateTime End,int People,string? Note,Guid RequestId);
public record StatusInput(string Status);
public record UserInput(bool Active,string Role);
public record PaymentInput(decimal Amount,string Method,Guid RequestId);
