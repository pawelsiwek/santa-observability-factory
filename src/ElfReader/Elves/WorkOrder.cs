namespace ElfReader.Elves;

/// <summary>Structured output of the elf (schema in prompts/elf-reader.system.md).</summary>
public sealed record WorkOrder(string GiftTitle, string ImagePrompt, double NiceScore, string Language, string Safety, string Note);

public interface IElf
{
    Task<WorkOrder> ReadAsync(string letterText, CancellationToken ct);
}
