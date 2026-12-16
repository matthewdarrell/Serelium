namespace BudgetApp.Web.Hosting;

public static class SaasStartup
{
    /// <summary>
    /// Personal mode always migrates on startup. SaaS mode migrates on startup only
    /// when asked, and a one-off migrate process always migrates.
    /// </summary>
    public static bool ShouldMigrate(bool saasEnabled, bool migrateOnStartup, bool migrateOnly)
    {
        if (migrateOnly)
            return true;
        if (!saasEnabled)
            return true;
        return migrateOnStartup;
    }
}
