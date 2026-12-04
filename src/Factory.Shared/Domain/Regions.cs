namespace Factory.Shared.Domain;

public static class Regions
{
    public const string EuNorth = "EU-North";
    public const string EuWest = "EU-West";
    public const string Americas = "Americas";
    public static readonly string[] All = [EuNorth, EuWest, Americas];

    /// <summary>ISO-3166 alpha-2 → display name, in the order of the country select.</summary>
    public static readonly IReadOnlyDictionary<string, string> Countries = new Dictionary<string, string>
    {
        ["PL"] = "Poland", ["DE"] = "Germany", ["NO"] = "Norway", ["SE"] = "Sweden", ["FI"] = "Finland", ["DK"] = "Denmark",
        ["UK"] = "United Kingdom", ["FR"] = "France", ["NL"] = "Netherlands", ["ES"] = "Spain", ["IT"] = "Italy",
        ["US"] = "United States", ["CA"] = "Canada", ["BR"] = "Brazil", ["MX"] = "Mexico",
        ["XX"] = "Somewhere else",
    };

    public static bool IsKnownCountry(string? code) => code is not null && Countries.ContainsKey(code.ToUpperInvariant());

    public static string ForCountry(string country) => country.ToUpperInvariant() switch
    {
        "PL" or "DE" or "NO" or "SE" or "FI" or "DK" => EuNorth,
        "UK" or "GB" or "FR" or "NL" or "ES" or "IT" => EuWest,
        "US" or "CA" or "BR" or "MX" => Americas,
        // TODO(decision): "Somewhere else" goes to EU-West (shortest flight after EU-North, busiest sleigh line).
        _ => EuWest,
    };

    public static string CountryName(string code) => Countries.TryGetValue(code.ToUpperInvariant(), out var n) ? n : code;

    /// <summary>FLIGHT_MINUTES default 5/8/15 (EU-North/EU-West/Americas); env may be "5/8/15" or a single number.</summary>
    public static TimeSpan FlightTime(string region, string? flightMinutesEnv)
    {
        var parts = (flightMinutesEnv ?? "5/8/15").Split('/', ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        double Pick(int i) => double.TryParse(parts.Length > i ? parts[i] : parts[^1], System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 10;
        var minutes = region switch { EuNorth => Pick(0), EuWest => Pick(1), _ => Pick(2) };
        return TimeSpan.FromMinutes(minutes);
    }
}
