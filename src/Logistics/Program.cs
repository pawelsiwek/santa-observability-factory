using Factory.Shared;
using Logistics;
using Logistics.Workers;

var builder = WorkerHost.CreateBuilder("logistics", args);
builder.Services.AddSingleton(new LogisticsOptions());
builder.Services.AddHostedService<ShelfStocker>();
builder.Services.AddSingleton<Dispatcher>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Dispatcher>());

builder.BuildAndMap("logistics").Run();
