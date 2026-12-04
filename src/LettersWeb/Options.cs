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

    /// <summary>MEDIA_BASE_URL — where the browser loads the sleigh-cam clips from (no trailing slash). On Azure the
    /// gifts container (`{blob}/gifts/video`, uploaded by tools/deploy.sh); unset → served from wwwroot as /video.</summary>
    public string MediaBaseUrl { get; init; } = "/video";

    public static LettersWebOptions FromEnvironment() => new()
    {
        LettersApiUrl = Env.Str(FactoryEnv.LettersApiUrl, "http://localhost:5080"),
        TurnstileSiteKey = Env.Str(FactoryEnv.TurnstileSiteKey),
        // TODO(decision): SOURCE_URL and MEDIA_BASE_URL are letters-web-only knobs (not in HANDOFF §3).
        SourceUrl = Env.Str("SOURCE_URL"),
        MediaBaseUrl = Env.Str("MEDIA_BASE_URL", "/video").TrimEnd('/'),
    };
}
