using System.Net;
using System.Net.Http.Json;
using BudgetApp.Core.Entities;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BudgetApp.Tests.Api;

public class SaasDisabledTests
{
    [Fact]
    public async Task SaasPages_AreNotReachable_AndLoginStaysUsernameOnly()
    {
        using var factory = new BudgetApiFactory();
        using var client = ApiTestUsers.Client(factory, null);

        foreach (var path in new[] { "/signup", "/verify-email", "/forgot-password", "/reset-password", "/terms", "/privacy", "/billing", "/admin/tenants", "/api/stripe/webhook", "/api/local-smoke/api-key" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(path, new FormUrlEncodedContent(new Dictionary<string, string>()))).StatusCode);
        }

        var login = await client.GetAsync("/login");
        var html = await login.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Contains(">Username<", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Email or username", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Forgot password", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Login_KeepsTodaysErrors_AndWritesNoAudit()
    {
        using var factory = new BudgetApiFactory();
        using var client = ApiTestUsers.Client(factory, null);
        var user = await ApiTestUsers.SeedAsync(factory, "personal-user");

        var missing = await SaasForms.LoginAsync(client, "", "");
        Assert.Contains("Username and password are required.", await missing.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var wrong = await SaasForms.LoginAsync(client, user.UserName, "WrongPass1");
        var wrongHtml = await wrong.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, wrong.StatusCode);
        Assert.Contains("Invalid username or password.", wrongHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("Verify your email", wrongHtml, StringComparison.Ordinal);

        var ok = await SaasForms.LoginAsync(client, user.UserName, "Test-pass-1");
        Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);
        var cookie = SaasForms.AuthCookie(ok);
        Assert.Contains("budget.auth", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("; secure", cookie, StringComparison.OrdinalIgnoreCase);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
        Assert.Equal(0, await db.AuditEvents.CountAsync());
        Assert.Equal(0, await db.DataProtectionKeys.CountAsync());
    }

    [Fact]
    public async Task HealthAndHeaders_DoNotChangePersonalBehaviour()
    {
        using var factory = new BudgetApiFactory();
        using var client = ApiTestUsers.Client(factory, null);
        await ApiTestUsers.SeedAsync(factory, "health-secret-name");

        var health = await client.GetAsync("/healthz");
        var body = await health.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Contains("\"status\":\"ok\"", body.Replace(" ", ""), StringComparison.Ordinal);
        Assert.DoesNotContain("health-secret-name", body, StringComparison.Ordinal);
        SaasForms.AssertHeaderAbsent(health, "Strict-Transport-Security");
        Assert.Equal("DENY", health.Headers.GetValues("X-Frame-Options").Single());

        var login = await client.GetAsync("/login");
        Assert.Equal("DENY", login.Headers.GetValues("X-Frame-Options").Single());
        SaasForms.AssertHeaderAbsent(login, "Strict-Transport-Security");
        Assert.Contains("default-src 'self'", login.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.Equal("strict-origin-when-cross-origin", login.Headers.GetValues("Referrer-Policy").Single());
        Assert.Contains("camera=()", login.Headers.GetValues("Permissions-Policy").Single(), StringComparison.Ordinal);
        Assert.Contains("no-store", login.Headers.GetValues("Cache-Control").Single(), StringComparison.OrdinalIgnoreCase);
        var loginHtml = await login.Content.ReadAsStringAsync();
        Assert.DoesNotContain("cdn.jsdelivr.net", loginHtml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("fonts.googleapis.com", loginHtml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("bootstrap-icons", loginHtml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("lib/inter/inter.css", loginHtml, StringComparison.OrdinalIgnoreCase);

        HttpResponseMessage? last = null;
        for (var i = 0; i < 12; i++)
            last = await client.GetAsync("/login");
        Assert.Equal(HttpStatusCode.TooManyRequests, last!.StatusCode);
    }

    [Fact]
    public async Task DuplicateEmails_AreStillAllowed()
    {
        using var factory = new BudgetApiFactory();
        var seeded = await ApiTestUsers.SeedAsync(factory, "email-owner");
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var first = await users.CreateAsync(new ApplicationUser
        {
            UserName = "same-a",
            Email = "same@example.com",
            WorkspaceId = seeded.WorkspaceId
        }, "Test-pass-1");
        var second = await users.CreateAsync(new ApplicationUser
        {
            UserName = "same-b",
            Email = "same@example.com",
            WorkspaceId = seeded.WorkspaceId
        }, "Test-pass-1");

        Assert.True(first.Succeeded, string.Join("; ", first.Errors.Select(error => error.Description)));
        Assert.True(second.Succeeded, string.Join("; ", second.Errors.Select(error => error.Description)));
    }

    [Fact]
    public async Task Billing_IsInert_WhenSaasIsOff()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "personal-billing");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var me = await client.GetStringAsync("/api/v1/me");
        Assert.DoesNotContain("subscriptionStatus", me, StringComparison.Ordinal);
        Assert.DoesNotContain("writesAllowed", me, StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/billing")).StatusCode);

        var gated = await client.PostAsJsonAsync("/api/v1/expenses", new { });
        Assert.NotEqual(HttpStatusCode.PaymentRequired, gated.StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/stripe/webhook", new StringContent("{}"))).StatusCode);
    }
}
