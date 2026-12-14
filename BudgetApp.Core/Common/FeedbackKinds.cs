namespace BudgetApp.Core.Common;

/// <summary>
/// String values stored on <c>FeedbackItem</c>. Matching is case-insensitive; the canonical
/// spelling is what gets saved and returned.
/// </summary>
public static class FeedbackKinds
{
    public const string FeatureRequest = "FeatureRequest";
    public const string Bug = "Bug";
    public const string Complaint = "Complaint";
    public const string Other = "Other";

    public const string Agent = "Agent";
    public const string User = "User";

    public const string Low = "Low";
    public const string Medium = "Medium";
    public const string High = "High";
    public const string Critical = "Critical";

    public const string New = "New";
    public const string Triaged = "Triaged";
    public const string Planned = "Planned";
    public const string Done = "Done";
    public const string WontFix = "WontFix";

    public static readonly string[] Types = [FeatureRequest, Bug, Complaint, Other];
    public static readonly string[] Sources = [Agent, User];
    public static readonly string[] Severities = [Low, Medium, High, Critical];
    public static readonly string[] Statuses = [New, Triaged, Planned, Done, WontFix];

    public static string? CanonicalType(string? value) => Canonical(value, Types);
    public static string? CanonicalSource(string? value) => Canonical(value, Sources);
    public static string? CanonicalSeverity(string? value) => Canonical(value, Severities);
    public static string? CanonicalStatus(string? value) => Canonical(value, Statuses);

    private static string? Canonical(string? value, string[] allowed)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var trimmed = value.Trim();
        foreach (var item in allowed)
        {
            if (item.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
                return item;
        }

        return null;
    }
}
