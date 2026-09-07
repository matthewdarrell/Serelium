namespace BudgetApp.Web.Hosting;

/// <summary>
/// Cookie that remembers the active what-if plan across Blazor circuit restarts (refresh).
/// Value is <c>workspaceId:planId</c> so a leftover cookie from another workspace is ignored.
/// </summary>
internal static class ActivePlanCookie
{
    public const string Name = "budget.plan";

    public static string Format(int workspaceId, int planId) => $"{workspaceId}:{planId}";

    public static bool TryParse(string? raw, out int workspaceId, out int planId)
    {
        workspaceId = 0;
        planId = 0;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var parts = raw.Split(':', 2);
        if (parts.Length != 2)
            return false;
        if (!int.TryParse(parts[0], out workspaceId) || workspaceId <= 0)
        {
            workspaceId = 0;
            return false;
        }
        if (!int.TryParse(parts[1], out planId) || planId <= 0)
        {
            workspaceId = 0;
            planId = 0;
            return false;
        }
        return true;
    }
}
