using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BudgetApp.Web.Api.V1;

namespace BudgetApp.Tests.Api;

public class SaasLocalSmokeTests
{
    [Fact]
    public async Task LocalHttp_KeepsTheSession_AndTheSmokeKeyIsCookieOnly()
    {
        using var factory = new SaasAppFactory
        {
            PublicBaseUrl = "http://localhost:8095",
            AllowInsecureLocalhost = true,
            LocalSmoke = true
        };
        using var client = factory.CreatePlainHttp();

        var loginPage = await client.GetAsync("/login");
        Assert.Equal(HttpStatusCode.OK, loginPage.StatusCode);
        Assert.False(loginPage.Headers.Contains("Strict-Transport-Security"));

        const string email = "smoke-owner@example.com";
        Assert.Equal(HttpStatusCode.OK, (await SaasForms.SignupAsync(client, email)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(SaasForms.LinkPath(factory.Email, email, "/verify-email"))).StatusCode);

        var signedIn = await SaasForms.LoginAsync(client, email, SaasForms.Password);
        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        var cookie = SaasForms.AuthCookie(signedIn);
        Assert.StartsWith("budget.auth=", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secure", cookie, StringComparison.OrdinalIgnoreCase);

        var created = await client.PostAsJsonAsync("/api/local-smoke/api-key", new { name = "smoke" });
        var createdText = await created.Content.ReadAsStringAsync();
        Assert.True(created.StatusCode == HttpStatusCode.OK, ((int)created.StatusCode).ToString());
        var key = JsonSerializer.Deserialize<SmokeKey>(createdText, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(key);
        Assert.True(key!.WorkspaceId > 0);
        Assert.StartsWith("bgt_", key.ApiKey, StringComparison.Ordinal);

        using var withKey = factory.CreateApi(key.ApiKey);
        var me = await withKey.GetFromJsonAsync<SaasMeResponse>("/api/v1/me");
        Assert.NotNull(me);
        Assert.Equal(key.WorkspaceId, me!.WorkspaceId);
        Assert.Equal("trialing", me.SubscriptionStatus);

        var rejected = await withKey.PostAsJsonAsync("/api/local-smoke/api-key", new { name = "again" });
        Assert.Equal(HttpStatusCode.Forbidden, rejected.StatusCode);

        using var anonymous = factory.CreateApi(null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync("/api/local-smoke/api-key", JsonContent.Create(new { name = "nope" }))).StatusCode);
    }

    [Fact]
    public async Task SmokeRoute_Is404_WhenTheFlagIsOff()
    {
        using var factory = new SaasAppFactory();
        using var client = factory.CreateApi(null);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/local-smoke/api-key", JsonContent.Create(new { name = "nope" }))).StatusCode);
    }

    [Fact]
    public void Host_RefusesProductionSwitchesUnlessThePublicUrlIsLoopback()
    {
        using var refused = new SaasAppFactory
        {
            EnvironmentName = "Production",
            AllowInsecureLocalhost = true,
            LocalSmoke = true,
            PublicBaseUrl = "https://app.example.com"
        };
        var error = Assert.ThrowsAny<Exception>(() => refused.CreateClient());
        Assert.Contains("Production", Flatten(error), StringComparison.Ordinal);
        Assert.Contains("PublicBaseUrl", Flatten(error), StringComparison.Ordinal);
    }

    [Fact]
    public void Host_RefusesTheSwitchesOutsideLoopbackHttp()
    {
        using var factory = new SaasAppFactory
        {
            AllowInsecureLocalhost = true,
            PublicBaseUrl = "https://app.example.com"
        };

        var error = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        Assert.Contains("AllowInsecureLocalhost", Flatten(error), StringComparison.Ordinal);
    }

    private static string Flatten(Exception error)
    {
        var text = error.ToString();
        return text;
    }

    private sealed class SmokeKey
    {
        public string ApiKey { get; set; } = "";
        public int WorkspaceId { get; set; }
    }
}
