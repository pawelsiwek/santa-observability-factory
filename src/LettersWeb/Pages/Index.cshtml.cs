using Factory.Shared.Api;
using Factory.Shared.Domain;
using LettersWeb.Api;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LettersWeb.Pages;

public sealed class IndexModel(LettersApiClient api, LettersWebOptions options, ILogger<IndexModel> logger) : PageModel
{
    public sealed class LetterInput
    {
        public string? LetterText { get; set; }
        public string? ChildName { get; set; }
        public string? Country { get; set; }
        public bool Nice { get; set; } = true;
    }

    [BindProperty]
    public LetterInput Input { get; set; } = new();

    public StatsDto? Stats { get; private set; }
    public IReadOnlyList<(GiftDto Gift, string SleighRunId)> Fresh { get; private set; } = [];
    public bool ApiDown { get; private set; }
    public string? FormError { get; private set; }
    public string? TurnstileSiteKey => options.TurnstileSiteKey;

    public async Task OnGetAsync(CancellationToken ct)
    {
        Input.Country = "PL";
        await LoadAsync(ct);
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        var request = new CreateLetterRequest(
            Input.LetterText,
            Input.ChildName,
            Input.Country,
            Input.Nice,
            options.TurnstileSiteKey is null ? null : Request.Form["cf-turnstile-response"].ToString());

        // Same rules as letters-api: catch the obvious mistakes without a round trip.
        var local = LetterValidation.Validate(request);
        if (!local.Ok)
        {
            foreach (var (field, message) in local.Errors) AddError(field, message);
            await LoadAsync(ct);
            return Page();
        }

        try
        {
            var result = await api.CreateLetterAsync(request, ClientIp(), ct);
            switch (result)
            {
                case CreateLetterResult.Accepted ok:
                    return Redirect($"/track/{Uri.EscapeDataString(ok.Response.Id)}?sent=1");
                case CreateLetterResult.Invalid invalid:
                    foreach (var (field, messages) in invalid.Errors)
                        foreach (var m in messages) AddError(field, m);
                    break;
                case CreateLetterResult.Rejected rejected:
                    FormError = rejected.Message;
                    break;
            }
        }
        catch (LettersApiUnavailableException)
        {
            FormError = "The North Pole mailroom is not answering right now. Your letter is still here — please try again in a minute.";
        }

        await LoadAsync(ct);
        return Page();
    }

    private void AddError(string field, string message)
    {
        var key = field.ToLowerInvariant() switch
        {
            "lettertext" => "Input.LetterText",
            "childname" => "Input.ChildName",
            "country" => "Input.Country",
            _ => "",
        };
        if (key.Length == 0) FormError = message;
        else ModelState.AddModelError(key, message);
    }

    /// <summary>Browser IP for letters-api's per-IP rate limit: the incoming X-Forwarded-For (Container Apps ingress) or the socket address.</summary>
    private string? ClientIp()
    {
        var xff = Request.Headers["X-Forwarded-For"].ToString();
        if (!string.IsNullOrWhiteSpace(xff)) return xff;
        return HttpContext.Connection.RemoteIpAddress?.ToString();
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        try
        {
            var statsTask = api.GetStatsAsync(ct);
            var giftsTask = api.GetGiftsAsync(region: null, day: "all", q: null, who: null, page: 1, ct);
            await Task.WhenAll(statsTask, giftsTask);
            Stats = statsTask.Result;
            Fresh = giftsTask.Result.Groups
                .SelectMany(g => g.Items.Select(i => (i, g.SleighRunId)))
                .Take(4)
                .ToList();
        }
        catch (LettersApiUnavailableException)
        {
            ApiDown = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Home page data failed: {Error}", ex.GetType().Name);
            ApiDown = true;
        }
    }
}
