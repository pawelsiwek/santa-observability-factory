using ElfReader;
using ElfReader.Elves;
using ElfReader.Workers;
using Factory.Shared;

var builder = WorkerHost.CreateBuilder("elf-reader", args);
var options = new ReaderOptions();
builder.Services.AddSingleton(options);
if (options.Offline) builder.Services.AddSingleton<IElf, OfflineElf>();
else builder.Services.AddSingleton<IElf, ModelElf>();
builder.Services.AddHostedService<LetterReader>();

builder.BuildAndMap("elf-reader").Run();
