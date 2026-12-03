using System.Text.Json.Serialization;

namespace LettersApi.Services;

/// <summary>Cloudflare Turnstile server-side verification. Skipped when TURNSTILE_SECRET is unset (local dev).</summary>
public sealed class Turnstile(HttpClient http, ApiOptions options, ILogger<Turnstile> logger)
{
    public bool Enabled => !string.IsNullOrEmpty(options.TurnstileSecret);

    public async Task<bool> VerifyAsync(string? token, string? ip, CancellationToken ct)
    {
        if (!Enabled) return true;
        if (string.IsNullOrEmpty(token)) return false;
        var form = new Dictionary<string, string> { ["secret"] = options.TurnstileSecret!, ["response"] = token };
        if (!string.IsNullOrEmpty(ip)) form["remoteip"] = ip;
        try
        {
            using var resp = await http.PostAsync("https://challenges.cloudflare.com/turnstile/v0/siteverify", new FormUrlEncodedContent(form), ct);
            var body = await resp.Content.ReadFromJsonAsync<SiteVerify>(ct);
            return body?.Success == true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // TODO(decision): Turnstile outage fails closed (letter rejected) — the form is public.
            logger.LogWarning("Turnstile verification unavailable: {Error}", ex.Message);
            return false;
        }
    }

    private sealed record SiteVerify([property: JsonPropertyName("success")] bool Success);
}
