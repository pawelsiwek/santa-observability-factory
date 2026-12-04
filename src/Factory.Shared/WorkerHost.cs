using Factory.Shared.Db;
using Factory.Shared.Messaging;
using Factory.Shared.Telemetry;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Factory.Shared;

/// <summary>Common composition for the worker services: telemetry, DB (+migrations), Service Bus, /healthz + /readyz.</summary>
public static class WorkerHost
{
    public static WebApplicationBuilder CreateBuilder(string serviceName, string[] args, bool bus = true)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Services.AddFactoryTelemetry(serviceName);
        builder.Services.AddFactoryDb(migrate: true);
        if (bus) builder.Services.AddFactoryBus();
        return builder;
    }

    public static WebApplication BuildAndMap(this WebApplicationBuilder builder, string serviceName)
    {
        var app = builder.Build();
        app.MapFactoryHealth();
        app.MapGet("/", () => $"{serviceName} · Santa Observable Factory");
        return app;
    }
}
