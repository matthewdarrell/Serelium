using Microsoft.AspNetCore.Http;

namespace BudgetApp.Web.Hosting;

/// <summary>
/// Parses <c>X-Forwarded-Prefix</c> from Caddy. Only a single path segment is accepted
/// (e.g. <c>/budget</c>) so a spoofed header cannot rewrite PathBase to an arbitrary URL.
/// </summary>
internal static class ForwardedPrefix
{
    public static bool TryParse(string? raw, out PathString pathBase)
    {
        pathBase = PathString.Empty;
        if (string.IsNullOrEmpty(raw))
            return false;

        var trimmed = raw.Trim();
        if (trimmed.Length < 2 || trimmed[0] != '/')
            return false;
        if (trimmed.Contains('\\', StringComparison.Ordinal)
            || trimmed.Contains('?', StringComparison.Ordinal)
            || trimmed.Contains('#', StringComparison.Ordinal)
            || trimmed.Contains("..", StringComparison.Ordinal)
            || trimmed.Contains("//", StringComparison.Ordinal))
            return false;

        trimmed = trimmed.TrimEnd('/');
        if (trimmed.Length < 2)
            return false;
        if (trimmed.IndexOf('/', 1) >= 0)
            return false;

        pathBase = trimmed;
        return true;
    }
}
