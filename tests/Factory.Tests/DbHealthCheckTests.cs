using System.Net;
using System.Net.Sockets;
using Factory.Shared.Db;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Factory.Tests;

public sealed class DbHealthCheckTests
{
    [Fact]
    public async Task Slow_connection_reports_check_timeout()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            await using var db = CreateDataSource(listener);
            using var services = CreateServices(db);
            var (check, context) = CreateCheck(services);

            var resultTask = check.CheckHealthAsync(context);
            using var connection = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5));
            var result = await resultTask.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(HealthStatus.Unhealthy, result.Status);
            Assert.Equal("postgres check timed out", result.Description);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Caller_cancellation_is_propagated()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            await using var db = CreateDataSource(listener);
            using var services = CreateServices(db);
            using var cancellation = new CancellationTokenSource();
            var (check, context) = CreateCheck(services);

            var resultTask = check.CheckHealthAsync(context, cancellation.Token);
            using var connection = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => resultTask.WaitAsync(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Failed_connection_reports_postgres_unreachable()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        await using var db = CreateDataSource(listener);
        listener.Stop();
        using var services = CreateServices(db);
        var (check, context) = CreateCheck(services);

        var result = await check.CheckHealthAsync(context);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Equal("postgres unreachable", result.Description);
    }

    private static NpgsqlDataSource CreateDataSource(TcpListener listener)
        => NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1",
            Port = ((IPEndPoint)listener.LocalEndpoint).Port,
            Username = "factory",
            Database = "factory",
            SslMode = SslMode.Disable,
            Pooling = false,
        }.ConnectionString);

    private static ServiceProvider CreateServices(NpgsqlDataSource db)
    {
        var services = new ServiceCollection();
        services.AddFactoryDb();
        services.AddSingleton(db);
        return services.BuildServiceProvider();
    }

    private static (IHealthCheck Check, HealthCheckContext Context) CreateCheck(ServiceProvider services)
    {
        var registration = services.GetRequiredService<IOptions<HealthCheckServiceOptions>>()
            .Value.Registrations.Single(r => r.Name == "postgres");
        return (registration.Factory(services), new HealthCheckContext { Registration = registration });
    }
}
