namespace LettersApi.Services;

public static class ClientIp
{
    /// <summary>First hop of X-Forwarded-For (letters-web and the Container Apps ingress both set it), else the socket address.</summary>
    public static string Of(HttpContext ctx)
    {
        var xff = ctx.Request.Headers["X-Forwarded-For"].ToString();
        if (!string.IsNullOrWhiteSpace(xff)) return xff.Split(',')[0].Trim();
        return ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }

    public static bool IsElfWriter(HttpContext ctx, ApiOptions options) =>
        !string.IsNullOrEmpty(options.ElfWriterKey)
        && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(ctx.Request.Headers["X-Elf-Writer-Key"].ToString()),
            System.Text.Encoding.UTF8.GetBytes(options.ElfWriterKey));
}
