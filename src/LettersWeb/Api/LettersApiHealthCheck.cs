using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace LettersWeb.Api;

/// <summary>Readiness: letters-api answers /healthz.</summary>
public sealed class LettersApiHealthCheck(IHttpClientFactory factory) : IHealthCheck
{
    public const string ClientName = "letters-api-health";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        try
        {
            using var http = factory.CreateClient(ClientName);
            using var res = await http.GetAsync("healthz", ct);
            return res.IsSuccessStatusCode
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy($"letters-api /healthz answered {(int)res.StatusCode}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return HealthCheckResult.Unhealthy("letters-api unreachable", ex);
        }
    }
}
