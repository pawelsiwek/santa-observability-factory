using Factory.Shared;

namespace ElfReader;

public sealed class ReaderOptions
{
    public int LatencyMs { get; init; } = Env.Int("ER_LATENCY_MS", 0);
    public double FailRate { get; init; } = Env.Double("ER_FAIL_RATE", 0);
    public double NiceThreshold { get; init; } = 0.4;
    public int Concurrency { get; init; } = Env.Int("ER_CONCURRENCY", 4);
    public string? Endpoint { get; init; } = Env.Str(FactoryEnv.OpenAiEndpoint);
    public string Deployment { get; init; } = Env.Str(FactoryEnv.OpenAiChatDeployment, "elf-chat");
    public bool Offline { get; init; } = Env.Bool(FactoryEnv.OpenAiOffline) || Env.Str(FactoryEnv.OpenAiEndpoint) is null;

    /// <summary>ER_SYNTHETIC_MODEL_RATIO — share of elf-writer letters read by the model (default 1 = all). The rest go to the
    /// keyword elf: same pipeline, no token cost. Real children's letters always go to the model. Cost knob, not a chaos knob.</summary>
    public double SyntheticModelRatio { get; init; } = Math.Clamp(Env.Double("ER_SYNTHETIC_MODEL_RATIO", 1.0), 0, 1);
}
