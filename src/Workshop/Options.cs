using Factory.Shared;

namespace Workshop;

public sealed class WorkshopOptions
{
    public int ElfCount { get; init; } = Math.Max(1, Env.Int("ELF_COUNT", 8));
    /// <summary>Elves reserved for real letters (gift-specs-priority).</summary>
    public int PriorityElfCount { get; init; } = Math.Max(1, Env.Int("PRIORITY_ELF_COUNT", 2));
    public double ProductionSeconds { get; init; } = Env.Double("PRODUCTION_SECONDS", 20);
    public double DefectRate { get; init; } = Env.Double("DEFECT_RATE", 0.03);
    public int ImageDailyCap { get; init; } = Env.Int("IMAGE_DAILY_CAP", 150);
    /// <summary>Images of the daily cap kept for real children: synthetic REAL_IMAGE draws stop at cap minus this and fall back to the pool.</summary>
    public int ImageRealReserve { get; init; } = Math.Max(0, Env.Int("IMAGE_REAL_RESERVE", 30));
    public int ImageBufferMb { get; init; } = Env.Int("WS_IMAGE_BUFFER_MB", 0);
    public int PoolSize { get; init; } = Math.Max(1, Env.Int(FactoryEnv.PoolSize, 200));
    public string? OpenAiEndpoint { get; init; } = Env.Str(FactoryEnv.OpenAiEndpoint);
    public string ImageDeployment { get; init; } = Env.Str(FactoryEnv.OpenAiImageDeployment, "elf-paint");
    public string ImageApiVersion { get; init; } = Env.Str("OPENAI_IMAGE_API_VERSION", "2025-04-01-preview");
    /// <summary>"deployments" = Azure OpenAI /openai/deployments/{d}/images/generations; "v1" = Foundry /openai/v1/images/generations with model=deployment (MAI models).</summary>
    public string ImageApiStyle { get; init; } = Env.Str("OPENAI_IMAGE_API_STYLE", "deployments");
    public string? FoundryEndpoint { get; init; } = Env.Str("FOUNDRY_ENDPOINT");
    public bool Offline { get; init; } = Env.Bool(FactoryEnv.OpenAiOffline) || Env.Str(FactoryEnv.OpenAiEndpoint) is null;
    public string? GiftsPublicBaseUrl { get; init; } = Env.Str(FactoryEnv.GiftsPublicBaseUrl)?.TrimEnd('/');
    public TimeSpan BudgetBackoff { get; init; } = TimeSpan.FromSeconds(Env.Int("BUDGET_BACKOFF_SECONDS", 60));
    public int MaxDefectRequeues { get; init; } = 2;
}
