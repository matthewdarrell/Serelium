using System.Net;
using BudgetApp.Application.DTOs;
using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BudgetApp.Tests.Api;

public class SaasAccountFlowTests
{
    [Fact]
    public async Task SignupVerifyAndLogin_RoundTrip()
    {
        using var factory = new SaasAppFactory();
        using var client = factory.CreateBrowser();
        const string email = "Ada.Owner@example.com";

        var signup = await SaasForms.SignupAsync(client, email);
        var signupHtml = await signup.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, signup.StatusCode);
        Assert.Equal(SaasAccountCopy.CheckEmailToVerify, SaasForms.SuccessAlert(signupHtml));
        Assert.Contains("href=\"/terms\"", signupHtml, StringComparison.Ordinal);
        Assert.Contains("DRAFT Privacy Policy", signupHtml, StringComparison.Ordinal);
        Assert.Equal("", SaasForms.AuthCookie(signup));

        var duplicate = await SaasForms.SignupAsync(client, email, "OtherPass1");
        Assert.Equal(SaasAccountCopy.CheckEmailToVerify, SaasForms.SuccessAlert(await duplicate.Content.ReadAsStringAsync()));

        var blocked = await SaasForms.LoginAsync(client, email, SaasForms.Password);
        var blockedHtml = await blocked.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, blocked.StatusCode);
        Assert.Contains("Invalid username or password.", blockedHtml, StringComparison.Ordinal);
        Assert.Contains("Verify your email before signing in.", blockedHtml, StringComparison.Ordinal);

        var confirm = await client.GetAsync(SaasForms.LinkPath(factory.Email, email, "/verify-email"));
        Assert.Contains(SaasAccountCopy.EmailVerified, await confirm.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var again = await client.GetAsync(SaasForms.LinkPath(factory.Email, email, "/verify-email"));
        Assert.Contains(SaasAccountCopy.LinkInvalid, await again.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var garbage = await client.GetAsync("/verify-email?userId=missing&token=not-a-token");
        Assert.Contains(SaasAccountCopy.LinkInvalid, await garbage.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var signedIn = await SaasForms.LoginAsync(client, email, SaasForms.Password);
        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        var cookie = SaasForms.AuthCookie(signedIn);
        Assert.Contains("; secure", cookie, StringComparison.OrdinalIgnoreCase);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.Equal(1, await users.Users.CountAsync(user => user.NormalizedEmail == "ADA.OWNER@EXAMPLE.COM"));
        var user = (await users.FindByEmailAsync(email))!;
        Assert.True(user.EmailConfirmed);
        var workspace = await db.Workspaces.SingleAsync(item => item.Id == user.WorkspaceId);
        Assert.Equal(user.Id, workspace.OwnerUserId);
        Assert.Equal(SubscriptionStatuses.Trialing, workspace.SubscriptionStatus);
        Assert.Equal("Ada.Owner", workspace.Name);
        Assert.True(await db.DataProtectionKeys.AnyAsync());

        var audits = await db.AuditEvents.OrderBy(item => item.Id).ToListAsync();
        Assert.Contains(audits, item => item.EventType == AuditEventTypes.Signup && item.Summary == "Account created");
        Assert.Contains(audits, item => item.EventType == AuditEventTypes.EmailVerified);
        Assert.Contains(audits, item => item.EventType == AuditEventTypes.Login && item.Summary == "Login succeeded");
        Assert.Contains(audits, item => item.EventType == AuditEventTypes.LoginFailed);
        var blob = string.Join("\n", audits.Select(item => item.Summary + item.MetadataJson));
        Assert.DoesNotContain(SaasForms.Password, blob, StringComparison.Ordinal);
        Assert.DoesNotContain("OtherPass1", blob, StringComparison.Ordinal);
        foreach (var message in factory.Email.Messages)
        {
            var token = message.Body.Split("token=")[1].Split('\n')[0].Trim();
            Assert.DoesNotContain(token, blob, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ExpiredVerificationLink_DoesNotConfirm()
    {
        using var factory = new SaasAppFactory { TokenLifespan = TimeSpan.FromSeconds(-1) };
        using var client = factory.CreateBrowser();
        await SaasForms.SignupAsync(client, "ada@example.com");

        var confirm = await client.GetAsync(SaasForms.LinkPath(factory.Email, "ada@example.com", "/verify-email"));
        Assert.Contains(SaasAccountCopy.LinkInvalid, await confirm.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.False((await users.FindByEmailAsync("ada@example.com"))!.EmailConfirmed);
    }

    [Fact]
    public async Task ForgotAndReset_AreEnumerationSafe_AndRejectReusedOrWeakTokens()
    {
        using var factory = new SaasAppFactory();
        using var client = factory.CreateBrowser();
        const string email = "ada@example.com";
        await SaasForms.SignupAsync(client, email);
        await client.GetAsync(SaasForms.LinkPath(factory.Email, email, "/verify-email"));

        var unknown = await SaasForms.PostPageAsync(client, "/forgot-password", new Dictionary<string, string>
        {
            ["Email"] = "missing@example.com"
        });
        var known = await SaasForms.PostPageAsync(client, "/forgot-password", new Dictionary<string, string>
        {
            ["Email"] = email
        });
        var unknownText = SaasForms.SuccessAlert(await unknown.Content.ReadAsStringAsync());
        var knownText = SaasForms.SuccessAlert(await known.Content.ReadAsStringAsync());
        Assert.Equal(SaasAccountCopy.CheckEmailToReset, unknownText);
        Assert.Equal(unknownText, knownText);
        Assert.DoesNotContain("not found", unknownText + knownText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("already", unknownText + knownText, StringComparison.OrdinalIgnoreCase);

        var unknownResend = await SaasForms.PostPageAsync(client, "/verify-email", new Dictionary<string, string>
        {
            ["Email"] = "missing@example.com"
        });
        var before = factory.Email.Messages.Count;
        var knownResend = await SaasForms.PostPageAsync(client, "/verify-email", new Dictionary<string, string>
        {
            ["Email"] = email
        });
        Assert.Equal(
            SaasForms.SuccessAlert(await unknownResend.Content.ReadAsStringAsync()),
            SaasForms.SuccessAlert(await knownResend.Content.ReadAsStringAsync()));
        Assert.Equal(SaasAccountCopy.CheckEmailForVerification, SaasForms.SuccessAlert(await knownResend.Content.ReadAsStringAsync()));
        Assert.Equal(before, factory.Email.Messages.Count);

        var link = SaasForms.LinkPath(factory.Email, email, "/reset-password");
        var parsed = SaasForms.ParseLink(link);
        var page = await client.GetAsync(link);
        var pageHtml = await page.Content.ReadAsStringAsync();
        Assert.Contains("Choose a new password", pageHtml, StringComparison.Ordinal);

        var weak = await client.PostAsync("/reset-password", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = SaasForms.Token(pageHtml),
            ["UserId"] = parsed.UserId,
            ["Token"] = parsed.Token,
            ["Password"] = "short"
        }));
        Assert.Contains(SaasAccountCopy.PasswordRulesFailed, await weak.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var resetPage = await client.GetAsync(link);
        var resetHtml = await resetPage.Content.ReadAsStringAsync();
        var updated = await client.PostAsync("/reset-password", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = SaasForms.Token(resetHtml),
            ["UserId"] = parsed.UserId,
            ["Token"] = parsed.Token,
            ["Password"] = "NewPass2"
        }));
        Assert.Contains(SaasAccountCopy.PasswordUpdated, await updated.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var reusedPage = await client.GetAsync(link);
        var reused = await client.PostAsync("/reset-password", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = SaasForms.Token(await reusedPage.Content.ReadAsStringAsync()),
            ["UserId"] = parsed.UserId,
            ["Token"] = parsed.Token,
            ["Password"] = "NewerPass3"
        }));
        Assert.Contains(SaasAccountCopy.LinkInvalid, await reused.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.OK, (await SaasForms.LoginAsync(client, email, SaasForms.Password)).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await SaasForms.LoginAsync(client, email, "NewPass2")).StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
        var resets = await db.AuditEvents.Where(item =>
            item.EventType == AuditEventTypes.PasswordResetRequested
            || item.EventType == AuditEventTypes.PasswordResetCompleted).ToListAsync();
        Assert.Contains(resets, item => item.EventType == AuditEventTypes.PasswordResetRequested);
        Assert.Contains(resets, item => item.EventType == AuditEventTypes.PasswordResetCompleted && item.Summary == "Password reset completed");
        var blob = string.Join("\n", resets.Select(item => item.Summary + item.MetadataJson));
        Assert.DoesNotContain(parsed.Token, blob, StringComparison.Ordinal);
        Assert.DoesNotContain("NewPass2", blob, StringComparison.Ordinal);
        Assert.DoesNotContain(SaasForms.Password, blob, StringComparison.Ordinal);
        Assert.Equal(1, await db.AuditEvents.CountAsync(item => item.EventType == AuditEventTypes.PasswordResetRequested));
    }

    [Fact]
    public async Task ExistingUsers_CanSignInByUsername_IncludingOneWithNoEmail()
    {
        using var factory = new SaasAppFactory();
        using var client = factory.CreateBrowser();
        await SeedLegacyAsync(factory, "legacy-user", "legacy@example.com", confirmed: true);
        await SeedLegacyAsync(factory, "TheMallard", null, confirmed: false);

        var byName = await SaasForms.LoginAsync(client, "legacy-user", SaasForms.Password);
        var byEmail = await SaasForms.LoginAsync(client, "legacy@example.com", SaasForms.Password);
        var admin = await SaasForms.LoginAsync(client, "TheMallard", SaasForms.Password);
        var wrong = await SaasForms.LoginAsync(client, "TheMallard", "WrongPass1");
        var wrongHtml = await wrong.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Redirect, byName.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, byEmail.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, admin.StatusCode);
        Assert.Contains("Invalid username or password.", wrongHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("Verify your email before signing in.", wrongHtml, StringComparison.Ordinal);

        var loginPage = await client.GetAsync("/login");
        Assert.Contains("Email or username", await loginPage.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SecurityHeaders_SecureCookies_AndHealthz()
    {
        using var factory = new SaasAppFactory();
        using var https = factory.CreateBrowser();
        using var http = factory.CreatePlainHttp();

        var login = await https.GetAsync("/login");
        Assert.Equal("nosniff", login.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("strict-origin-when-cross-origin", login.Headers.GetValues("Referrer-Policy").Single());
        Assert.Equal("DENY", login.Headers.GetValues("X-Frame-Options").Single());
        Assert.Contains("camera=()", login.Headers.GetValues("Permissions-Policy").Single(), StringComparison.Ordinal);
        Assert.Contains("default-src 'self'", login.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", login.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.DoesNotContain("jsdelivr", login.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("no-store", login.Headers.GetValues("Cache-Control").Single(), StringComparison.OrdinalIgnoreCase);
        Assert.True(login.Headers.Contains("Strict-Transport-Security"));

        var health = await https.GetAsync("/healthz");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.False(health.Headers.Contains("Strict-Transport-Security"));
        Assert.Contains("\"status\":\"ok\"", (await health.Content.ReadAsStringAsync()).Replace(" ", ""), StringComparison.Ordinal);

        var redirected = await http.GetAsync("/login");
        Assert.Equal(HttpStatusCode.RedirectKeepVerb, redirected.StatusCode);
        Assert.StartsWith("https://", redirected.Headers.Location?.ToString(), StringComparison.OrdinalIgnoreCase);

        var probe = await http.GetAsync("/healthz");
        Assert.Equal(HttpStatusCode.OK, probe.StatusCode);
        Assert.Null(probe.Headers.Location);

        var terms = await https.GetAsync("/terms");
        var privacy = await https.GetAsync("/privacy");
        Assert.Contains("DRAFT.", await terms.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.DoesNotContain("Matthew", await terms.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Contains("not legal advice", await privacy.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task KeyCreateAndRevoke_WriteAuditWithoutTheSecret()
    {
        using var factory = new SaasAppFactory();
        using var client = factory.CreateBrowser();
        await SaasForms.SignupAsync(client, "ada@example.com");
        await client.GetAsync(SaasForms.LinkPath(factory.Email, "ada@example.com", "/verify-email"));

        CreatedApiKeyDto created;
        int keyId;
        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByEmailAsync("ada@example.com"))!;
            created = await scope.ServiceProvider.GetRequiredService<IApiKeyService>()
                .CreateAsync(user.Id, user.WorkspaceId, "agent");
            keyId = created.Id;
        }

        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByEmailAsync("ada@example.com"))!;
            var keys = scope.ServiceProvider.GetRequiredService<IApiKeyService>();
            Assert.True(await keys.RevokeAsync(keyId, user.Id));
            Assert.True(await keys.RevokeAsync(keyId, user.Id));
        }

        using var read = factory.Services.CreateScope();
        var db = read.ServiceProvider.GetRequiredService<BudgetDbContext>();
        var events = await db.AuditEvents.Where(item =>
            item.EventType == AuditEventTypes.ApiKeyCreated
            || item.EventType == AuditEventTypes.ApiKeyRevoked).ToListAsync();
        Assert.Single(events, item => item.EventType == AuditEventTypes.ApiKeyCreated && item.Summary == "API key created");
        Assert.Single(events, item => item.EventType == AuditEventTypes.ApiKeyRevoked && item.Summary == "API key revoked");
        var blob = string.Join("\n", events.Select(item => item.Summary + item.MetadataJson));
        Assert.DoesNotContain(created.PlaintextKey, blob, StringComparison.Ordinal);
        Assert.DoesNotContain("bgt_", blob, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PublicBaseUrl_IsUsedInTheVerificationLink()
    {
        using var factory = new SaasAppFactory { PublicBaseUrl = "https://app.example.com" };
        using var client = factory.CreateBrowser();
        await SaasForms.SignupAsync(client, "ada@example.com");
        Assert.Contains(
            "https://app.example.com/verify-email?userId=",
            factory.Email.Messages.Single().Body,
            StringComparison.Ordinal);
    }

    private static async Task SeedLegacyAsync(SaasAppFactory factory, string userName, string? email, bool confirmed)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var workspace = new Workspace
        {
            Name = userName + " budget",
            CreatedDate = DateTime.UtcNow,
            SubscriptionStatus = SubscriptionStatuses.None,
            PlanCode = SubscriptionStatuses.HouseholdPlan
        };
        db.Workspaces.Add(workspace);
        await db.SaveChangesAsync();
        var user = new ApplicationUser
        {
            UserName = userName,
            Email = email,
            EmailConfirmed = confirmed,
            WorkspaceId = workspace.Id
        };
        var result = await users.CreateAsync(user, SaasForms.Password);
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(error => error.Description)));
        workspace.OwnerUserId = user.Id;
        await db.SaveChangesAsync();
    }
}
