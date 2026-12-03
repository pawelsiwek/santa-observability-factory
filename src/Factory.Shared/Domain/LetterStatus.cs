namespace Factory.Shared.Domain;

/// <summary>Letter state machine (HANDOFF §4), forward only: received → read → (painted | coal) → packed → shipped → delivered.</summary>
public static class LetterStatus
{
    public const string Received = "received";
    public const string Read = "read";
    public const string Painted = "painted";
    public const string Coal = "coal";
    public const string Packed = "packed";
    public const string Shipped = "shipped";
    public const string Delivered = "delivered";

    // Event-only stages (letter_events.stage), never a status.
    public const string Defect = "defect";
    public const string WaitingBudget = "waiting_budget";

    private static readonly Dictionary<string, int> Rank = new()
    {
        [Received] = 0, [Read] = 1, [Painted] = 2, [Coal] = 2, [Packed] = 3, [Shipped] = 4, [Delivered] = 5,
    };

    public static IReadOnlyCollection<string> All => Rank.Keys;

    public static bool IsKnown(string status) => Rank.ContainsKey(status);

    /// <summary>True when moving from <paramref name="from"/> to <paramref name="to"/> is a legal forward step.</summary>
    public static bool CanTransition(string from, string to)
    {
        if (!Rank.TryGetValue(from, out var a) || !Rank.TryGetValue(to, out var b)) return false;
        if (b != a + 1) return false;
        return (from, to) switch
        {
            (Received, Read) => true,
            (Read, Painted) or (Read, Coal) => true,
            (Painted, Packed) or (Coal, Packed) => true,
            (Packed, Shipped) => true,
            (Shipped, Delivered) => true,
            _ => false,
        };
    }

    /// <summary>Statuses from which a transition to <paramref name="to"/> is allowed (used in idempotent SQL updates).</summary>
    public static string[] PredecessorsOf(string to) => All.Where(f => CanTransition(f, to)).ToArray();

    /// <summary>True when the letter has already reached (or passed) <paramref name="target"/> — a redelivered message is a no-op.</summary>
    public static bool AtOrBeyond(string current, string target) =>
        Rank.TryGetValue(current, out var a) && Rank.TryGetValue(target, out var b) && a >= b;
}
