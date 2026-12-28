namespace Backend.Models;

public record FlatDto(int Id, string Name, bool CleanedToday);

public record CheckInDto(int StayId, string GuestName, int FlatId, string FlatName, DateOnly CheckOut, bool FlatCleanedToday);

public record TemplateDto(string Key, string Title, string Body);

public record ManagerDto(int Id, string Name);

public record DraftDto(int Id, string GuestName, string FlatName, string Body, string Status);

public record MessageDto(int Id, string GuestName, string FlatName, string Body, DateTime SentAt);

public record OpenMessageRequest(int StayId, int ManagerId);

public record MessageActionRequest(int ManagerId, string? TemplateKey, string? Body);

public record RuleDto(int Id, string Name, string[] Actions, bool IsActive);

public record ManagerUsageDto(int Id, string Name, int Uses, DateTime? LastUse);

// Messages counts the distinct messages that match the rule; Counts is true when the account reaches the minimum.
public record AccountUsageDto(int Id, string Name, int Messages, int ActivePeople, int TotalPeople, bool Counts);

// Accounts in one size band: how many there are and how many are active.
public record ActiveSizeDto(string Size, int Accounts, int Active);

public record LapsedAccountDto(int Id, string Name);

// Active accounts in the last Days days, with the rule written out, split by account size, and the accounts that stopped.
public record ActiveAccountsDto(
    int Days,
    string Rule,
    int TotalAccounts,
    int ActiveAccounts,
    IReadOnlyList<ActiveSizeDto> BySize,
    IReadOnlyList<LapsedAccountDto> Lapsed);

// How many closed messages are in one group, and how many of them were sent.
public record EditRateDto(int Messages, int Sent);

public record UsageDto(
    IReadOnlyList<RuleDto> Rules,
    int People,
    int Uses,
    bool PracticeData,
    IReadOnlyList<ManagerUsageDto> Managers,
    int MinMessagesPerAccount,
    int CountedAccounts,
    IReadOnlyList<AccountUsageDto> Accounts,
    EditRateDto EditedMessages,
    EditRateDto UneditedMessages);
