using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace Factory.Shared.Db;

public static class FactoryDb
{
    private static readonly string[] PostgresScopes = ["https://ossrdbms-aad.database.windows.net/.default"];

    /// <summary>
    /// Builds the data source: POSTGRES_CONNECTION locally; on Azure POSTGRES_HOST + POSTGRES_USER with an Entra token
    /// as the password (managed identity), refreshed every 30 min.
    /// </summary>
    public static NpgsqlDataSource CreateDataSource(TokenCredential? credential = null)
    {
        var maxPool = int.TryParse(Environment.GetEnvironmentVariable(FactoryEnv.PostgresMaxPoolSize), out var mp) ? mp : 10;
        var conn = Environment.GetEnvironmentVariable(FactoryEnv.PostgresConnection);
        NpgsqlDataSourceBuilder builder;
        if (!string.IsNullOrEmpty(conn))
        {
            var csb = new NpgsqlConnectionStringBuilder(conn);
            if (!conn.Contains("Maximum Pool Size", StringComparison.OrdinalIgnoreCase)) csb.MaxPoolSize = maxPool;
            csb.SearchPath = "factory,public";
            csb.GssEncryptionMode = GssEncryptionMode.Disable;
            builder = new NpgsqlDataSourceBuilder(csb.ConnectionString);
        }
        else
        {
            var host = Environment.GetEnvironmentVariable(FactoryEnv.PostgresHost)
                ?? throw new InvalidOperationException($"Set {FactoryEnv.PostgresConnection} or {FactoryEnv.PostgresHost}.");
            var csb = new NpgsqlConnectionStringBuilder
            {
                Host = host,
                Database = Environment.GetEnvironmentVariable(FactoryEnv.PostgresDatabase) ?? "factory",
                Username = Environment.GetEnvironmentVariable(FactoryEnv.PostgresUser) ?? "id-santa-factory",
                SslMode = SslMode.Require,
                MaxPoolSize = maxPool,
                SearchPath = "factory,public",
                GssEncryptionMode = GssEncryptionMode.Disable,
            };
            builder = new NpgsqlDataSourceBuilder(csb.ConnectionString);
            var cred = credential ?? FactoryCredential.Create();
            builder.UsePeriodicPasswordProvider(
                async (_, ct) => (await cred.GetTokenAsync(new TokenRequestContext(PostgresScopes), ct)).Token,
                TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(5));
        }
        builder.EnableParameterLogging(false);
        return builder.Build();
    }

    public static IServiceCollection AddFactoryDb(this IServiceCollection services, bool migrate = false)
    {
        Dapper.DefaultTypeMap.MatchNamesWithUnderscores = true;
        services.AddSingleton(_ => CreateDataSource());
        if (migrate) services.AddHostedService<MigrationHostedService>();
        services.AddHealthChecks().AddCheck<DbHealthCheck>("postgres", tags: [HealthEndpoints.ReadyTag]);
        return services;
    }
}

public static class FactoryCredential
{
    public static TokenCredential Create()
    {
        var clientId = Environment.GetEnvironmentVariable(FactoryEnv.AzureClientId);
        return string.IsNullOrEmpty(clientId)
            ? new DefaultAzureCredential()
            : new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(clientId));
    }
}

internal sealed class DbHealthCheck(NpgsqlDataSource db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            await ExecuteCheckAsync(timeout.Token).WaitAsync(timeout.Token);
            return HealthCheckResult.Healthy();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex) when (timeout.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy("postgres check timed out", ex);
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("postgres unreachable", ex);
        }
    }

    private async Task ExecuteCheckAsync(CancellationToken cancellationToken)
    {
        await using var cmd = db.CreateCommand("select 1");
        await cmd.ExecuteScalarAsync(cancellationToken);
    }
}
