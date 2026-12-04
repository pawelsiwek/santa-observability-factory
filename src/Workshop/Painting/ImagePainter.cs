using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Azure.Core;
using Factory.Shared.Db;
using Factory.Shared.Telemetry;

namespace Workshop.Painting;

public enum PaintOutcome { Painted, ContentFilter }

public sealed record PaintResult(PaintOutcome Outcome, byte[]? Png);

/// <summary>Throttled/unavailable after the full backoff ladder — the message goes back to Service Bus.</summary>
public sealed class PaintShopBusyException(HttpStatusCode status) : Exception($"Paint shop busy: {(int)status}")
{
    public HttpStatusCode Status { get; } = status;
}

/// <summary>
/// Image model over REST (1024×1024, managed identity; Azure OpenAI deployments API or Foundry v1 for MAI). The REST call keeps full control of quality=low and of the
/// 429/5xx ladder 2, 4, 8, 16, 32 s from prompts/workshop-image.md; HttpClient instrumentation makes each attempt a dependency.
/// </summary>
public sealed class ImagePainter(HttpClient http, WorkshopOptions options, FactoryMetrics metrics, ILogger<ImagePainter> logger)
{
    private static readonly TimeSpan[] Backoff = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(16), TimeSpan.FromSeconds(32)];
    private static readonly string[] Scopes = ["https://cognitiveservices.azure.com/.default"];
    private readonly TokenCredential _credential = FactoryCredential.Create();

    public async Task<PaintResult> PaintAsync(string letterId, string imagePrompt, CancellationToken ct)
    {
        var prompt = PromptTemplate.Build(imagePrompt);
        string url, body;
        if (string.Equals(options.ImageApiStyle, "v1", StringComparison.OrdinalIgnoreCase))
        {
            // Foundry unified surface: works for non-OpenAI models (MAI-Image-*). No quality/output_format — not every model accepts them.
            var root = (options.FoundryEndpoint ?? options.OpenAiEndpoint!).TrimEnd('/');
            url = $"{root}/openai/v1/images/generations";
            body = JsonSerializer.Serialize(new { model = options.ImageDeployment, prompt, size = "1024x1024", n = 1 });
        }
        else
        {
            url = $"{options.OpenAiEndpoint!.TrimEnd('/')}/openai/deployments/{options.ImageDeployment}/images/generations?api-version={options.ImageApiVersion}";
            body = JsonSerializer.Serialize(new { prompt, size = "1024x1024", quality = "low", n = 1, output_format = "png" });
        }

        for (var attempt = 0; ; attempt++)
        {
            var token = await _credential.GetTokenAsync(new TokenRequestContext(Scopes), ct);
            using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
            using var resp = await http.SendAsync(req, ct);
            metrics.OpenAiRequests.Add(1, new("deployment", options.ImageDeployment), new("status_code", ((int)resp.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture)));

            if (resp.IsSuccessStatusCode)
            {
                using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                var first = doc.RootElement.GetProperty("data")[0];
                if (first.TryGetProperty("b64_json", out var b64El) && b64El.ValueKind == JsonValueKind.String)
                    return new PaintResult(PaintOutcome.Painted, Convert.FromBase64String(b64El.GetString()!));
                if (first.TryGetProperty("url", out var urlEl) && urlEl.ValueKind == JsonValueKind.String)
                    return new PaintResult(PaintOutcome.Painted, await http.GetByteArrayAsync(urlEl.GetString()!, ct)); // some models return a URL instead of bytes
                throw new InvalidOperationException("Image response had neither b64_json nor url.");
            }

            var text = await resp.Content.ReadAsStringAsync(ct);
            if (resp.StatusCode == HttpStatusCode.BadRequest && (text.Contains("content_policy", StringComparison.OrdinalIgnoreCase) || text.Contains("content_filter", StringComparison.OrdinalIgnoreCase) || text.Contains("moderation", StringComparison.OrdinalIgnoreCase)))
                return new PaintResult(PaintOutcome.ContentFilter, null);

            var retryable = resp.StatusCode == HttpStatusCode.TooManyRequests || (int)resp.StatusCode >= 500;
            if (!retryable) throw new HttpRequestException($"Image model returned {(int)resp.StatusCode}", null, resp.StatusCode);
            if (attempt >= Backoff.Length) throw new PaintShopBusyException(resp.StatusCode);
            logger.LogWarning("Letter {LetterId} paint retry {Attempt} after {Status} at {Stage}", letterId, attempt + 1, (int)resp.StatusCode, "painted");
            await Task.Delay(Backoff[attempt], ct);
        }
    }
}
