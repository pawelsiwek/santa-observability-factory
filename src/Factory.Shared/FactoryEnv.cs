namespace Factory.Shared;

/// <summary>Environment variable names shared by all services and by infra/apps.bicep. Never rename one without changing Bicep.</summary>
public static class FactoryEnv
{
    // Connectivity. On Azure every client uses DefaultAzureCredential with AZURE_CLIENT_ID (user-assigned identity).
    public const string AzureClientId = "AZURE_CLIENT_ID";
    public const string ServiceBusFqdn = "SERVICEBUS_FQDN";               // sb-xxx.servicebus.windows.net (Azure)
    public const string ServiceBusConnection = "SERVICEBUS_CONNECTION";   // connection string (local emulator only)
    public const string PostgresHost = "POSTGRES_HOST";                   // Azure: Entra token auth as POSTGRES_USER
    public const string PostgresDatabase = "POSTGRES_DB";
    public const string PostgresUser = "POSTGRES_USER";                   // = identity name id-santa-factory
    public const string PostgresConnection = "POSTGRES_CONNECTION";       // full connection string (local only)
    public const string PostgresMaxPoolSize = "POSTGRES_MAX_POOL_SIZE";   // default 10 (F6)
    public const string StorageBlobEndpoint = "STORAGE_BLOB_ENDPOINT";    // https://stxxx.blob.core.windows.net
    public const string StorageConnection = "STORAGE_CONNECTION";         // local Azurite only
    public const string GiftsPublicBaseUrl = "GIFTS_PUBLIC_BASE_URL";     // base URL the browser uses for gifts/{id}.png
    public const string OpenAiEndpoint = "AZURE_OPENAI_ENDPOINT";
    public const string OpenAiChatDeployment = "OPENAI_CHAT_DEPLOYMENT";  // default elf-chat (deployment name, see infra/modules/naming.bicep)
    public const string OpenAiImageDeployment = "OPENAI_IMAGE_DEPLOYMENT";// default elf-paint (deployment name, see infra/modules/naming.bicep)
    public const string ContentSafetyEndpoint = "CONTENT_SAFETY_ENDPOINT";
    public const string TurnstileSecret = "TURNSTILE_SECRET";             // Container Apps secret
    public const string TurnstileSiteKey = "TURNSTILE_SITE_KEY";
    public const string LettersApiUrl = "LETTERS_API_URL";                // letters-web / elf-writer → letters-api
    public const string AppInsightsConnection = "APPLICATIONINSIGHTS_CONNECTION_STRING";
    public const string DynatraceExporter = "OTEL_EXPORTER_DYNATRACE";    // true → in-process OTLP exporter to Dynatrace (local runs; Azure uses the otel-gateway)
    public const string Revision = "CONTAINER_APP_REVISION";              // set by Container Apps
    public const string DeadlineMinutes = "DEADLINE_MIN";                 // default 45
    public const string ElfWriterKey = "ELF_WRITER_KEY";                  // shared secret: letters-api accepts synthetic letters only with it
    public const string PoolSize = "POOL_SIZE";                           // cached image pool size, default 200
    public const string OpenAiOffline = "OPENAI_OFFLINE";                 // true → offline elf / pool only (local, tests)
}
