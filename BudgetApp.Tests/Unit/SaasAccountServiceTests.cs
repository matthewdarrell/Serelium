using BudgetApp.Core.Common;
using BudgetApp.Core.Configuration;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Identity;
using BudgetApp.Tests.Api;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BudgetApp.Tests.Unit;

public class SaasAccountServiceTests
{
    private const string Password = "GoodPass1";
    private const string BaseUrl = "https://localhost";

    [Fact]
    public async Task Signup_CreatesAnUnconfirmedOwner_AndKeepsThePasswordOutOfTheAudit()
    {
        var email = new CapturingEmail();
        await using var provider = Host(email);
        using var scope = provider.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<ISaasAccountService>();

        var result = await accounts.SignupAsync("Ada.Owner@example.com", Password, BaseUrl, "203.0.113.8");

        Assert.True(result.Accepted);
        Assert.Null(result.ValidationError);

        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await users.FindByEmailAsync("ada.owner@example.com");
        Assert.NotNull(user);
        Assert.Equal("Ada.Owner@example.com", user!.UserName);
        Assert.False(user.EmailConfirmed);
        Assert.False(user.IsSystemAdmin);

        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
        var workspace = await db.Workspaces.SingleAsync(item => item.Id == user.WorkspaceId);
        Assert.Equal(user.Id, workspace.OwnerUserId);
        Assert.Equal("Ada.Owner", workspace.Name);
        Assert.Equal(SubscriptionStatuses.Trialing, workspace.SubscriptionStatus);
        Assert.Equal(SubscriptionStatuses.HouseholdPlan, workspace.PlanCode);
        Assert.InRange(
            workspace.TrialEndsAt!.Value,
            DateTime.UtcNow.AddDays(14).AddMinutes(-2),
            DateTime.UtcNow.AddDays(14).AddMinutes(2));

        var audit = await db.AuditEvents.SingleAsync();
        Assert.Equal(AuditEventTypes.Signup, audit.EventType);
        Assert.Equal(workspace.Id, audit.WorkspaceId);
        Assert.Equal(user.Id, audit.ActorUserId);
        Assert.Equal("Account created", audit.Summary);
        Assert.Equal("203.0.113.8", audit.IpAddress);
        Assert.Null(audit.MetadataJson);
        Assert.DoesNotContain(Password, audit.Summary, StringComparison.Ordinal);

        var sent = Assert.Single(email.Messages);
        Assert.Equal("Ada.Owner@example.com", sent.To);
        Assert.Contains("/verify-email?userId=", sent.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, sent.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(sent.Body.Split("token=")[1].Split('\n')[0], audit.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Signup_DuplicateEmail_IsAccepted_AndDoesNotCreateASecondUser()
    {
        var emailBox = new CapturingEmail();
        await using var provider = Host(emailBox);
        using var scope = provider.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<ISaasAccountService>();

        var first = await accounts.SignupAsync("ada@example.com", Password, BaseUrl, null);
        var second = await accounts.SignupAsync("ada@example.com", "OtherPass1", BaseUrl, null);

        Assert.True(first.Accepted);
        Assert.True(second.Accepted);
        Assert.Null(first.ValidationError);
        Assert.Null(second.ValidationError);

        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.Equal(1, await users.Users.CountAsync(user => user.Email == "ada@example.com"));
        Assert.Equal(2, emailBox.Messages.Count);
        Assert.True(await users.CheckPasswordAsync((await users.FindByEmailAsync("ada@example.com"))!, Password));
    }

    [Fact]
    public async Task Signup_RejectsABadEmailOrPassword_BeforeLookingUpTheAccount()
    {
        var emailBox = new CapturingEmail();
        await using var provider = Host(emailBox);
        using var scope = provider.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<ISaasAccountService>();

        var email = await accounts.SignupAsync("not an email", Password, BaseUrl, null);
        var weak = await accounts.SignupAsync("ada@example.com", "short", BaseUrl, null);

        Assert.Equal(SaasAccountCopy.InvalidEmail, email.ValidationError);
        Assert.False(string.IsNullOrEmpty(weak.ValidationError));
        Assert.DoesNotContain("already", weak.ValidationError, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("taken", weak.ValidationError, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(emailBox.Messages);

        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.Equal(0, await users.Users.CountAsync());
    }

    [Fact]
    public async Task Confirm_SucceedsOnce_AndRejectsReuseAndGarbage()
    {
        var (provider, accounts, user, token) = await ConfirmedSetup(confirm: false);
        await using var _ = provider;

        var ok = await accounts.ConfirmEmailAsync(user.Id, token, "203.0.113.9");
        var again = await accounts.ConfirmEmailAsync(user.Id, token, null);
        var garbage = await accounts.ConfirmEmailAsync(user.Id, "not-a-token", null);

        Assert.Equal(SaasTokenResult.Success, ok);
        Assert.Equal(SaasTokenResult.InvalidOrExpired, again);
        Assert.Equal(SaasTokenResult.InvalidOrExpired, garbage);

        using var scope = provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var reloaded = await users.FindByIdAsync(user.Id);
        Assert.True(reloaded!.EmailConfirmed);
        var audit = await scope.ServiceProvider.GetRequiredService<BudgetDbContext>().AuditEvents
            .SingleAsync(item => item.EventType == AuditEventTypes.EmailVerified);
        Assert.Equal("Email verified", audit.Summary);
        Assert.DoesNotContain(token, audit.Summary, StringComparison.Ordinal);
        Assert.DoesNotContain(token, audit.MetadataJson ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task Confirm_ExpiredToken_Fails()
    {
        var email = new CapturingEmail();
        await using var provider = Host(email, services =>
            services.Configure<DataProtectionTokenProviderOptions>(options =>
                options.TokenLifespan = TimeSpan.FromSeconds(-1)));
        using var scope = provider.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<ISaasAccountService>();
        await accounts.SignupAsync("ada@example.com", Password, BaseUrl, null);
        var (userId, token) = SaasForms.ParseLink(SaasForms.LinkPath(email, "ada@example.com", "/verify-email"));

        var result = await accounts.ConfirmEmailAsync(userId, token, null);

        Assert.Equal(SaasTokenResult.InvalidOrExpired, result);
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.False((await users.FindByIdAsync(userId))!.EmailConfirmed);
    }

    [Fact]
    public async Task Reset_ChangesThePassword_AndHidesTheToken()
    {
        var (provider, accounts, user, _) = await ConfirmedSetup(confirm: true);
        await using var _ = provider;
        var email = provider.GetRequiredService<CapturingEmail>();
        email.Messages.Clear();

        await accounts.RequestPasswordResetAsync(user.Email!, BaseUrl, "203.0.113.10");
        var (userId, token) = SaasForms.ParseLink(SaasForms.LinkPath(email, user.Email!, "/reset-password"));
        var reset = await accounts.ResetPasswordAsync(userId, token, "NewPass2", "203.0.113.10");
        var reused = await accounts.ResetPasswordAsync(userId, token, "NewerPass3", null);

        Assert.Equal(SaasTokenResult.Success, reset);
        Assert.Equal(SaasTokenResult.InvalidOrExpired, reused);

        using var scope = provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var reloaded = (await users.FindByIdAsync(user.Id))!;
        Assert.False(await users.CheckPasswordAsync(reloaded, Password));
        Assert.True(await users.CheckPasswordAsync(reloaded, "NewPass2"));

        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
        var rows = await db.AuditEvents.Where(item =>
            item.EventType == AuditEventTypes.PasswordResetRequested
            || item.EventType == AuditEventTypes.PasswordResetCompleted).ToListAsync();
        Assert.Equal(2, rows.Count);
        var combined = string.Join("\n", rows.Select(row => row.Summary + row.MetadataJson));
        Assert.DoesNotContain(token, combined, StringComparison.Ordinal);
        Assert.DoesNotContain(Uri.EscapeDataString(token), combined, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, combined, StringComparison.Ordinal);
        Assert.DoesNotContain("NewPass2", combined, StringComparison.Ordinal);
        Assert.Contains("token=", email.Messages.Single().Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reset_WeakPassword_DoesNotConsumeTheToken()
    {
        var (provider, accounts, user, _) = await ConfirmedSetup(confirm: true);
        await using var _ = provider;
        var email = provider.GetRequiredService<CapturingEmail>();
        await accounts.RequestPasswordResetAsync(user.Email!, BaseUrl, null);
        var (userId, token) = SaasForms.ParseLink(SaasForms.LinkPath(email, user.Email!, "/reset-password"));

        var weak = await accounts.ResetPasswordAsync(userId, token, "short", null);
        var empty = await accounts.ResetPasswordAsync(userId, token, "", null);
        var ok = await accounts.ResetPasswordAsync(userId, token, "NewPass2", null);

        Assert.Equal(SaasTokenResult.PasswordRejected, weak);
        Assert.Equal(SaasTokenResult.PasswordRejected, empty);
        Assert.Equal(SaasTokenResult.Success, ok);
    }

    [Fact]
    public async Task ForgotAndResend_AreEnumerationSafe()
    {
        var (provider, accounts, user, _) = await ConfirmedSetup(confirm: false);
        await using var _ = provider;
        var email = provider.GetRequiredService<CapturingEmail>();
        var before = email.Messages.Count;

        await accounts.RequestPasswordResetAsync("missing@example.com", BaseUrl, null);
        await accounts.ResendVerificationAsync("missing@example.com", BaseUrl, null);
        Assert.Equal(before, email.Messages.Count);

        await accounts.ResendVerificationAsync(user.Email!, BaseUrl, null);
        Assert.Equal(before + 1, email.Messages.Count);

        await accounts.ConfirmEmailAsync(
            user.Id,
            SaasForms.ParseLink(SaasForms.LinkPath(email, user.Email!, "/verify-email")).Token,
            null);
        var afterConfirm = email.Messages.Count;
        await accounts.ResendVerificationAsync(user.Email!, BaseUrl, null);
        Assert.Equal(afterConfirm, email.Messages.Count);

        await accounts.RequestPasswordResetAsync(user.Email!, BaseUrl, null);
        Assert.Equal(afterConfirm + 1, email.Messages.Count);

        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
        var resets = await db.AuditEvents.Where(item => item.EventType == AuditEventTypes.PasswordResetRequested).ToListAsync();
        Assert.Single(resets);
        Assert.DoesNotContain("missing@example.com", resets[0].Summary, StringComparison.Ordinal);
        Assert.Equal(0, await db.AuditEvents.CountAsync(item => item.Summary.Contains("resend", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task AuditLog_WritesNothingWhenSaasIsOff()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInfrastructureInMemory("SaasAuditOff_" + Guid.NewGuid().ToString("N"));
        services.Configure<SaasOptions>(options => options.Enabled = false);
        await using var provider = services.BuildServiceProvider();
        using (var setup = provider.CreateScope())
            setup.ServiceProvider.GetRequiredService<BudgetDbContext>().Database.EnsureCreated();

        using var scope = provider.CreateScope();
        var audit = scope.ServiceProvider.GetRequiredService<IAuditLog>();
        await audit.WriteAsync(new AuditEntry { EventType = AuditEventTypes.Login, Summary = "Login succeeded" });

        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
        Assert.Equal(0, await db.AuditEvents.CountAsync());
    }

    [Fact]
    public async Task UniqueEmail_RejectsASecondUser_AndAllowsABlankEmail()
    {
        var email = new CapturingEmail();
        await using var provider = Host(email);
        using var scope = provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
        var workspace = new Workspace
        {
            Name = "Existing",
            CreatedDate = DateTime.UtcNow,
            SubscriptionStatus = SubscriptionStatuses.None,
            PlanCode = SubscriptionStatuses.HouseholdPlan
        };
        db.Workspaces.Add(workspace);
        await db.SaveChangesAsync();

        var blank = await users.CreateAsync(new ApplicationUser
        {
            UserName = "TheMallard",
            WorkspaceId = workspace.Id
        }, Password);
        var first = await users.CreateAsync(new ApplicationUser
        {
            UserName = "ada@example.com",
            Email = "ada@example.com",
            WorkspaceId = workspace.Id
        }, Password);
        var second = await users.CreateAsync(new ApplicationUser
        {
            UserName = "ada-two@example.com",
            Email = "ada@example.com",
            WorkspaceId = workspace.Id
        }, Password);

        Assert.True(blank.Succeeded, string.Join("; ", blank.Errors.Select(error => error.Description)));
        Assert.True(first.Succeeded, string.Join("; ", first.Errors.Select(error => error.Description)));
        Assert.False(second.Succeeded);
        Assert.Contains(second.Errors, error => error.Code == "DuplicateEmail");
    }

    [Fact]
    public void WorkspaceName_UsesTheLocalPart_AndFallsBackWhenItIsBlank()
    {
        Assert.Equal("ada", SaasAccountService.WorkspaceNameFromEmail("ada@example.com"));
        Assert.Equal("My budget", SaasAccountService.WorkspaceNameFromEmail("   @example.com"));
        Assert.Equal(100, SaasAccountService.WorkspaceNameFromEmail(new string('a', 150) + "@example.com").Length);
    }

    [Fact]
    public async Task TrialDays_BelowOne_UsesFourteen()
    {
        var email = new CapturingEmail();
        await using var provider = Host(email, services =>
            services.Configure<SaasOptions>(options => options.TrialDays = 0));
        using var scope = provider.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<ISaasAccountService>();
        await accounts.SignupAsync("ada@example.com", Password, BaseUrl, null);

        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
        var workspace = await db.Workspaces.SingleAsync();
        Assert.InRange(
            workspace.TrialEndsAt!.Value,
            DateTime.UtcNow.AddDays(14).AddMinutes(-2),
            DateTime.UtcNow.AddDays(14).AddMinutes(2));
    }

    private static async Task<(ServiceProvider Provider, ISaasAccountService Accounts, ApplicationUser User, string Token)> ConfirmedSetup(bool confirm)
    {
        var email = new CapturingEmail();
        var provider = Host(email);
        var scope = provider.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<ISaasAccountService>();
        await accounts.SignupAsync("ada@example.com", Password, BaseUrl, null);
        var (userId, token) = SaasForms.ParseLink(SaasForms.LinkPath(email, "ada@example.com", "/verify-email"));
        if (confirm)
            Assert.Equal(SaasTokenResult.Success, await accounts.ConfirmEmailAsync(userId, token, null));

        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByIdAsync(userId))!;
        scope.Dispose();
        return (provider, provider.CreateScope().ServiceProvider.GetRequiredService<ISaasAccountService>(), user, token);
    }

    private static ServiceProvider Host(CapturingEmail email, Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection().SetApplicationName("BudgetApp");
        services.AddInfrastructureInMemory("SaasUnit_" + Guid.NewGuid().ToString("N"));
        services.Configure<SaasOptions>(options =>
        {
            options.Enabled = true;
            options.TrialDays = 14;
        });
        configure?.Invoke(services);

        foreach (var descriptor in services.Where(item => item.ServiceType == typeof(ITransactionalEmail)).ToList())
            services.Remove(descriptor);
        services.AddSingleton(email);
        services.AddSingleton<ITransactionalEmail>(email);

        var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<BudgetDbContext>().Database.EnsureCreated();
        return provider;
    }
}
