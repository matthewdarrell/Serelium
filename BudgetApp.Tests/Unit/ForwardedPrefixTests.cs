using BudgetApp.Web.Hosting;
using Microsoft.AspNetCore.Http;

namespace BudgetApp.Tests.Unit;

public class ForwardedPrefixTests
{
    [Theory]
    [InlineData("/budget")]
    [InlineData("/budget/")]
    [InlineData(" /budget ")]
    public void TryParse_SingleSegment_Accepts(string raw)
    {
        Assert.True(ForwardedPrefix.TryParse(raw, out var pathBase));
        Assert.Equal("/budget", pathBase);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("budget")]
    [InlineData("/")]
    [InlineData("//budget")]
    [InlineData("/budget/extra")]
    [InlineData("/budget?x=1")]
    [InlineData("/budget#x")]
    [InlineData("/../budget")]
    [InlineData("/budget\\x")]
    [InlineData("https://evil.example")]
    public void TryParse_AnythingElse_Rejects(string? raw)
    {
        Assert.False(ForwardedPrefix.TryParse(raw, out var pathBase));
        Assert.Equal(PathString.Empty, pathBase);
    }
}
