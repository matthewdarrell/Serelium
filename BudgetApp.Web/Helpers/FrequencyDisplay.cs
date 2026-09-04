namespace BudgetApp.Web.Helpers;

/// <summary>
/// Formats a recurring item's Frequency + FrequencyInterval into a human-readable label,
/// e.g. ("Weekly", 3) => "Every 3 weeks", ("Monthly", null) => "Monthly", ("", *) => "One-time".
/// </summary>
public static class FrequencyDisplay
{
    /// <summary>Frequency units offered in the "Custom… every N" picker.</summary>
    public static readonly string[] CustomUnits = { "Daily", "Weekly", "Monthly", "Yearly" };

    public static bool IsCustomUnit(string? frequency) =>
        !string.IsNullOrWhiteSpace(frequency) &&
        CustomUnits.Contains(frequency, StringComparer.OrdinalIgnoreCase);

    public static string Describe(string? frequency, int? interval)
    {
        if (string.IsNullOrWhiteSpace(frequency))
            return "One-time";

        var n = interval is > 1 ? interval.Value : 1;
        if (n <= 1)
            return char.ToUpper(frequency[0]) + frequency.Substring(1).ToLower();

        var unit = frequency.Trim().ToLower() switch
        {
            "daily" => "day",
            "weekly" => "week",
            "monthly" => "month",
            "quarterly" => "quarter",
            "semiannually" => "half-year",
            "yearly" or "annually" => "year",
            _ => frequency.Trim().ToLower()
        };

        var plural = unit.EndsWith("s") ? unit : unit + "s";
        return $"Every {n} {plural}";
    }
}
