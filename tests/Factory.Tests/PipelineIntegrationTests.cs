using Azure.Messaging.ServiceBus;
using Dapper;
using DotNet.Testcontainers.Configurations;
using ElfReader;
using ElfReader.Elves;
using ElfReader.Workers;
using Factory.Shared;
using Factory.Shared.Contracts;
using Factory.Shared.Db;
using Factory.Shared.Domain;
using Factory.Shared.Messaging;
using Factory.Shared.Telemetry;
using Logistics;
using Logistics.Workers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Testcontainers.PostgreSql;
using Testcontainers.ServiceBus;
using Workshop;
using Workshop.Painting;
using Workshop.Workers;
using Xunit.Abstractions;

namespace Factory.Tests;

/// <summary>
/// One letter through elf-reader → workshop (pool mode) → logistics on the Service Bus emulator + Postgres container.
/// Skipped when Docker is not available (set FACTORY_SKIP_INTEGRATION=1 to skip explicitly).
/// </summary>
public sealed class PipelineIntegrationTests(ITestOutputHelper output)
{
    [SkippableFact]
    public async Task Letter_goes_from_received_to_delivered()
    {
        Skip.If(Environment.GetEnvironmentVariable("FACTORY_SKIP_INTEGRATION") == "1", "integration tests disabled");
        Skip.IfNot(File.Exists("/var/run/docker.sock") || Environment.GetEnvironmentVariable("DOCKER_HOST") is not null, "Docker not available");
        TestcontainersSettings.ResourceReaperEnabled = false;

        var configPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../local/servicebus-config.json"));
        await using var pg = new PostgreSqlBuilder("postgres:17-alpine").WithDatabase("factory").Build();
        await using var sb = new ServiceBusBuilder("mcr.microsoft.com/azure-messaging/servicebus-emulator:latest")
            .WithAcceptLicenseAgreement(true).WithConfig(configPath).Build();
        await Task.WhenAll(pg.StartAsync(), sb.StartAsync());

        Environment.SetEnvironmentVariable(FactoryEnv.PostgresConnection, pg.GetConnectionString());
        Environment.SetEnvironmentVariable(FactoryEnv.ServiceBusConnection, sb.GetConnectionString());
        Environment.SetEnvironmentVariable(FactoryEnv.StorageConnection, "UseDevelopmentStorage=true");

        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton<FactoryMetrics>();
        builder.Services.AddFactoryDb(migrate: true);
        builder.Services.AddFactoryBus();
        builder.Services.AddSingleton(new ReaderOptions { Offline = true });
        builder.Services.AddSingleton<OfflineElf>();
        builder.Services.AddSingleton<IElf>(sp => sp.GetRequiredService<OfflineElf>());
        builder.Services.AddHostedService<LetterReader>();
        builder.Services.AddSingleton(new WorkshopOptions { Offline = true, ProductionSeconds = 1, DefectRate = 0, GiftsPublicBaseUrl = "http://gifts.test" });
        builder.Services.AddSingleton<ElfFloor>();
        builder.Services.AddSingleton<ImageBudget>();
        builder.Services.AddSingleton<GiftStore>();
        builder.Services.AddHostedService<GiftPainter>();
        builder.Services.AddSingleton(new LogisticsOptions { IntervalMinutes = 0.5, FlightMinutes = "0.1", Tick = TimeSpan.FromSeconds(1), Grounded = false });
        builder.Services.AddHostedService<ShelfStocker>();
        builder.Services.AddHostedService<Dispatcher>();
        using var host = builder.Build();
        await host.StartAsync();

        var health = await host.Services.GetRequiredService<HealthCheckService>()
            .CheckHealthAsync(r => r.Name == "postgres");
        Assert.Equal(HealthStatus.Healthy, health.Status);

        // What letters-api does on POST /api/letters.
        var db = host.Services.GetRequiredService<NpgsqlDataSource>();
        var id = Ids.NewLetterId();
        await using (var conn = await db.OpenConnectionAsync())
        {
            await conn.ExecuteAsync("""
                insert into factory.letters (id, child_name, country, region, letter_text, status, synthetic, received_at, deadline_at)
                values (@id, 'Zosia', 'PL', 'EU-North', 'Drogi Mikołaju, poproszę czerwony rower z dzwonkiem.', 'received', true, now(), now() + interval '45 minutes');
                insert into factory.letter_events (letter_id, stage) values (@id, 'received');
                """, new { id });
        }
        var sender = host.Services.GetRequiredService<ServiceBusClient>().CreateSender(Entities.LettersTopic);
        await sender.SendMessageAsync(FactoryBus.ToMessage(new LetterReceived(id, "PL", Regions.EuNorth, true, DateTimeOffset.UtcNow), id, true, Regions.EuNorth));

        string? status = null;
        var deadline = DateTime.UtcNow.AddMinutes(3);
        while (DateTime.UtcNow < deadline)
        {
            await using var conn = await db.OpenConnectionAsync();
            status = await conn.ExecuteScalarAsync<string>("select status from factory.letters where id = @id", new { id });
            if (status == LetterStatus.Delivered) break;
            await Task.Delay(1000);
        }

        await using (var conn = await db.OpenConnectionAsync())
        {
            var stages = (await conn.QueryAsync<string>("select stage from factory.letter_events where letter_id = @id order by at, id", new { id })).ToList();
            output.WriteLine(string.Join(" → ", stages));
            Assert.Equal(LetterStatus.Delivered, status);
            Assert.Equal(["received", "read", "painted", "packed", "shipped", "delivered"], stages);
            var row = await conn.QuerySingleAsync<(string GiftTitle, string ImageUrl, bool OnTime, string SleighRunId)>(
                "select gift_title, image_url, on_time, sleigh_run_id from factory.letters where id = @id", new { id });
            Assert.Equal("Red bicycle with a bell", row.GiftTitle);
            Assert.StartsWith("http://gifts.test/gifts/pool/", row.ImageUrl);
            Assert.True(row.OnTime);
            Assert.StartsWith("SL-", row.SleighRunId);
        }
        await host.StopAsync();
    }
}
