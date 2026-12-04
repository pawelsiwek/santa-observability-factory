namespace LettersWeb.Pages.Shared;

/// <summary>Model for _GiftPicture: a painted gift (1:1) or a pixel placeholder when there is no picture yet.</summary>
public sealed record GiftPicture(string? ImageUrl, string Title, bool Coal = false, int Size = 512, bool Lazy = true, string? Note = null);
