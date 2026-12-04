using System.Diagnostics;
using Azure.Monitor.OpenTelemetry.AspNetCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Factory.Shared.Telemetry;

public static class FactoryTelemetry
{
    public const string ServiceNamespace = "santa-factory";
    public const string MeterName = "Factory";
    public const string ActivitySourceName = "Factory";

    public static readonly ActivitySource Source = new(ActivitySourceName);

    /// <summary>
    /// OpenTelemetry for one factory service: Azure Monitor distro when APPLICATIONINSIGHTS_CONNECTION_STRING is set,
    /// plain OTLP when OTEL_EXPORTER_OTLP_ENDPOINT is set (Aspire dashboard / collector), and a second OTLP exporter
    /// behind OTEL_EXPORTER_DYNATRACE=true (local runs; on Azure the otel-gateway collector fans out instead).
    /// </summary>
    public static IServiceCollection AddFactoryTelemetry(this IServiceCollection services, string serviceName)
    {
        // Azure SDK activity sources (Service Bus, Blob, OpenAI) are experimental; opt in.
        AppContext.SetSwitch("Azure.Experimental.EnableActivitySource", true);

        var version = Environment.GetEnvironmentVariable(FactoryEnv.Revision) ?? "local";
        var attributes = new Dictionary<string, object>
        {
            ["service.name"] = serviceName,
            ["service.namespace"] = ServiceNamespace,
            ["service.version"] = version,
            ["deployment.environment"] = "demo",
        };

        var otel = services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(serviceName, ServiceNamespace, version).AddAttributes(attributes))
            .WithTracing(t => t
                .AddSource(ActivitySourceName)
                .AddSource("Azure.*")
                .AddNpgsql())
            .WithMetrics(m => m
                .AddMeter(MeterName)
                // Built-in .NET meters (OTel semantic conventions), registered explicitly so the set is the same whatever
                // exporter is on: http.server.* / kestrel.* (ASP.NET Core), http.client.* + dns.* (HttpClient), dotnet.* (runtime),
                // db.client.connections.* (Npgsql pool — F6). The Azure Monitor distro adds most of these itself; OTLP does not.
                .AddMeter("Microsoft.AspNetCore.Hosting", "Microsoft.AspNetCore.Server.Kestrel", "Microsoft.AspNetCore.Routing",
                          "System.Net.Http", "System.Net.NameResolution", "System.Runtime", "Npgsql")
                .AddView("time_to_delivery_seconds", new ExplicitBucketHistogramConfiguration { Boundaries = [60, 120, 300, 600, 900, 1200, 1800, 2700, 3600, 7200] })
                .AddView("sleigh_departure_delay_seconds", new ExplicitBucketHistogramConfiguration { Boundaries = [0, 30, 60, 120, 300, 600, 1200] })
                .AddView("sleigh_load_factor", new ExplicitBucketHistogramConfiguration { Boundaries = [0.1, 0.25, 0.5, 0.75, 0.9, 1.0] }));

        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(FactoryEnv.AppInsightsConnection)))
        {
            // OTEL_SAMPLING_RATIO (0..1, default 1 = keep every trace). Fixed-rate sampling: error ratios stay representative,
            // ingestion scales down with it. Metrics and logs are not sampled.
            var ratio = float.TryParse(Environment.GetEnvironmentVariable("OTEL_SAMPLING_RATIO"), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var r) ? Math.Clamp(r, 0.01F, 1F) : 1F;
            otel.UseAzureMonitor(o => o.SamplingRatio = ratio);
        }
        else
        {
            // Local: ASP.NET Core / HttpClient instrumentation that the distro would otherwise add.
            otel.WithTracing(t => t.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation())
                .WithMetrics(m => m.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddRuntimeInstrumentationIfAvailable());
        }

        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT")))
        {
            // Local Aspire dashboard, or on Azure the Container Apps managed OpenTelemetry agent (which injects this variable
            // and fans out to Dynatrace) — all three signals, next to the Azure Monitor exporter above.
            otel.UseOtlpExporter();
        }
        else if (string.Equals(Environment.GetEnvironmentVariable(FactoryEnv.DynatraceExporter), "true", StringComparison.OrdinalIgnoreCase))
        {
            // In-process Dynatrace exporter for local runs without the otel-gateway. On Azure the gateway (stage gateway) does
            // this fan-out; the endpoint and token come from DT_OTLP_ENDPOINT / DT_API_TOKEN, separate from Azure Monitor.
            var endpoint = Environment.GetEnvironmentVariable("DT_OTLP_ENDPOINT");
            var token = Environment.GetEnvironmentVariable("DT_API_TOKEN");
            if (!string.IsNullOrEmpty(endpoint))
            {
                otel.WithTracing(t => t.AddOtlpExporter("dynatrace", o => Configure(o, endpoint, "v1/traces", token)))
                    .WithMetrics(m => m.AddOtlpExporter("dynatrace", (o, reader) =>
                    {
                        Configure(o, endpoint, "v1/metrics", token);
                        reader.TemporalityPreference = OpenTelemetry.Metrics.MetricReaderTemporalityPreference.Delta; // Dynatrace rejects cumulative
                    }));
            }
        }

        services.AddSingleton<FactoryMetrics>();
        return services;
    }

    private static void Configure(OpenTelemetry.Exporter.OtlpExporterOptions o, string endpoint, string path, string? token)
    {
        o.Endpoint = new Uri(endpoint.TrimEnd('/') + "/" + path);
        o.Protocol = OpenTelemetry.Exporter.OtlpExportProtocol.HttpProtobuf;
        if (!string.IsNullOrEmpty(token)) o.Headers = $"Authorization=Api-Token {token}";
    }

    /// <summary>
    /// Start the consumer span for one message. The Service Bus processor span (Activity.Current) already carries a link to the
    /// producer; when it is missing we create a new root with an explicit link, so queue wait shows as a gap, never as a child.
    /// </summary>
    public static Activity? StartConsumerActivity(string name, string? diagnosticId, string letterId, string? region, bool synthetic)
    {
        Activity? activity;
        if (Activity.Current is not null)
        {
            activity = Source.StartActivity(name, ActivityKind.Internal);
        }
        else
        {
            var links = new List<ActivityLink>();
            if (!string.IsNullOrEmpty(diagnosticId) && ActivityContext.TryParse(diagnosticId, null, out var ctx)) links.Add(new ActivityLink(ctx));
            activity = Source.StartActivity(name, ActivityKind.Consumer, parentContext: default, links: links);
        }
        activity.Tag(letterId, region, synthetic);
        return activity;
    }

    public static void Tag(this Activity? activity, string letterId, string? region, bool synthetic)
    {
        if (activity is null) return;
        activity.SetTag("letter.id", letterId);
        if (region is not null) activity.SetTag("letter.region", region);
        activity.SetTag("letter.synthetic", synthetic);
    }
}
