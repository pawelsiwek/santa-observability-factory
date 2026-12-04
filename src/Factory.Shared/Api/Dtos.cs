namespace Factory.Shared.Api;

// JSON contracts served by letters-api and consumed by letters-web (camelCase on the wire).

public sealed record CreateLetterRequest(string? LetterText, string? ChildName, string? Country, bool Nice, string? TurnstileToken, bool Synthetic = false, bool RealImage = false);

public sealed record CreateLetterResponse(string Id, string Status, DateTimeOffset DeadlineAt);

public sealed record LetterEventDto(string Stage, string? Detail, DateTimeOffset At);

/// <summary>GET /api/letters/{id}. Never contains letter text.</summary>
public sealed record LetterDto(
    string Id,
    string? ChildName,
    string Country,
    string Region,
    string Status,
    bool? Nice,
    string? GiftTitle,
    string? ImageUrl,
    bool Synthetic,
    DateTimeOffset ReceivedAt,
    DateTimeOffset DeadlineAt,
    DateTimeOffset? ReadAt,
    DateTimeOffset? PaintedAt,
    DateTimeOffset? PackedAt,
    DateTimeOffset? ShippedAt,
    DateTimeOffset? DeliveredAt,
    DateTimeOffset? ExpectedLandingAt,
    string? SleighRunId,
    bool? OnTime,
    IReadOnlyList<LetterEventDto> Events,
    /// <summary>While the letter waits for the workshop: letters ahead of it in the same lane (real or synthetic). Null otherwise.</summary>
    int? QueueAhead = null,
    /// <summary>While the letter sits on the shelf (packed): the sleigh that is loading for its region and its scheduled take-off. Null otherwise.</summary>
    NextDepartureDto? NextDeparture = null);

public sealed record NextDepartureDto(string SleighRunId, DateTimeOffset ScheduledAt, string Status, int Loaded, int Capacity);

/// <summary>A delivered gift. <see cref="Coal"/> = naughty list (no picture, a lump of coal instead).</summary>
public sealed record GiftDto(string LetterId, string GiftTitle, string? ChildName, string Country, string Region, string? ImageUrl, bool Synthetic, DateTimeOffset DeliveredAt, bool? OnTime, bool Coal = false);

public sealed record SleighGroupDto(string SleighRunId, string Region, DateTimeOffset? LandedAt, int Gifts, int LateMinutes, IReadOnlyList<GiftDto> Items);

/// <summary>GET /api/gifts?region=&amp;day=today|yesterday|all&amp;q=&amp;page=1 (50 per page, grouped by sleigh run, newest first).</summary>
public sealed record GiftPageDto(int Page, int PageSize, int Total, IReadOnlyList<SleighGroupDto> Groups);

public sealed record SleighRunDto(string Id, string Region, DateTimeOffset ScheduledAt, DateTimeOffset? DepartedAt, DateTimeOffset? LandedAt, int Capacity, int Gifts, string Status, DateTimeOffset? ExpectedLandingAt);

public sealed record StageCountsDto(int Received, int WaitingForElf, int InWorkshop, int OnShelf, int InFlight, int DeliveredToday, int CoalToday);

public sealed record WorkshopFloorDto(int ElvesBusy, int ElfCount, double PaintSecondsAvg, double PaintSecondsP95, int BudgetUsed, int BudgetCap, int RetriesLastHour, int WaitingBudgetLastHour);

/// <summary>GET /api/ops/summary.</summary>
public sealed record OpsSummaryDto(
    DateTimeOffset Now,
    string Health,                    // healthy | busy | degraded
    int LettersToday,
    double OnTimeRatio,               // 0..1 over last 24 h
    StageCountsDto Stages,
    IReadOnlyList<SleighRunDto> Departures,   // last 6 runs + next 2 (scheduled), newest first
    WorkshopFloorDto Workshop,
    IReadOnlyDictionary<string, int> ShelfByRegion);

/// <summary>GET /api/stats — cheap counters for the home page and the availability test.</summary>
public sealed record StatsDto(int LettersToday, int InWorkshop, int SleighsDepartedToday, int SleighsInAir, int GiftsDelivered, int Countries, int SleighRuns, double OnTimeRatio, DateTimeOffset? NextDepartureAt, string? NextDepartureRegion);
