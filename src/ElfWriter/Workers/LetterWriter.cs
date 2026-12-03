using System.Net.Http.Json;
using ElfWriter.Traffic;
using Factory.Shared.Api;

namespace ElfWriter.Workers;

/// <summary>Steady synthetic load against letters-api: Poisson arrivals × daily profile × burst; a few deliberate 4xx.</summary>
public sealed class LetterWriter(IHttpClientFactory httpFactory, LetterPool pool, WriterOptions options, HistorySeeder seeder, ILogger<LetterWriter> logger) : BackgroundService
{
    private readonly SemaphoreSlim _inFlight = new(16);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await seeder.Done.WaitAsync(stoppingToken);
        var started = DateTimeOffset.UtcNow;
        var tz = TrafficProfile.Zone(options.TimeZone);
        var rng = new Random();
        logger.LogInformation("elf-writer writing at {Rate}/min (profile {Profile}, burst {Burst})", options.RatePerMinute, options.DailyProfile, options.Burst);
        while (!stoppingToken.IsCancellationRequested)
        {
            var now = DateTimeOffset.UtcNow;
            var rate = TrafficProfile.RatePerMinute(options, now, tz, now - started);
            await Task.Delay(TrafficProfile.NextGap(rate, rng), stoppingToken);
            if (!await _inFlight.WaitAsync(0, stoppingToken)) continue; // shed load rather than queue up behind a slow API
            _ = SendOneAsync(rng.Next(), stoppingToken);
        }
    }

    private async Task SendOneAsync(int seed, CancellationToken ct)
    {
        try
        {
            var rng = new Random(seed);
            var letter = pool.Pick(rng, options.NaughtyRatio);
            var text = letter.Text;
            if (options.ClientErrors > 0 && rng.NextDouble() < options.ClientErrors)
                text = rng.Next(2) == 0 ? "" : new string('x', 2000); // deliberate 400s: 4xx must stay distinct from 5xx
            var req = new CreateLetterRequest(text, letter.ChildName, letter.Country, true, null, Synthetic: true,
                RealImage: rng.NextDouble() < options.RealImageRatio);
            using var msg = new HttpRequestMessage(HttpMethod.Post, $"{options.LettersApiUrl}/api/letters") { Content = JsonContent.Create(req) };
            if (options.ElfWriterKey is not null) msg.Headers.Add("X-Elf-Writer-Key", options.ElfWriterKey);
            var http = httpFactory.CreateClient("letters-api");
            using var resp = await http.SendAsync(msg, ct);
            if ((int)resp.StatusCode >= 500) logger.LogWarning("letters-api answered {Status}", (int)resp.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            if (!ct.IsCancellationRequested) logger.LogWarning("letters-api unreachable: {Error}", ex.Message);
        }
        finally
        {
            _inFlight.Release();
        }
    }
}
