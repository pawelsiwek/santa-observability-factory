using Factory.Shared;
using Factory.Shared.Domain;
using Workshop;
using Workshop.Painting;
using Workshop.Workers;

var builder = WorkerHost.CreateBuilder("workshop", args);
var options = new WorkshopOptions();
builder.Services.AddSingleton(options);
builder.Services.AddSingleton<ElfFloor>();
builder.Services.AddSingleton<ImageBudget>();
builder.Services.AddSingleton<GiftStore>();
builder.Services.AddHttpClient<ImagePainter>(c => c.Timeout = TimeSpan.FromSeconds(120));
builder.Services.AddHostedService<GiftPainter>();
builder.Services.AddHostedService<PriorityGiftPainter>();
builder.Services.AddHostedService<FloorHeartbeat>();

builder.BuildAndMap("workshop").Run();
