using System.Security.Cryptography;
using System.Text;
using BudgetApp.Core.Common;
using BudgetApp.Core.Configuration;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BudgetApp.Infrastructure.Identity;

public class DeviceAuthorizationService : IDeviceAuthorizationService
{
    private const string ProtectorPurpose = "Serelium.DeviceAuth.IssuedKey";
    private static readonly char[] UserCodeAlphabet = "BCDFGHJKLMNPQRSTVWXZ".ToCharArray();

    private readonly BudgetDbContext _db;
    private readonly UserManager<ApplicationUser> _users;
    private readonly ISaasAccountService _accounts;
    private readonly IAuditLog _audit;
    private readonly IDataProtector _protector;
    private readonly IOptions<SaasOptions> _options;

    public DeviceAuthorizationService(
        BudgetDbContext db,
        UserManager<ApplicationUser> users,
        ISaasAccountService accounts,
        IAuditLog audit,
        IDataProtectionProvider protection,
        IOptions<SaasOptions> options)
    {
        _db = db;
        _users = users;
        _accounts = accounts;
        _audit = audit;
        _protector = protection.CreateProtector(ProtectorPurpose);
        _options = options;
    }

    public async Task<DeviceStartResult> StartAsync(DeviceStartRequest request, CancellationToken cancellationToken = default)
    {
        var email = (request.Email ?? string.Empty).Trim();
        if (!IsEmail(email))
            return DeviceStartResult.Fail(SaasAccountCopy.InvalidEmail);

        var inviteError = InviteError(request.InviteCode);
        if (inviteError != null)
            return DeviceStartResult.Fail(inviteError);

        var agentName = string.IsNullOrWhiteSpace(request.AgentName) ? "AI assistant" : request.AgentName.Trim();
        if (agentName.Length > 100)
            agentName = agentName[..100];

        var lifetime = TimeSpan.FromMinutes(Math.Max(1, _options.Value.RateLimits?.DeviceCodeLifetimeMinutes ?? 10));
        var interval = Math.Max(1, _options.Value.RateLimits?.DevicePollIntervalSeconds ?? 5);
        var deviceCode = Base64Url(RandomNumberGenerator.GetBytes(32));
        var userCode = NewUserCode();
        var now = DateTime.UtcNow;

        var row = new DeviceAuthorization
        {
            DeviceCodeHash = Hash(deviceCode),
            UserCodeHash = Hash(NormalizeUserCode(userCode)),
            UserCodeDisplay = userCode,
            Email = email,
            AgentName = agentName,
            Status = DeviceAuthorizationStatuses.Pending,
            CreatedUtc = now,
            ExpiresUtc = now.Add(lifetime),
            IntervalSeconds = interval,
            IpAddress = Truncate(request.IpAddress, 64)
        };
        _db.DeviceAuthorizations.Add(row);
        await _db.SaveChangesAsync(cancellationToken);

        await _audit.WriteAlwaysAsync(new AuditEntry
        {
            EventType = AuditEventTypes.DeviceAuthStarted,
            Summary = "Assistant asked to connect",
            MetadataJson = "{\"agentName\":\"" + Escape(agentName) + "\"}",
            IpAddress = request.IpAddress
        }, cancellationToken);

        var baseUrl = (request.VerificationBaseUrl ?? string.Empty).TrimEnd('/');
        var verification = baseUrl + "/device";
        return DeviceStartResult.Ok(
            deviceCode,
            userCode,
            verification,
            verification + "?user_code=" + Uri.EscapeDataString(userCode),
            (int)lifetime.TotalSeconds,
            interval);
    }

    public async Task<DevicePollResult> PollAsync(string deviceCode, string? ipAddress, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(deviceCode) || deviceCode.Length > 200)
            return DevicePollResult.Fail("invalid_grant");

        var hash = Hash(deviceCode.Trim());
        var row = await _db.DeviceAuthorizations.FirstOrDefaultAsync(item => item.DeviceCodeHash == hash, cancellationToken);
        if (row == null)
            return DevicePollResult.Fail("invalid_grant");

        var interval = Math.Max(1, row.IntervalSeconds);
        var now = DateTime.UtcNow;
        if (row.ExpiresUtc <= now && row.Status == DeviceAuthorizationStatuses.Pending)
        {
            row.Status = DeviceAuthorizationStatuses.Expired;
            await _db.SaveChangesAsync(cancellationToken);
            return DevicePollResult.Fail("expired_token", interval);
        }

        if (row.LastPollUtc is DateTime last && now - last < TimeSpan.FromSeconds(interval))
        {
            row.IntervalSeconds = interval + 5;
            row.LastPollUtc = now;
            await _db.SaveChangesAsync(cancellationToken);
            return DevicePollResult.Fail("slow_down", row.IntervalSeconds);
        }

        row.LastPollUtc = now;

        if (row.Status == DeviceAuthorizationStatuses.Denied)
        {
            await _db.SaveChangesAsync(cancellationToken);
            return DevicePollResult.Fail("access_denied", interval);
        }

        if (row.Status is DeviceAuthorizationStatuses.Expired or DeviceAuthorizationStatuses.Consumed)
        {
            await _db.SaveChangesAsync(cancellationToken);
            return DevicePollResult.Fail(row.Status == DeviceAuthorizationStatuses.Consumed ? "invalid_grant" : "expired_token", interval);
        }

        if (row.Status == DeviceAuthorizationStatuses.Pending)
        {
            await _db.SaveChangesAsync(cancellationToken);
            return DevicePollResult.Fail("authorization_pending", interval);
        }

        if (row.Status != DeviceAuthorizationStatuses.Approved || string.IsNullOrEmpty(row.ProtectedApiKey))
        {
            await _db.SaveChangesAsync(cancellationToken);
            return DevicePollResult.Fail("invalid_grant", interval);
        }

        string plaintext;
        try
        {
            plaintext = _protector.Unprotect(row.ProtectedApiKey);
        }
        catch (CryptographicException)
        {
            row.Status = DeviceAuthorizationStatuses.Consumed;
            row.ProtectedApiKey = null;
            await _db.SaveChangesAsync(cancellationToken);
            return DevicePollResult.Fail("invalid_grant", interval);
        }

        row.Status = DeviceAuthorizationStatuses.Consumed;
        row.ProtectedApiKey = null;
        await _db.SaveChangesAsync(cancellationToken);

        await _audit.WriteAlwaysAsync(new AuditEntry
        {
            EventType = AuditEventTypes.DeviceAuthIssued,
            WorkspaceId = row.WorkspaceId,
            ActorUserId = row.ApprovedByUserId,
            ActorApiKeyId = row.ApiKeyId,
            Summary = "Assistant received its API key",
            IpAddress = ipAddress
        }, cancellationToken);

        return DevicePollResult.Token(plaintext);
    }

    public async Task<DeviceAuthorizationView?> FindByUserCodeAsync(string userCode, CancellationToken cancellationToken = default)
    {
        var row = await FindRowByUserCodeAsync(userCode, cancellationToken);
        if (row == null)
            return null;

        await ExpireIfNeededAsync(row, cancellationToken);
        var existing = await FindUserByEmailAsync(row.Email);
        return new DeviceAuthorizationView
        {
            Id = row.Id,
            UserCodeDisplay = row.UserCodeDisplay,
            Email = row.Email,
            AgentName = row.AgentName,
            Status = row.Status,
            ExpiresUtc = row.ExpiresUtc,
            AccountExists = existing != null,
            SignupAllowed = _options.Value.Enabled && existing == null
        };
    }

    public async Task<DeviceDecisionResult> ApproveAsync(
        string userCode,
        string actorUserId,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var row = await FindRowByUserCodeAsync(userCode, cancellationToken);
        if (row == null)
            return DeviceDecisionResult.Fail("That code is not valid.");

        await ExpireIfNeededAsync(row, cancellationToken);
        if (row.Status != DeviceAuthorizationStatuses.Pending)
            return DeviceDecisionResult.Fail("That request is no longer waiting for approval.");

        var actor = await _users.FindByIdAsync(actorUserId);
        if (actor == null)
            return DeviceDecisionResult.Fail("Sign in to approve this request.");

        if (!EmailMatches(actor, row.Email))
            return DeviceDecisionResult.Fail("Sign in with the email this assistant used.");

        if (_options.Value.DeviceEmailVerificationEnabled && !actor.EmailConfirmed)
            return DeviceDecisionResult.VerifyEmail();

        var workspace = await _db.Workspaces.FirstOrDefaultAsync(item => item.Id == actor.WorkspaceId, cancellationToken);
        if (workspace == null || !string.Equals(workspace.OwnerUserId, actor.Id, StringComparison.Ordinal))
            return DeviceDecisionResult.Fail("Only the workspace owner can approve an assistant.");

        var plaintext = ApiKeySecrets.GeneratePlaintext();
        var key = new ApiKey
        {
            UserId = actor.Id,
            CreatedByUserId = actor.Id,
            WorkspaceId = workspace.Id,
            Name = row.AgentName,
            KeyPrefix = ApiKeySecrets.DisplayPrefix(plaintext),
            KeyHash = ApiKeySecrets.Hash(plaintext),
            CreatedDate = DateTime.UtcNow,
            Scope = ApiKeyScopes.Agent
        };
        _db.ApiKeys.Add(key);
        await _db.SaveChangesAsync(cancellationToken);

        row.Status = DeviceAuthorizationStatuses.Approved;
        row.ApprovedByUserId = actor.Id;
        row.WorkspaceId = workspace.Id;
        row.ApiKeyId = key.Id;
        row.ProtectedApiKey = _protector.Protect(plaintext);
        await _db.SaveChangesAsync(cancellationToken);

        await _audit.WriteAlwaysAsync(new AuditEntry
        {
            EventType = AuditEventTypes.ApiKeyCreated,
            WorkspaceId = workspace.Id,
            ActorUserId = actor.Id,
            ActorApiKeyId = key.Id,
            Summary = "Agent API key created",
            IpAddress = ipAddress
        }, cancellationToken);

        await _audit.WriteAlwaysAsync(new AuditEntry
        {
            EventType = AuditEventTypes.DeviceAuthApproved,
            WorkspaceId = workspace.Id,
            ActorUserId = actor.Id,
            ActorApiKeyId = key.Id,
            Summary = "Owner approved assistant access",
            MetadataJson = "{\"agentName\":\"" + Escape(row.AgentName) + "\"}",
            IpAddress = ipAddress
        }, cancellationToken);

        return DeviceDecisionResult.Ok();
    }

    public async Task<DeviceDecisionResult> DenyAsync(
        string userCode,
        string actorUserId,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var row = await FindRowByUserCodeAsync(userCode, cancellationToken);
        if (row == null)
            return DeviceDecisionResult.Fail("That code is not valid.");

        await ExpireIfNeededAsync(row, cancellationToken);
        if (row.Status != DeviceAuthorizationStatuses.Pending)
            return DeviceDecisionResult.Fail("That request is no longer waiting for approval.");

        var actor = await _users.FindByIdAsync(actorUserId);
        if (actor == null || !EmailMatches(actor, row.Email))
            return DeviceDecisionResult.Fail("Sign in with the email this assistant used.");

        row.Status = DeviceAuthorizationStatuses.Denied;
        row.ApprovedByUserId = actor.Id;
        row.WorkspaceId = actor.WorkspaceId;
        await _db.SaveChangesAsync(cancellationToken);

        await _audit.WriteAlwaysAsync(new AuditEntry
        {
            EventType = AuditEventTypes.DeviceAuthDenied,
            WorkspaceId = actor.WorkspaceId,
            ActorUserId = actor.Id,
            Summary = "Owner denied assistant access",
            IpAddress = ipAddress
        }, cancellationToken);

        return DeviceDecisionResult.Ok();
    }

    public async Task<DeviceDecisionResult> SignupAndApproveAsync(
        string userCode,
        string password,
        string? inviteCode,
        string linkBase,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        if (!_options.Value.Enabled)
            return DeviceDecisionResult.Fail("Create the account on the sign-up page, then return here.");

        var row = await FindRowByUserCodeAsync(userCode, cancellationToken);
        if (row == null)
            return DeviceDecisionResult.Fail("That code is not valid.");

        await ExpireIfNeededAsync(row, cancellationToken);
        if (row.Status != DeviceAuthorizationStatuses.Pending)
            return DeviceDecisionResult.Fail("That request is no longer waiting for approval.");

        var existing = await FindUserByEmailAsync(row.Email);
        if (existing != null)
            return DeviceDecisionResult.Fail("An account already exists for this email. Sign in to approve.");

        var signup = await _accounts.SignupAsync(row.Email, password, linkBase, ipAddress, cancellationToken, inviteCode);
        if (!string.IsNullOrEmpty(signup.ValidationError))
            return DeviceDecisionResult.Fail(signup.ValidationError);

        var created = await FindUserByEmailAsync(row.Email);
        if (created == null)
            return DeviceDecisionResult.Fail("The account could not be created.");

        if (_options.Value.DeviceEmailVerificationEnabled && !created.EmailConfirmed)
            return DeviceDecisionResult.VerifyEmail();

        return await ApproveAsync(userCode, created.Id, ipAddress, cancellationToken);
    }

    private async Task<DeviceAuthorization?> FindRowByUserCodeAsync(string userCode, CancellationToken cancellationToken)
    {
        var normalized = NormalizeUserCode(userCode);
        if (normalized.Length == 0)
            return null;
        var hash = Hash(normalized);
        return await _db.DeviceAuthorizations.FirstOrDefaultAsync(item => item.UserCodeHash == hash, cancellationToken);
    }

    private async Task ExpireIfNeededAsync(DeviceAuthorization row, CancellationToken cancellationToken)
    {
        if (row.Status == DeviceAuthorizationStatuses.Pending && row.ExpiresUtc <= DateTime.UtcNow)
        {
            row.Status = DeviceAuthorizationStatuses.Expired;
            await _db.SaveChangesAsync(cancellationToken);
        }
    }

    private async Task<ApplicationUser?> FindUserByEmailAsync(string email)
    {
        var byEmail = await _users.FindByEmailAsync(email);
        if (byEmail != null)
            return byEmail;
        return await _users.FindByNameAsync(email);
    }

    private static bool EmailMatches(ApplicationUser user, string email) =>
        string.Equals(user.Email, email, StringComparison.OrdinalIgnoreCase)
        || string.Equals(user.UserName, email, StringComparison.OrdinalIgnoreCase);

    private string? InviteError(string? inviteCode)
    {
        if (!_options.Value.Enabled)
            return null;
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

    private static bool IsEmail(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 200 || value.Contains(' '))
            return false;
        try
        {
            var parsed = new System.Net.Mail.MailAddress(value);
            return parsed.Address.Equals(value, StringComparison.OrdinalIgnoreCase);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string NewUserCode()
    {
        Span<char> chars = stackalloc char[8];
        for (var i = 0; i < chars.Length; i++)
            chars[i] = UserCodeAlphabet[RandomNumberGenerator.GetInt32(UserCodeAlphabet.Length)];
        return string.Concat(chars[..4], "-", chars[4..]);
    }

    public static string NormalizeUserCode(string? userCode)
    {
        if (string.IsNullOrWhiteSpace(userCode))
            return string.Empty;
        var chars = userCode.Trim().ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray();
        return new string(chars);
    }

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string? Truncate(string? value, int max)
    {
        if (string.IsNullOrEmpty(value))
            return null;
        return value.Length <= max ? value : value[..max];
    }

    private static string Escape(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
}
