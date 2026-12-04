using System.Text.Json;
using Factory.Shared.Messaging;

namespace Factory.Shared.Domain;

/// <summary>
/// The cached image pool (data/pool-gifts.json, index i ↔ gifts/pool/{i}.png).
/// TODO(decision): HANDOFF says pick `hash(giftTitle) mod 200`; a pure hash shows a dragon book for "a red bicycle", so we first
/// match the title against the pool's gift titles (exact, then word overlap) and only fall back to the hash.
/// </summary>
public static class PoolCatalog
{
    public sealed record PoolGift(string GiftTitle, string ImagePrompt);

    public static readonly IReadOnlyList<PoolGift> Gifts = Load();

    private static readonly HashSet<string> StopWords = ["a", "an", "the", "with", "and", "for", "of", "to", "like", "my", "that", "in", "on", "ones", "one", "all", "every", "little", "big", "small"];

    public static int Pick(string giftTitle, int poolSize)
    {
        poolSize = Math.Clamp(poolSize, 1, Math.Max(1, Gifts.Count));
        var hash = StableHash(giftTitle);
        var candidates = Enumerable.Range(0, Math.Min(poolSize, Gifts.Count))
            .Where(i => string.Equals(Gifts[i].GiftTitle, giftTitle, StringComparison.OrdinalIgnoreCase)).ToList();
        if (candidates.Count == 0)
        {
            var words = Words(giftTitle);
            if (words.Count > 0)
            {
                var scored = Enumerable.Range(0, Math.Min(poolSize, Gifts.Count))
                    .Select(i => (i, score: Words(Gifts[i].GiftTitle + " " + Gifts[i].ImagePrompt).Intersect(words).Count()))
                    .Where(x => x.score > 0).ToList();
                if (scored.Count > 0)
                {
                    var best = scored.Max(x => x.score);
                    candidates = scored.Where(x => x.score == best).Select(x => x.i).ToList();
                }
            }
        }
        return candidates.Count > 0 ? candidates[(int)(hash % (uint)candidates.Count)] : (int)(hash % (uint)poolSize);
    }

    public static uint StableHash(string s)
    {
        uint h = 2166136261;
        foreach (var c in s.ToLowerInvariant()) { h ^= c; h *= 16777619; }
        return h;
    }

    private static HashSet<string> Words(string s) =>
        s.ToLowerInvariant().Split([' ', ',', '.', '-', '\'', '’', '(', ')'], StringSplitOptions.RemoveEmptyEntries)
         .Select(w => w.TrimEnd('s')).Where(w => w.Length > 2 && !StopWords.Contains(w)).ToHashSet();

    private static List<PoolGift> Load()
    {
        using var s = typeof(PoolCatalog).Assembly.GetManifestResourceStream("pool-gifts.json");
        if (s is null) return [];
        return JsonSerializer.Deserialize<List<PoolGift>>(s, FactoryBus.Json) ?? [];
    }
}
