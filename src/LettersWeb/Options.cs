using Factory.Shared;

namespace LettersWeb;

/// <summary>letters-web settings, bound from env (HANDOFF §3 names).</summary>
public sealed class LettersWebOptions
{
    /// <summary>LETTERS_API_URL — base address of letters-api (default http://localhost:5080).</summary>
    public string LettersApiUrl { get; init; } = "http://localhost:5080";

    /// <summary>TURNSTILE_SITE_KEY — when unset the Turnstile widget is omitted from the form.</summary>
    public string? TurnstileSiteKey { get; init; }

    /// <summary>Optional link in the footer ("Source on GitHub"); hidden when unset.</summary>
    public string? SourceUrl { get; init; }

    public static LettersWebOptions FromEnvironment() => new()
    {
        LettersApiUrl = Env.Str(FactoryEnv.LettersApiUrl, "http://localhost:5080"),
        TurnstileSiteKey = Env.Str(FactoryEnv.TurnstileSiteKey),
        // TODO(decision): SOURCE_URL is a letters-web-only knob (not in HANDOFF §3); footer link is hidden unless set.
        SourceUrl = Env.Str("SOURCE_URL"),
    };
}
