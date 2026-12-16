using System.Net;
using System.Net.Http.Json;

namespace BudgetApp.Tests.Api;

public class SaasRateLimitTests
{
    [Fact]
    public async Task AuthIpLimit_Returns429()
    {
        using var factory = new SaasAppFactory { AuthPermitLimit = 2, AuthEmailPermitLimit = 100 };
        using var client = factory.CreateBrowser();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/login")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/login")).StatusCode);
        var blocked = await client.GetAsync("/login");
        var text = await blocked.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.Contains("Too many requests", text, StringComparison.Ordinal);
        Assert.True(blocked.Headers.Contains("Retry-After"));
    }

    [Fact]
    public async Task AuthEmailLimit_Returns429_OnTheThirdSignupPost()
    {
        using var factory = new SaasAppFactory { AuthPermitLimit = 50, AuthEmailPermitLimit = 2 };
        using var client = factory.CreateBrowser();

        var first = await SaasForms.SignupAsync(client, "ada@example.com", "short");
        var second = await SaasForms.SignupAsync(client, "ada@example.com", "short");
        var third = await SaasForms.PostPageAsync(client, "/signup", new Dictionary<string, string>
        {
            ["Email"] = "ada@example.com",
            ["Password"] = "short"
        });

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.Contains("Too many requests", await third.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApiLimit_Returns429_AndOnboardingStaysOpen()
    {
        using var factory = new SaasAppFactory { ApiPermitLimit = 2 };
        var user = await ApiTestUsers.SeedAsync(factory, "rate-agent");
        using var client = factory.CreateApi(user.ApiKey);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/me")).StatusCode);
        var blocked = await client.GetAsync("/api/v1/me");
        var text = await blocked.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.Contains("application/problem+json", blocked.Content.Headers.ContentType?.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Rate limit exceeded", text, StringComparison.Ordinal);
        Assert.True(blocked.Headers.Contains("Retry-After"));
        Assert.DoesNotContain(user.ApiKey, text, StringComparison.Ordinal);

        var onboarding = await client.GetAsync("/api/v1/onboarding");
        Assert.Equal(HttpStatusCode.OK, onboarding.StatusCode);
    }
}
