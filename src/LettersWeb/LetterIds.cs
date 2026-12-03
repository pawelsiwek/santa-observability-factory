namespace LettersWeb;

/// <summary>Letter ids are ULIDs (26 Crockford base32 chars). We accept anything alphanumeric up to 40 chars and let letters-api decide.</summary>
public static class LetterIds
{
    public static bool IsPlausible(string? id)
    {
        var s = id?.Trim();
        return !string.IsNullOrEmpty(s) && s.Length <= 40 && s.All(char.IsAsciiLetterOrDigit);
    }

    public static string Normalize(string id) => id.Trim().ToUpperInvariant();

    /// <summary>Short, kid-friendly letter number for headings: the last 6 characters of the ULID.</summary>
    // TODO(decision): headings show the last 6 chars of the ULID as "Letter No."; the full id stays in the URL and lookup box.
    public static string Short(string id) => id.Length <= 6 ? id : id[^6..];
}
