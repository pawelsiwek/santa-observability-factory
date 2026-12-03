namespace Workshop.Painting;

/// <summary>The fixed product-shot template from prompts/workshop-image.md (first fenced block), with {GIFT} replaced.</summary>
public static class PromptTemplate
{
    public const string GenericGift = "a wrapped present with a red bow";
    private static readonly Lazy<string> Template = new(Load);

    public static string Build(string imagePrompt) => Template.Value.Replace("{GIFT}", imagePrompt.Trim().TrimEnd('.'), StringComparison.Ordinal);

    private static string Load()
    {
        using var s = typeof(PromptTemplate).Assembly.GetManifestResourceStream("workshop-image.md")!;
        using var r = new StreamReader(s);
        var md = r.ReadToEnd();
        var start = md.IndexOf("```", StringComparison.Ordinal);
        var end = md.IndexOf("```", start + 3, StringComparison.Ordinal);
        return md[(md.IndexOf('\n', start) + 1)..end].Trim().ReplaceLineEndings(" ");
    }
}
