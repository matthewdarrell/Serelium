using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using BudgetApp.Core.Common;
using BudgetApp.Core.Configuration;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BudgetApp.Infrastructure.Identity;

public class SaasAccountService : ISaasAccountService
{
    private readonly UserManager<ApplicationUser> _users;
    private readonly BudgetDbContext _db;
    private readonly ITransactionalEmail _email;
    private readonly IAuditLog _audit;
    private readonly IOptions<SaasOptions> _options;

    public SaasAccountService(
        UserManager<ApplicationUser> users,
        BudgetDbContext db,
        ITransactionalEmail email,
        IAuditLog audit,
        IOptions<SaasOptions> options)
    {
        _users = users;
        _db = db;
        _email = email;
        _audit = audit;
        _options = options;
    }

    public async Task<SaasSignupResult> SignupAsync(
        string email,
        string password,
        string linkBase,
        string? ipAddress,
        CancellationToken cancellationToken = default,
        string? inviteCode = null)
    {
        email = (email ?? string.Empty).Trim();
        if (!IsEmail(email))
            return SaasSignupResult.Invalid(SaasAccountCopy.InvalidEmail);
        if (string.IsNullOrEmpty(password))
            return SaasSignupResult.Invalid(SaasAccountCopy.PasswordRequired);

        var inviteError = InviteError(inviteCode);
        if (inviteError != null)
            return SaasSignupResult.Invalid(inviteError);

        var passwordError = await PasswordErrorAsync(password);
        if (passwordError != null)
            return SaasSignupResult.Invalid(passwordError);

        var autoVerify = _options.Value.AutoVerifySignup;
        var existing = await _users.FindByEmailAsync(email);
        if (existing != null)
        {
            if (!existing.EmailConfirmed && !autoVerify && !string.IsNullOrEmpty(existing.Email))
                await SendVerificationAsync(existing, linkBase, cancellationToken);
            return SaasSignupResult.Ok();
        }

        var free = _options.Value.FreeBilling;
        var trialDays = _options.Value.TrialDays > 0 ? _options.Value.TrialDays : 14;
        var workspace = new Workspace
        {
            Name = WorkspaceNameFromEmail(email),
            CreatedDate = DateTime.UtcNow,
            SubscriptionStatus = free ? SubscriptionStatuses.Active : SubscriptionStatuses.Trialing,
            TrialEndsAt = free ? null : DateTime.UtcNow.AddDays(trialDays),
            PlanCode = SubscriptionStatuses.HouseholdPlan
        };
        _db.Workspaces.Add(workspace);
        await _db.SaveChangesAsync(cancellationToken);

        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = autoVerify,
            WorkspaceId = workspace.Id,
            IsSystemAdmin = false
        };
        var created = await _users.CreateAsync(user, password);
        if (!created.Succeeded)
        {
            _db.Workspaces.Remove(workspace);
            await _db.SaveChangesAsync(cancellationToken);
            return SaasSignupResult.Ok();
        }

        workspace.OwnerUserId = user.Id;
        await _db.SaveChangesAsync(cancellationToken);

        await SeedCategoriesAsync(workspace.Id, cancellationToken);

        await _audit.WriteAsync(new AuditEntry
        {
            EventType = AuditEventTypes.Signup,
            WorkspaceId = workspace.Id,
            ActorUserId = user.Id,
            Summary = "Account created",
            IpAddress = ipAddress
        }, cancellationToken);

        if (!autoVerify)
            await SendVerificationAsync(user, linkBase, cancellationToken);
        return SaasSignupResult.Ok();
    }

    public async Task<SaasTokenResult> ConfirmEmailAsync(
        string userId,
        string token,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var user = await _users.FindByIdAsync(userId);
        if (user == null || string.IsNullOrWhiteSpace(token))
            return SaasTokenResult.InvalidOrExpired;

        var result = await _users.ConfirmEmailAsync(user, token);
        if (!result.Succeeded)
            return SaasTokenResult.InvalidOrExpired;

        // ConfirmEmail does not change the security stamp, so the same link would
        // stay valid. Rotate it once the address is confirmed.
        await _users.UpdateSecurityStampAsync(user);

        await _audit.WriteAsync(new AuditEntry
        {
            EventType = AuditEventTypes.EmailVerified,
            WorkspaceId = user.WorkspaceId,
            ActorUserId = user.Id,
            Summary = "Email verified",
            IpAddress = ipAddress
        }, cancellationToken);
        return SaasTokenResult.Success;
    }

    public async Task ResendVerificationAsync(
        string email,
        string linkBase,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var user = await _users.FindByEmailAsync((email ?? string.Empty).Trim());
        if (user == null || user.EmailConfirmed || string.IsNullOrEmpty(user.Email))
            return;

        await SendVerificationAsync(user, linkBase, cancellationToken);
    }

    public async Task RequestPasswordResetAsync(
        string email,
        string linkBase,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var user = await _users.FindByEmailAsync((email ?? string.Empty).Trim());
        if (user == null || string.IsNullOrEmpty(user.Email))
            return;

        var token = await _users.GeneratePasswordResetTokenAsync(user);
        var link = ResetLink(linkBase, user.Id, token);
        await _email.SendAsync(
            user.Email,
            "Reset your Serelium password",
            "Reset your Serelium password.\n\n" + link + "\n\nThis link expires in 24 hours. If you did not ask for this, ignore this message.\n",
            cancellationToken);

        await _audit.WriteAsync(new AuditEntry
        {
            EventType = AuditEventTypes.PasswordResetRequested,
            WorkspaceId = user.WorkspaceId,
            ActorUserId = user.Id,
            Summary = "Password reset requested",
            IpAddress = ipAddress
        }, cancellationToken);
    }

    public async Task<SaasTokenResult> ResetPasswordAsync(
        string userId,
        string token,
        string newPassword,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(newPassword))
            return SaasTokenResult.PasswordRejected;

        var user = await _users.FindByIdAsync(userId);
        if (user == null || string.IsNullOrWhiteSpace(token))
            return SaasTokenResult.InvalidOrExpired;

        var passwordError = await PasswordErrorAsync(newPassword);
        if (passwordError != null)
            return SaasTokenResult.PasswordRejected;

        var result = await _users.ResetPasswordAsync(user, token, newPassword);
        if (!result.Succeeded)
            return SaasTokenResult.InvalidOrExpired;

        await _audit.WriteAsync(new AuditEntry
        {
            EventType = AuditEventTypes.PasswordResetCompleted,
            WorkspaceId = user.WorkspaceId,
            ActorUserId = user.Id,
            Summary = "Password reset completed",
            IpAddress = ipAddress
        }, cancellationToken);
        return SaasTokenResult.Success;
    }

    public static string WorkspaceNameFromEmail(string email)
    {
        var at = email.IndexOf('@');
        var local = (at > 0 ? email[..at] : email).Trim();
        if (local.Length == 0)
            return "My budget";
        return local.Length <= 100 ? local : local[..100];
    }

    public static string VerificationLink(string linkBase, string userId, string token) =>
        $"{TrimBase(linkBase)}/verify-email?userId={Uri.EscapeDataString(userId)}&token={Uri.EscapeDataString(token)}";

    public static string ResetLink(string linkBase, string userId, string token) =>
        $"{TrimBase(linkBase)}/reset-password?userId={Uri.EscapeDataString(userId)}&token={Uri.EscapeDataString(token)}";

    private async Task SendVerificationAsync(ApplicationUser user, string linkBase, CancellationToken cancellationToken)
    {
        var token = await _users.GenerateEmailConfirmationTokenAsync(user);
        var link = VerificationLink(linkBase, user.Id, token);
        await _email.SendAsync(
            user.Email!,
            "Verify your Serelium email",
            "Confirm your email for Serelium.\n\n" + link + "\n\nThis link expires in 24 hours. If you did not sign up, ignore this message.\n",
            cancellationToken);
    }

    private async Task<string?> PasswordErrorAsync(string password)
    {
        var probe = new ApplicationUser { UserName = "password-probe", Email = "password-probe@example.com" };
        foreach (var validator in _users.PasswordValidators)
        {
            var result = await validator.ValidateAsync(_users, probe, password);
            if (!result.Succeeded)
                return string.Join(" ", result.Errors.Select(error => error.Description));
        }

        return null;
    }

    private static bool IsEmail(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 200 || value.Contains(' '))
            return false;
        try
        {
            var parsed = new MailAddress(value);
            return parsed.Address.Equals(value, StringComparison.OrdinalIgnoreCase);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string TrimBase(string linkBase) => (linkBase ?? string.Empty).TrimEnd('/');

    private string? InviteError(string? inviteCode)
    {
        var expected = _options.Value.SignupInviteCode?.Trim() ?? "";
        if (expected.Length == 0)
            return null;
        if (string.IsNullOrWhiteSpace(inviteCode))
            return SaasAccountCopy.InviteRequired;
        return InviteMatches(expected, inviteCode.Trim()) ? null : SaasAccountCopy.InviteInvalid;
    }

    private static bool InviteMatches(string expected, string provided)
    {
        var left = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        var right = SHA256.HashData(Encoding.UTF8.GetBytes(provided));
        return CryptographicOperations.FixedTimeEquals(left, right);
    }

    private async Task SeedCategoriesAsync(int workspaceId, CancellationToken cancellationToken)
    {
        if (await _db.Categories.IgnoreQueryFilters().AnyAsync(category => category.WorkspaceId == workspaceId, cancellationToken))
            return;

        _db.Categories.AddRange(DefaultWorkspaceCategories.Create(workspaceId, DateTime.UtcNow));
        await _db.SaveChangesAsync(cancellationToken);
    }
}
