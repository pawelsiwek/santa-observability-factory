using Azure;
using Azure.AI.ContentSafety;
using Factory.Shared.Db;

namespace LettersApi.Services;

/// <summary>Azure AI Content Safety on letter text: block sexual/violence/self-harm/hate at severity ≥ medium (4).</summary>
public sealed class ContentGuard
{
    private const int MediumSeverity = 4;
    private readonly ContentSafetyClient? _client;
    private readonly ILogger<ContentGuard> _logger;

    public ContentGuard(ApiOptions options, ILogger<ContentGuard> logger)
    {
        _logger = logger;
        if (!string.IsNullOrEmpty(options.ContentSafetyEndpoint))
            _client = new ContentSafetyClient(new Uri(options.ContentSafetyEndpoint), FactoryCredential.Create());
    }

    public async Task<bool> IsAllowedAsync(string text, string letterId, CancellationToken ct)
    {
        if (_client is null) return true;
        try
        {
            var result = await _client.AnalyzeTextAsync(new AnalyzeTextOptions(text), ct);
            var worst = result.Value.CategoriesAnalysis.Where(c => c.Severity >= MediumSeverity).Select(c => c.Category.ToString()).ToList();
            if (worst.Count == 0) return true;
            _logger.LogWarning("Letter {LetterId} blocked by content safety ({Categories}) at {Stage}", letterId, string.Join(',', worst), "received");
            return false;
        }
        catch (RequestFailedException ex)
        {
            // TODO(decision): Content Safety outage fails open — elf-reader's prompt still redirects unsafe wishes.
            _logger.LogWarning("Content safety unavailable for {LetterId}: {Status}", letterId, ex.Status);
            return true;
        }
    }
}
