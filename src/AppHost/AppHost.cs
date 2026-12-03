using Aspire.Hosting.Dotnet;

// Local orchestration with .NET Aspire (HANDOFF D3): emulators + the six services as projects, Aspire dashboard for OTLP.
//   dotnet run --project src/AppHost
// The services read the same env vars as on Azure (Factory.Shared/FactoryEnv.cs); Aspire's connection strings are mapped onto them.

var builder = DistributedApplication.CreateBuilder(args);
var root = Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "..", ".."));
string Proj(string name) => Path.Combine(root, "src", name, name + ".csproj");

var postgres = builder.AddPostgres("postgres").WithDataVolume("santa-factory-pg");
var factoryDb = postgres.AddDatabase("factory");

// Same entities (topic letters/sub elf-reader, queues gift-specs + finished-goods, max delivery 5) as Azure and docker compose.
var serviceBus = builder.AddAzureServiceBus("servicebus")
    .RunAsEmulator(e => e.WithConfigurationFile(Path.Combine(root, "local", "servicebus-config.json")));

var storage = builder.AddAzureStorage("storage").RunAsEmulator();
var blobs = storage.AddBlobs("blobs");
var blobEndpoint = storage.GetEndpoint("blob");
var giftsBaseUrl = ReferenceExpression.Create($"{blobEndpoint}/devstoreaccount1");

// Compressed timings, like docker compose: a letter is delivered in a few minutes.
IResourceBuilder<DotnetProjectResource> Factory(IResourceBuilder<DotnetProjectResource> p, bool bus = true)
{
    p.WithEnvironment("POSTGRES_CONNECTION", factoryDb)
     .WithEnvironment("STORAGE_CONNECTION", blobs)
     .WithEnvironment("GIFTS_PUBLIC_BASE_URL", giftsBaseUrl)
     .WithEnvironment("AZURE_OPENAI_ENDPOINT", Environment.GetEnvironmentVariable("AZURE_OPENAI_ENDPOINT") ?? "")
     .WithEnvironment("ELF_WRITER_KEY", "local-elf-writer-key")
     .WithEnvironment("POOL_SIZE", "40")
     .WithEnvironment("SLEIGH_INTERVAL_MIN", "2")
     .WithEnvironment("FLIGHT_MINUTES", "1/1.5/2")
     .WaitFor(factoryDb);
    if (bus) p.WithEnvironment("SERVICEBUS_CONNECTION", serviceBus).WaitFor(serviceBus);
    return p;
}

var lettersApi = Factory(builder.AddDotnetProject("letters-api", Proj("LettersApi")))
    .WithHttpHealthCheck("/readyz");

builder.AddDotnetProject("letters-web", Proj("LettersWeb"))
    .WithEnvironment("LETTERS_API_URL", lettersApi.GetEndpoint("http"))
    .WithExternalHttpEndpoints()
    .WaitFor(lettersApi);

Factory(builder.AddDotnetProject("elf-reader", Proj("ElfReader")));

Factory(builder.AddDotnetProject("workshop", Proj("Workshop")))
    .WithEnvironment("PRODUCTION_SECONDS", "20");

Factory(builder.AddDotnetProject("logistics", Proj("Logistics")));

Factory(builder.AddDotnetProject("elf-writer", Proj("ElfWriter")), bus: false)
    .WithEnvironment("LETTERS_API_URL", lettersApi.GetEndpoint("http"))
    .WithEnvironment("RATE_PER_MIN", "6")
    .WithEnvironment("LOCAL_POOL_DIR", Path.Combine(root, "tools", "local-pool"))
    .WaitFor(lettersApi);

builder.Build().Run();
