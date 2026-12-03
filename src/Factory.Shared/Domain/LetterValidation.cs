using Factory.Shared.Api;

namespace Factory.Shared.Domain;

public static class LetterValidation
{
    public const int MaxLetterLength = 1000;
    public const int MaxNameLength = 30;

    public sealed record Result(bool Ok, IReadOnlyDictionary<string, string> Errors, string Text, string? Name, string Country);

    public static Result Validate(CreateLetterRequest req)
    {
        var errors = new Dictionary<string, string>();
        var text = (req.LetterText ?? "").Trim();
        if (text.Length == 0) errors["letterText"] = "Please write a few words to Santa.";
        else if (text.Length > MaxLetterLength) errors["letterText"] = $"Santa reads up to {MaxLetterLength} characters.";

        var name = string.IsNullOrWhiteSpace(req.ChildName) ? null : req.ChildName.Trim();
        if (name is not null)
        {
            // first name only: one word-ish token, letters, hyphen, apostrophe
            name = name.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
            if (name.Length > MaxNameLength) errors["childName"] = $"First name up to {MaxNameLength} characters.";
            else if (!name.All(c => char.IsLetter(c) || c is '-' or '\'')) errors["childName"] = "Just your first name, please.";
        }

        var country = (req.Country ?? "").Trim().ToUpperInvariant();
        if (!Regions.IsKnownCountry(country)) errors["country"] = "Pick a country.";

        return new Result(errors.Count == 0, errors, text, name, country);
    }
}
