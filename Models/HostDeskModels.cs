namespace Backend.Models;

public record FlatDto(int Id, string Name, bool CleanedToday);

public record CheckInDto(int StayId, string GuestName, int FlatId, string FlatName, DateOnly CheckOut, bool FlatCleanedToday);

public record TemplateDto(string Key, string Title, string Body);

public record MessageDto(int Id, string GuestName, string FlatName, string Body, DateTime SentAt);

public record SendMessageRequest(int StayId, string TemplateKey);
