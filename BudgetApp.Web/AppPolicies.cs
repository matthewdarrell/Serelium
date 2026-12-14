namespace BudgetApp.Web;

public static class AppPolicies
{
    /// <summary>
    /// Cookie session whose user has the system-admin claim.
    /// An API key never receives that claim, so it cannot satisfy this policy.
    /// </summary>
    public const string SystemAdmin = "SystemAdmin";
}
