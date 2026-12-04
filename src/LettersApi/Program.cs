using Azure.Messaging.ServiceBus;
using Factory.Shared;
using Factory.Shared.Contracts;
using Factory.Shared.Db;
using Factory.Shared.Messaging;
using Factory.Shared.Telemetry;
using LettersApi;
using LettersApi.Endpoints;
using LettersApi.Services;

var builder = WebApplication.CreateBuilder(args);
var options = new ApiOptions();

builder.Services.AddSingleton(options);
builder.Services.AddFactoryTelemetry("letters-api");
builder.Services.AddFactoryDb(migrate: true);
builder.Services.AddFactoryBus();
builder.Services.AddSingleton(sp => sp.GetRequiredService<ServiceBusClient>().CreateSender(Entities.LettersTopic));
builder.Services.AddHttpClient<Turnstile>(c => c.Timeout = TimeSpan.FromSeconds(5));
builder.Services.AddSingleton<ContentGuard>();
builder.Services.AddHostedService<StuckLetterSweeper>();
builder.Services.AddLetterRateLimits(options);
builder.Services.AddProblemDetails();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase);

var app = builder.Build();

app.UseExceptionHandler();
app.UseMiddleware<SubmissionMeter>();   // before chaos: injected failures count against the SLI
app.UseMiddleware<ChaosMiddleware>();
app.UseRateLimiter();
app.MapFactoryHealth();
app.MapLetterEndpoints();
app.MapQueryEndpoints();
app.MapGet("/", () => Results.Text("letters-api · Santa Observable Factory"));

app.Run();
