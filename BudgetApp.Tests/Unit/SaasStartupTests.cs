using BudgetApp.Web.Hosting;

namespace BudgetApp.Tests.Unit;

public class SaasStartupTests
{
    [Theory]
    [InlineData(false, false, false, true)]
    [InlineData(false, true, false, true)]
    [InlineData(true, true, false, true)]
    [InlineData(true, false, false, false)]
    [InlineData(true, false, true, true)]
    [InlineData(false, false, true, true)]
    public void ShouldMigrate_MatchesThePersonalAndHostedRules(
        bool saasEnabled,
        bool migrateOnStartup,
        bool migrateOnly,
        bool expected)
    {
        Assert.Equal(expected, SaasStartup.ShouldMigrate(saasEnabled, migrateOnStartup, migrateOnly));
    }
}
