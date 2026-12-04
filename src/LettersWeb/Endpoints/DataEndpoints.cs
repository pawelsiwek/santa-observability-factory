using Microsoft.AspNetCore.Diagnostics;
using Factory.Shared.Messaging;
using LettersWeb.Api;

namespace LettersWeb.Endpoints;

/// <summary>
/// Same-origin JSON proxies the browser polls (tracking every 5 s, ops every 10 s). The browser never talks to letters-api.
/// letters-api down → 503 with a small JSON body; the page keeps its last rendered state.
/// </summary>
public static class DataEndpoints
{
    public static IEndpointRouteBuilder MapDataEndpoints(this IEndpointRouteBuilder app)
    {
        var data = app.MapGroup("/data").AddEndpointFilter(async (ctx, next) =>
        {
            ctx.HttpContext.Response.Headers.CacheControl = "no-store";
            // JSON callers want a bare status code, not the HTML error page.
            if (ctx.HttpContext.Features.Get<IStatusCodePagesFeature>() is { } scp) scp.Enabled = false;
            try
            {
                return await next(ctx);
            }
            catch (LettersApiUnavailableException)
            {
                return Results.Json(new { error = "letters-api unavailable" }, FactoryBus.Json, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });

        data.MapGet("/letters/{id}", async (string id, LettersApiClient api, CancellationToken ct) =>
        {
            if (!LetterIds.IsPlausible(id)) return Results.NotFound();
            var letter = await api.GetLetterAsync(LetterIds.Normalize(id), ct);
            return letter is null ? Results.NotFound() : Results.Json(letter, FactoryBus.Json);
        });

        data.MapGet("/ops", async (LettersApiClient api, CancellationToken ct) =>
            Results.Json(await api.GetOpsSummaryAsync(ct), FactoryBus.Json));

        data.MapGet("/stats", async (LettersApiClient api, CancellationToken ct) =>
            Results.Json(await api.GetStatsAsync(ct), FactoryBus.Json));

        return app;
    }
}
