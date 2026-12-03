using System.Reflection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Factory.Shared.Db;

/// <summary>Applies embedded SQL migrations in name order, once each, under an advisory lock (idempotent, safe on concurrent starts).</summary>
public static class Migrator
{
    private const long LockKey = 0x5A17A;

    public static async Task MigrateAsync(NpgsqlDataSource db, ILogger logger, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await Exec(conn, $"select pg_advisory_lock({LockKey})", ct);
        try
        {
            await Exec(conn, "create schema if not exists factory; create table if not exists factory.schema_migrations (name text primary key, applied_at timestamptz not null default now())", ct);
            var asm = typeof(Migrator).Assembly;
            foreach (var res in asm.GetManifestResourceNames().Where(n => n.EndsWith(".sql", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
            {
                var name = res[(res.IndexOf("Migrations.", StringComparison.Ordinal) + "Migrations.".Length)..];
                await using (var check = new NpgsqlCommand("select 1 from factory.schema_migrations where name = $1", conn))
                {
                    check.Parameters.AddWithValue(name);
                    if (await check.ExecuteScalarAsync(ct) is not null) continue;
                }
                var sql = await ReadAsync(asm, res);
                await using var tx = await conn.BeginTransactionAsync(ct);
                await using (var cmd = new NpgsqlCommand(sql, conn, tx)) await cmd.ExecuteNonQueryAsync(ct);
                await using (var mark = new NpgsqlCommand("insert into factory.schema_migrations(name) values ($1)", conn, tx))
                {
                    mark.Parameters.AddWithValue(name);
                    await mark.ExecuteNonQueryAsync(ct);
                }
                await tx.CommitAsync(ct);
                logger.LogInformation("Applied migration {Migration}", name);
            }
        }
        finally
        {
            await Exec(conn, $"select pg_advisory_unlock({LockKey})", CancellationToken.None);
        }
    }

    private static async Task<string> ReadAsync(Assembly asm, string res)
    {
        await using var s = asm.GetManifestResourceStream(res)!;
        using var r = new StreamReader(s);
        return await r.ReadToEndAsync();
    }

    private static async Task Exec(NpgsqlConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}

/// <summary>Runs migrations before the app starts serving (retries while Postgres is still starting).</summary>
internal sealed class MigrationHostedService(NpgsqlDataSource db, ILogger<MigrationHostedService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await Migrator.MigrateAsync(db, logger, cancellationToken);
                return;
            }
            catch (Exception ex) when (attempt < 30 && ex is NpgsqlException or System.Net.Sockets.SocketException or TimeoutException)
            {
                logger.LogWarning("Database not ready (attempt {Attempt}): {Error}", attempt, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            }
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
