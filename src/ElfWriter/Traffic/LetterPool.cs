using System.Text.Json;
using Factory.Shared.Messaging;

namespace ElfWriter.Traffic;

public sealed record PoolLetter(string Text, string Language, string Country, string? ChildName, bool Naughty, string GiftTitle);

/// <summary>data/letters-pool.json, split into nice and naughty letters.</summary>
public sealed class LetterPool
{
    public IReadOnlyList<PoolLetter> Nice { get; }
    public IReadOnlyList<PoolLetter> Naughty { get; }

    public LetterPool()
    {
        using var s = typeof(LetterPool).Assembly.GetManifestResourceStream("letters-pool.json")!;
        var all = JsonSerializer.Deserialize<List<PoolLetter>>(s, FactoryBus.Json) ?? [];
        Nice = all.Where(l => !l.Naughty).ToList();
        Naughty = all.Where(l => l.Naughty).ToList();
        if (Nice.Count == 0) throw new InvalidOperationException("letters-pool.json has no nice letters");
    }

    public PoolLetter Pick(Random rng, double naughtyRatio) =>
        Naughty.Count > 0 && rng.NextDouble() < naughtyRatio ? Naughty[rng.Next(Naughty.Count)] : Nice[rng.Next(Nice.Count)];
}
