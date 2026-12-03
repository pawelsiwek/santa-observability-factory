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
/// gpt-image-1 over REST (1024×1024, quality low, managed identity). The REST call keeps full control of quality=low and of the
/// 429/5xx ladder 2, 4, 8, 16, 32 s from prompts/workshop-image.md; HttpClient instrumentation makes each attempt a dependency.
/// </summary>
public sealed class ImagePainter(HttpClient http, WorkshopOptions options, FactoryMetrics metrics, ILogger<ImagePainter> logger)
{
    private static readonly TimeSpan[] Backoff = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(16), TimeSpan.FromSeconds(32)];
    private static readonly string[] Scopes = ["https://cognitiveservices.azure.com/.default"];
    private readonly TokenCredential _credential = FactoryCredential.Create();

    public async Task<PaintResult> PaintAsync(string letterId, string imagePrompt, CancellationToken ct)
    {
        var url = $"{options.OpenAiEndpoint!.TrimEnd('/')}/openai/deployments/{options.ImageDeployment}/images/generations?api-version={options.ImageApiVersion}";
        var body = JsonSerializer.Serialize(new { prompt = PromptTemplate.Build(imagePrompt), size = "1024x1024", quality = "low", n = 1, output_format = "png" });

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
                var b64 = doc.RootElement.GetProperty("data")[0].GetProperty("b64_json").GetString()!;
                return new PaintResult(PaintOutcome.Painted, Convert.FromBase64String(b64));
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
