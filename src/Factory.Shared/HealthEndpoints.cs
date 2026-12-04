using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Factory.Shared;

public static class HealthEndpoints
{
    public const string ReadyTag = "ready";

    /// <summary>/healthz = process alive (no checks); /readyz = checks tagged "ready" (DB + Service Bus).</summary>
    public static IEndpointRouteBuilder MapFactoryHealth(this IEndpointRouteBuilder app)
    {
        app.MapHealthChecks("/healthz", new HealthCheckOptions { Predicate = _ => false });
        app.MapHealthChecks("/readyz", new HealthCheckOptions { Predicate = r => r.Tags.Contains(ReadyTag) });
        return app;
    }
}
