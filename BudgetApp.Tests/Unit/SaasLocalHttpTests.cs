using BudgetApp.Core.Configuration;
using BudgetApp.Web.Hosting;

namespace BudgetApp.Tests.Unit;

public class SaasLocalHttpTests
{
    [Theory]
    [InlineData("http://localhost")]
    [InlineData("http://localhost:8095")]
    [InlineData("http://127.0.0.1:8095")]
    [InlineData("http://[::1]:8095")]
    public void LoopbackHttp_AllowsTheLocalSwitches(string url)
    {
        var options = new SaasOptions
        {
            Enabled = true,
            PublicBaseUrl = url,
            AllowInsecureLocalhost = true,
            LocalSmoke = true
        };

        Assert.True(SaasLocalHttp.UseInsecureCookies(options));
    }

    [Theory]
    [InlineData("")]
    [InlineData("https://localhost:8095")]
    [InlineData("http://app.example.com")]
    [InlineData("http://localhost.example.com")]
    [InlineData("http://localhost.")]
    [InlineData("http://user@127.0.0.1")]
    [InlineData("http://127.0.0.2:8095")]
    public void OtherUrls_RefuseBothSwitches(string url)
    {
        var insecure = new SaasOptions { Enabled = true, PublicBaseUrl = url, AllowInsecureLocalhost = true };
        var smoke = new SaasOptions { Enabled = true, PublicBaseUrl = url, LocalSmoke = true };

        Assert.Throws<InvalidOperationException>(() => SaasLocalHttp.UseInsecureCookies(insecure));
        Assert.Throws<InvalidOperationException>(() => SaasLocalHttp.UseInsecureCookies(smoke));
    }

    [Fact]
    public void LocalSmoke_RequiresSaasEnabled()
    {
        var options = new SaasOptions
        {
            Enabled = false,
            PublicBaseUrl = "http://localhost:8095",
            LocalSmoke = true
        };

        var error = Assert.Throws<InvalidOperationException>(() => SaasLocalHttp.UseInsecureCookies(options));
        Assert.Contains("Saas:Enabled", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Defaults_LeaveSecureCookiesAlone()
    {
        Assert.False(SaasLocalHttp.UseInsecureCookies(new SaasOptions()));
    }

    [Fact]
    public void Production_AllowsTheSwitchesOnlyOnLoopbackHttp()
    {
        var hosted = new SaasOptions
        {
            Enabled = true,
            PublicBaseUrl = "https://app.example.com",
            AllowInsecureLocalhost = true,
            LocalSmoke = true
        };
        var refused = Assert.Throws<InvalidOperationException>(() => SaasLocalHttp.UseInsecureCookies(hosted, "Production"));
        Assert.Contains("Production", refused.Message, StringComparison.Ordinal);
        Assert.Contains("PublicBaseUrl", refused.Message, StringComparison.Ordinal);

        var local = new SaasOptions
        {
            Enabled = true,
            PublicBaseUrl = "http://127.0.0.1:8095",
            AllowInsecureLocalhost = true,
            LocalSmoke = true
        };
        Assert.True(SaasLocalHttp.UseInsecureCookies(local, "Production"));
    }
}
