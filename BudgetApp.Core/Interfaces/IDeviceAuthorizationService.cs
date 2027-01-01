namespace BudgetApp.Core.Interfaces;

public sealed class DeviceStartRequest
{
    public required string Email { get; init; }
    public string? InviteCode { get; init; }
    public string? AgentName { get; init; }
    public string? IpAddress { get; init; }
    public required string VerificationBaseUrl { get; init; }
}

public sealed class DeviceStartResult
{
    public bool Accepted { get; init; }
    public string? Error { get; init; }
    public string DeviceCode { get; init; } = "";
    public string UserCode { get; init; } = "";
    public string VerificationUri { get; init; } = "";
    public string VerificationUriComplete { get; init; } = "";
    public int ExpiresIn { get; init; }
    public int Interval { get; init; }

    public static DeviceStartResult Fail(string error) => new() { Error = error };

    public static DeviceStartResult Ok(
        string deviceCode,
        string userCode,
        string verificationUri,
        string verificationUriComplete,
        int expiresIn,
        int interval) => new()
    {
        Accepted = true,
        DeviceCode = deviceCode,
        UserCode = userCode,
        VerificationUri = verificationUri,
        VerificationUriComplete = verificationUriComplete,
        ExpiresIn = expiresIn,
        Interval = interval
    };
}

public sealed class DevicePollResult
{
    public string? Error { get; init; }
    public string? AccessToken { get; init; }
    public string TokenType { get; init; } = "Bearer";
    public string Scope { get; init; } = "agent";
    public int Interval { get; init; }

    public bool Succeeded => AccessToken != null;

    public static DevicePollResult Fail(string error, int interval = 5) =>
        new() { Error = error, Interval = interval };

    public static DevicePollResult Token(string accessToken) =>
        new() { AccessToken = accessToken };
}

public sealed class DeviceAuthorizationView
{
    public int Id { get; init; }
    public string UserCodeDisplay { get; init; } = "";
    public string Email { get; init; } = "";
    public string AgentName { get; init; } = "";
    public string Status { get; init; } = "";
    public DateTime ExpiresUtc { get; init; }
    public bool AccountExists { get; init; }
    public bool SignupAllowed { get; init; }
}

public sealed class DeviceDecisionResult
{
    public bool Succeeded { get; init; }
    public string? Error { get; init; }
    public bool NeedsEmailVerification { get; init; }

    public static DeviceDecisionResult Ok() => new() { Succeeded = true };

    public static DeviceDecisionResult Fail(string error) => new() { Error = error };

    public static DeviceDecisionResult VerifyEmail() => new()
    {
        Error = "Verify your email, then return to this page to approve access.",
        NeedsEmailVerification = true
    };
}

/// <summary>
/// Agent-initiated connection. Implemented in Infrastructure because approval
/// creates Identity users and API keys. Nothing is created until a human approves.
/// </summary>
public interface IDeviceAuthorizationService
{
    Task<DeviceStartResult> StartAsync(DeviceStartRequest request, CancellationToken cancellationToken = default);

    Task<DevicePollResult> PollAsync(string deviceCode, string? ipAddress, CancellationToken cancellationToken = default);

    Task<DeviceAuthorizationView?> FindByUserCodeAsync(string userCode, CancellationToken cancellationToken = default);

    Task<DeviceDecisionResult> ApproveAsync(
        string userCode,
        string actorUserId,
        string? ipAddress,
        CancellationToken cancellationToken = default);

    Task<DeviceDecisionResult> DenyAsync(
        string userCode,
        string actorUserId,
        string? ipAddress,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates the account (when signup is allowed) and then approves. The password
    /// never leaves this call.
    /// </summary>
    Task<DeviceDecisionResult> SignupAndApproveAsync(
        string userCode,
        string password,
        string? inviteCode,
        string linkBase,
        string? ipAddress,
        CancellationToken cancellationToken = default);
}
