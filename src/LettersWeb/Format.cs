using System.Globalization;
using Factory.Shared.Domain;
using Microsoft.AspNetCore.Html;

namespace LettersWeb;

/// <summary>Small presentation helpers shared by the pages. Times render as UTC on the server and are localised by js/time.js.</summary>
public static class Format
{
    private static readonly NumberFormatInfo Numbers = new() { NumberGroupSeparator = " ", NumberDecimalSeparator = "." };

    /// <summary>1284 → "1 284" (non-breaking space, as in the design).</summary>
    public static string Count(int n) => n.ToString("#,0", Numbers);

    public static string Percent(double ratio) => (ratio * 100).ToString(ratio >= 0.9995 ? "0" : "0.0", CultureInfo.InvariantCulture) + "%";

    public static string Country(string? code) => string.IsNullOrEmpty(code) ? "somewhere" : Regions.CountryName(code);

    public static string Name(string? childName) => string.IsNullOrWhiteSpace(childName) ? "someone" : childName;

    /// <summary>&lt;time&gt; element; js/time.js rewrites the text in the browser's time zone. fmt: hm | hms.</summary>
    public static IHtmlContent Time(DateTimeOffset? at, string fmt = "hm")
    {
        if (at is not { } t) return new HtmlString("—");
        var utc = t.ToUniversalTime();
        var text = utc.ToString(fmt == "hms" ? "HH:mm:ss" : "HH:mm", CultureInfo.InvariantCulture);
        var iso = utc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        return new HtmlString($"<time datetime=\"{iso}\" data-fmt=\"{fmt}\">{text}</time>");
    }

    /// <summary>40 s → "40 seconds", 130 s → "2 min 10 s", 3 700 s → "1 h 2 min".</summary>
    public static string Duration(TimeSpan d)
    {
        if (d < TimeSpan.Zero) d = TimeSpan.Zero;
        if (d.TotalSeconds < 60) return $"{(int)d.TotalSeconds} seconds";
        if (d.TotalMinutes < 60) return d.Seconds == 0 ? $"{(int)d.TotalMinutes} min" : $"{(int)d.TotalMinutes} min {d.Seconds:00} s";
        return $"{(int)d.TotalHours} h {d.Minutes} min";
    }

    public static string Seconds(double seconds) => Duration(TimeSpan.FromSeconds(seconds));

    /// <summary>Whole minutes from now until <paramref name="at"/>, never below 0.</summary>
    public static int MinutesUntil(DateTimeOffset at, DateTimeOffset now) => Math.Max(0, (int)Math.Ceiling((at - now).TotalMinutes));

    /// <summary>Render an <see cref="IHtmlContent"/> (e.g. <see cref="Time"/>) to a string for composing HTML snippets.</summary>
    public static string ToHtmlString(this IHtmlContent content)
    {
        using var w = new StringWriter();
        content.WriteTo(w, System.Text.Encodings.Web.HtmlEncoder.Default);
        return w.ToString();
    }
}
