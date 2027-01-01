using System.Text.RegularExpressions;

namespace BudgetApp.Core.Common;

public static partial class CategoryColor
{
    public static bool IsAllowed(string? color)
    {
        if (string.IsNullOrWhiteSpace(color))
            return true;
        return HexPattern().IsMatch(color.Trim());
    }

    public static string Normalize(string? color)
    {
        if (string.IsNullOrWhiteSpace(color))
            return string.Empty;
        var trimmed = color.Trim();
        if (!IsAllowed(trimmed))
            throw new InvalidOperationException("Category color must be a hex value such as #RGB or #RRGGBB.");
        return trimmed;
    }

    [GeneratedRegex("^#(?:[0-9A-Fa-f]{3}|[0-9A-Fa-f]{6})$", RegexOptions.CultureInvariant)]
    private static partial Regex HexPattern();
}
