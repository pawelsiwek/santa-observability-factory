using Factory.Shared;
using Factory.Shared.Telemetry;
using LettersWeb;
using LettersWeb.Api;
using LettersWeb.Endpoints;

var builder = WebApplication.CreateBuilder(args);

var options = LettersWebOptions.FromEnvironment();
builder.Services.AddSingleton(options);

builder.Services.AddFactoryTelemetry("letters-web");

var apiBase = new Uri(options.LettersApiUrl.TrimEnd('/') + "/");
builder.Services.AddHttpClient<LettersApiClient>(c =>
    {
        c.BaseAddress = apiBase;
        c.Timeout = TimeSpan.FromSeconds(10);
    })
    // Request URLs can carry a gallery search term (possibly a first name): keep HttpClient's own logging off.
    .RemoveAllLoggers();
builder.Services.AddHttpClient(LettersApiHealthCheck.ClientName, c =>
    {
        c.BaseAddress = apiBase;
        c.Timeout = TimeSpan.FromSeconds(3);
    })
    .RemoveAllLoggers();

builder.Services.AddHealthChecks()
    .AddCheck<LettersApiHealthCheck>("letters-api", tags: [HealthEndpoints.ReadyTag]);

builder.Services.AddRazorPages();
builder.Services.AddAntiforgery(o =>
{
    o.Cookie.Name = "sof-af";
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest; // TLS ends at the Container Apps ingress
});

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
}
app.UseStatusCodePagesWithReExecute("/Error", "?code={0}");

// No HTTPS redirection / HSTS here: Container Apps ingress terminates TLS and the container listens on plain 8080.

app.UseRouting();

app.MapFactoryHealth();
app.MapStaticAssets();
app.MapDataEndpoints();
app.MapRazorPages().WithStaticAssets();

app.Run();
