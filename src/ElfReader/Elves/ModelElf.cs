using System.ClientModel;
using System.ClientModel.Primitives;
using System.Text.Json;
using Azure.AI.OpenAI;
using Factory.Shared.Db;
using Factory.Shared.Messaging;
using Factory.Shared.Telemetry;
using OpenAI.Chat;

namespace ElfReader.Elves;

/// <summary>Chat model (gpt-4.1-mini by default) with a strict JSON schema. The letter is user content between delimiters (prompt-injection hygiene).</summary>
public sealed class ModelElf : IElf
{
    private const string Schema = """
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["giftTitle", "imagePrompt", "niceScore", "language", "safety", "note"],
          "properties": {
            "giftTitle":   { "type": "string" },
            "imagePrompt": { "type": "string" },
            "niceScore":   { "type": "number" },
            "language":    { "type": "string" },
            "safety":      { "type": "string", "enum": ["ok", "redirect"] },
            "note":        { "type": "string" }
          }
        }
        """;

    private readonly ChatClient _chat;
    private readonly string _deployment;
    private readonly string _systemPrompt;
    private readonly FactoryMetrics _metrics;

    public ModelElf(ReaderOptions options, FactoryMetrics metrics)
    {
        _deployment = options.Deployment;
        _metrics = metrics;
        // Retries are ours (Service Bus redelivery), so every 429 is visible as a dependency failure and in openai_requests_total.
        var clientOptions = new AzureOpenAIClientOptions { RetryPolicy = new ClientRetryPolicy(maxRetries: 0), NetworkTimeout = TimeSpan.FromSeconds(30) };
        _chat = new AzureOpenAIClient(new Uri(options.Endpoint!), FactoryCredential.Create(), clientOptions).GetChatClient(options.Deployment);
        using var s = typeof(ModelElf).Assembly.GetManifestResourceStream("elf-reader.system.md")!;
        using var r = new StreamReader(s);
        _systemPrompt = r.ReadToEnd();
    }

    public async Task<WorkOrder> ReadAsync(string letterText, CancellationToken ct)
    {
        var opts = new ChatCompletionOptions
        {
            ResponseFormat = ChatResponseFormat.CreateJsonSchemaFormat("work_order", BinaryData.FromString(Schema), jsonSchemaIsStrict: true),
            // No Temperature: reasoning models (gpt-5-mini) reject it; the strict schema keeps the output stable anyway.
            MaxOutputTokenCount = 300,
        };
        ChatMessage[] messages =
        [
            new SystemChatMessage(_systemPrompt),
            new UserChatMessage($"<<<LETTER\n{letterText.Replace("LETTER>>>", "LETTER> > >", StringComparison.Ordinal)}\nLETTER>>>"),
        ];
        try
        {
            ChatCompletion completion = await _chat.CompleteChatAsync(messages, opts, ct);
            _metrics.OpenAiRequests.Add(1, new("deployment", _deployment), new("status_code", "200"));
            var json = completion.Content[0].Text;
            return JsonSerializer.Deserialize<WorkOrder>(json, FactoryBus.Json) ?? throw new InvalidDataException("Elf returned an empty work order");
        }
        catch (ClientResultException ex)
        {
            _metrics.OpenAiRequests.Add(1, new("deployment", _deployment), new("status_code", ex.Status.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            throw;
        }
    }
}
