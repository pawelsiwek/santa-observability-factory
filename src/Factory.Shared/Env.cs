using System.Globalization;

namespace Factory.Shared;

/// <summary>Tiny helpers for env-bound options. Chaos knobs read at use time so `az containerapp update --set-env-vars` takes effect on the next revision.</summary>
public static class Env
{
    public static string? Str(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : null;
    public static string Str(string name, string fallback) => Str(name) ?? fallback;
    public static int Int(string name, int fallback) => int.TryParse(Str(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;
    public static double Double(string name, double fallback) => double.TryParse(Str(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;
    public static bool Bool(string name, bool fallback = false) => Str(name)?.ToLowerInvariant() switch
    {
        "1" or "true" or "yes" or "on" => true,
        "0" or "false" or "no" or "off" => false,
        _ => fallback,
    };
}
