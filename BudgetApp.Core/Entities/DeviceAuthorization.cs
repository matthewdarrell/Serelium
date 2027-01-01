namespace BudgetApp.Core.Entities;

/// <summary>
/// One agent-started device-authorization request (RFC 8628 style). Nothing about
/// the user's budget is created until a human approves. The issued API key is
/// stored protected and returned to the agent exactly once.
/// </summary>
public class DeviceAuthorization
{
    public int Id { get; set; }

    /// <summary>SHA-256 hex of the device code the agent polls with.</summary>
    public string DeviceCodeHash { get; set; } = string.Empty;

    /// <summary>SHA-256 hex of the normalized user code shown to the human.</summary>
    public string UserCodeHash { get; set; } = string.Empty;

    /// <summary>Display form of the user code, for example <c>WDJB-MJHT</c>.</summary>
    public string UserCodeDisplay { get; set; } = string.Empty;

    public string Email { get; set; } = string.Empty;

    public string AgentName { get; set; } = string.Empty;

    /// <summary>Pending, Approved, Denied, Expired, or Consumed.</summary>
    public string Status { get; set; } = DeviceAuthorizationStatuses.Pending;

    public DateTime CreatedUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public DateTime? LastPollUtc { get; set; }
    public int IntervalSeconds { get; set; } = 5;

    public string? ApprovedByUserId { get; set; }
    public int? WorkspaceId { get; set; }
    public int? ApiKeyId { get; set; }

    /// <summary>Data-protected API key plaintext, held only until the agent polls once.</summary>
    public string? ProtectedApiKey { get; set; }

    public string? IpAddress { get; set; }
}

public static class DeviceAuthorizationStatuses
{
    public const string Pending = "Pending";
    public const string Approved = "Approved";
    public const string Denied = "Denied";
    public const string Expired = "Expired";
    public const string Consumed = "Consumed";
}
