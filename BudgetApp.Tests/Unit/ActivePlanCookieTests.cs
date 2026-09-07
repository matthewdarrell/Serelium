using BudgetApp.Web.Hosting;

namespace BudgetApp.Tests.Unit;

public class ActivePlanCookieTests
{
    [Fact]
    public void Format_ThenParse_RoundTrips()
    {
        var raw = ActivePlanCookie.Format(12, 34);
        Assert.True(ActivePlanCookie.TryParse(raw, out var workspaceId, out var planId));
        Assert.Equal(12, workspaceId);
        Assert.Equal(34, planId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("12")]
    [InlineData("12:")]
    [InlineData(":34")]
    [InlineData("0:34")]
    [InlineData("12:0")]
    [InlineData("12:-1")]
    [InlineData("abc:34")]
    [InlineData("12:abc")]
    public void TryParse_Invalid_ReturnsFalse(string? raw)
    {
        Assert.False(ActivePlanCookie.TryParse(raw, out var workspaceId, out var planId));
        Assert.Equal(0, workspaceId);
        Assert.Equal(0, planId);
    }
}
