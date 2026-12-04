using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Factory.Shared.Api;
using Factory.Shared.Messaging;

namespace LettersWeb.Api;

/// <summary>letters-api could not be reached or answered with something unexpected. Pages show a friendly message instead.</summary>
public sealed class LettersApiUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Outcome of POST /api/letters.</summary>
public abstract record CreateLetterResult
{
    public sealed record Accepted(CreateLetterResponse Response) : CreateLetterResult;

    /// <summary>400: field → messages (keys as on the wire: letterText, childName, country).</summary>
    public sealed record Invalid(IReadOnlyDictionary<string, string[]> Errors) : CreateLetterResult;

    /// <summary>403 / 422 / 429 / anything else: one kind message for the whole form.</summary>
    public sealed record Rejected(HttpStatusCode Status, string Message) : CreateLetterResult;
}

/// <summary>Typed client for letters-api (contracts in Factory.Shared.Api, camelCase JSON).</summary>
public sealed class LettersApiClient(HttpClient http, ILogger<LettersApiClient> logger)
{
    private static readonly JsonSerializerOptions Json = FactoryBus.Json;

    public async Task<CreateLetterResult> CreateLetterAsync(CreateLetterRequest request, string? clientIp, CancellationToken ct)
    {
        using var msg = new HttpRequestMessage(HttpMethod.Post, "api/letters")
        {
            Content = JsonContent.Create(request, options: Json),
        };
        if (!string.IsNullOrEmpty(clientIp)) msg.Headers.TryAddWithoutValidation("X-Forwarded-For", clientIp);

        HttpResponseMessage res;
        try
        {
            res = await http.SendAsync(msg, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("letters-api unreachable for {Operation}: {Error}", "create-letter", ex.GetType().Name);
            throw new LettersApiUnavailableException("letters-api unreachable", ex);
        }

        using (res)
        {
            switch (res.StatusCode)
            {
                case HttpStatusCode.Accepted or HttpStatusCode.OK or HttpStatusCode.Created:
                    var body = await ReadAsync<CreateLetterResponse>(res, "create-letter", ct);
                    return new CreateLetterResult.Accepted(body);

                case HttpStatusCode.BadRequest:
                    var problem = await TryReadAsync<ValidationProblem>(res, ct);
                    var errors = problem?.Errors is { Count: > 0 } e
                        ? e
                        : new Dictionary<string, string[]> { [""] = [problem?.Title ?? "Santa could not read that letter. Please check it and try again."] };
                    return new CreateLetterResult.Invalid(errors);

                case HttpStatusCode.Forbidden:
                    return new CreateLetterResult.Rejected(res.StatusCode, "We could not check that you are a human (not a very clever reindeer). Please try again.");

                case HttpStatusCode.UnprocessableEntity:
                    var p = await TryReadAsync<ValidationProblem>(res, ct);
                    return new CreateLetterResult.Rejected(res.StatusCode,
                        string.IsNullOrWhiteSpace(p?.Title) ? "The elves could not accept this letter. Could you write it a little differently?" : p.Title!);

                case HttpStatusCode.TooManyRequests:
                    return new CreateLetterResult.Rejected(res.StatusCode, "Whoa, that is a lot of letters! The mailroom elves need a short break — please try again in a minute.");

                default:
                    logger.LogWarning("letters-api answered {StatusCode} for {Operation}", (int)res.StatusCode, "create-letter");
                    throw new LettersApiUnavailableException($"letters-api answered {(int)res.StatusCode}");
            }
        }
    }

    /// <summary>GET /api/letters/{id}; null when the letter does not exist.</summary>
    public Task<LetterDto?> GetLetterAsync(string id, CancellationToken ct) =>
        GetAsync<LetterDto>($"api/letters/{Uri.EscapeDataString(id)}", "get-letter", allowNotFound: true, ct);

    public async Task<GiftPageDto> GetGiftsAsync(string? region, string? day, string? q, string? who, int page, CancellationToken ct)
    {
        var query = new List<string>();
        if (!string.IsNullOrEmpty(region)) query.Add("region=" + Uri.EscapeDataString(region));
        if (!string.IsNullOrEmpty(day)) query.Add("day=" + Uri.EscapeDataString(day));
        if (!string.IsNullOrEmpty(q)) query.Add("q=" + Uri.EscapeDataString(q));
        if (!string.IsNullOrEmpty(who)) query.Add("who=" + Uri.EscapeDataString(who));
        query.Add("page=" + page.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return (await GetAsync<GiftPageDto>("api/gifts?" + string.Join('&', query), "get-gifts", allowNotFound: false, ct))!;
    }

    public async Task<OpsSummaryDto> GetOpsSummaryAsync(CancellationToken ct) =>
        (await GetAsync<OpsSummaryDto>("api/ops/summary", "get-ops", allowNotFound: false, ct))!;

    public async Task<StatsDto> GetStatsAsync(CancellationToken ct) =>
        (await GetAsync<StatsDto>("api/stats", "get-stats", allowNotFound: false, ct))!;

    private async Task<T?> GetAsync<T>(string path, string operation, bool allowNotFound, CancellationToken ct) where T : class
    {
        HttpResponseMessage res;
        try
        {
            res = await http.GetAsync(path, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("letters-api unreachable for {Operation}: {Error}", operation, ex.GetType().Name);
            throw new LettersApiUnavailableException("letters-api unreachable", ex);
        }

        using (res)
        {
            if (allowNotFound && res.StatusCode == HttpStatusCode.NotFound) return null;
            if (!res.IsSuccessStatusCode)
            {
                logger.LogWarning("letters-api answered {StatusCode} for {Operation}", (int)res.StatusCode, operation);
                throw new LettersApiUnavailableException($"letters-api answered {(int)res.StatusCode}");
            }
            return await ReadAsync<T>(res, operation, ct);
        }
    }

    private async Task<T> ReadAsync<T>(HttpResponseMessage res, string operation, CancellationToken ct) where T : class
    {
        try
        {
            return await res.Content.ReadFromJsonAsync<T>(Json, ct) ?? throw new JsonException("empty body");
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("letters-api sent an unreadable body for {Operation}: {Error}", operation, ex.GetType().Name);
            throw new LettersApiUnavailableException("letters-api body unreadable", ex);
        }
    }

    private static async Task<T?> TryReadAsync<T>(HttpResponseMessage res, CancellationToken ct) where T : class
    {
        try { return await res.Content.ReadFromJsonAsync<T>(Json, ct); }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or HttpRequestException) { return null; }
    }

    /// <summary>Subset of RFC 7807 (ValidationProblemDetails) that letters-api sends on 400/422.</summary>
    private sealed record ValidationProblem(string? Title, string? Detail, Dictionary<string, string[]>? Errors);
}
