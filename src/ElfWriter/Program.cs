using ElfWriter;
using ElfWriter.Traffic;
using ElfWriter.Workers;
using Factory.Shared;

var builder = WorkerHost.CreateBuilder("elf-writer", args, bus: false);
var options = new WriterOptions();
builder.Services.AddSingleton(options);
builder.Services.AddSingleton<LetterPool>();
builder.Services.AddHttpClient("letters-api", c => c.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddSingleton<HistorySeeder>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<HistorySeeder>());
builder.Services.AddHostedService<LetterWriter>();

builder.BuildAndMap("elf-writer").Run();
