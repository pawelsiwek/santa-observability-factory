namespace Factory.Shared.Contracts;

/// <summary>Published to topic <c>letters</c> by letters-api.</summary>
public sealed record LetterReceived(string LetterId, string Country, string Region, bool Synthetic, DateTimeOffset OccurredAt);

/// <summary>Published to queue <c>gift-specs</c> by elf-reader.</summary>
public sealed record GiftSpecReady(string LetterId, string GiftTitle, string ImagePrompt, bool Nice, bool Synthetic, DateTimeOffset OccurredAt, int Attempt = 0, bool RealImage = true, string? Region = null);

/// <summary>Published to queue <c>finished-goods</c> by workshop (or elf-reader for coal).</summary>
public sealed record GoodsFinished(string LetterId, string Region, string? ImageUrl, bool Coal, bool Synthetic, DateTimeOffset OccurredAt);

public static class Entities
{
    public const string LettersTopic = "letters";
    public const string ElfReaderSubscription = "elf-reader";
    public const string GiftSpecsQueue = "gift-specs";
    /// <summary>Real (non-synthetic) letters: a child must never wait behind the load generator. Served first by the workshop.</summary>
    public const string GiftSpecsPriorityQueue = "gift-specs-priority";
    public static string GiftSpecsQueueFor(bool synthetic) => synthetic ? GiftSpecsQueue : GiftSpecsPriorityQueue;
    public const string FinishedGoodsQueue = "finished-goods";
}
