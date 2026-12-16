namespace BudgetApp.Core.Billing;

public sealed record BillingAccess(
    bool SaasEnabled,
    bool WritesAllowed,
    string Status,
    DateTime? TrialEndsAt,
    DateTime? GraceUntil,
    DateTime? CurrentPeriodEnd,
    string PlanCode);

public sealed class CheckoutRequest
{
    public required int WorkspaceId { get; init; }
    public required string OwnerEmail { get; init; }
    public string? ExistingCustomerId { get; init; }
    public required string PriceId { get; init; }
    public DateTime? TrialEndsAt { get; init; }
    public required string SuccessUrl { get; init; }
    public required string CancelUrl { get; init; }
}

/// <summary>
/// What a Checkout Session must contain. The Stripe mapping uses this and nothing else,
/// so tests can assert trial alignment without opening a socket.
/// </summary>
public sealed class CheckoutDescription
{
    public required string Mode { get; init; }
    public required string PriceId { get; init; }
    public DateTime? TrialEndsAt { get; init; }
    public required string ClientReferenceId { get; init; }
    public required int WorkspaceId { get; init; }
    public string? CustomerId { get; init; }
    public string? CustomerEmail { get; init; }
}

public sealed class PortalRequest
{
    public required string CustomerId { get; init; }
    public required string ReturnUrl { get; init; }
}

public sealed class BillingSession
{
    public required string Id { get; init; }
    public required string Url { get; init; }
}

public sealed class BillingPage
{
    public int WorkspaceId { get; init; }
    public string WorkspaceName { get; init; } = "";
    public string Status { get; init; } = "";
    public string PlanCode { get; init; } = "";
    public DateTime? TrialEndsAt { get; init; }
    public DateTime? GraceUntil { get; init; }
    public DateTime? CurrentPeriodEnd { get; init; }
    public bool CancelAtPeriodEnd { get; init; }
    public bool WritesAllowed { get; init; }
    public string? StripeCustomerId { get; init; }
    public string? StripeSubscriptionId { get; init; }

    /// <summary>True when the signed-in user owns this workspace. A system admin who does not own it cannot start Checkout.</summary>
    public bool CanManageBilling { get; init; }
}

public sealed class TenantAdminRow
{
    public int WorkspaceId { get; init; }
    public string WorkspaceName { get; init; } = "";
    public string? OwnerEmail { get; init; }
    public string? OwnerUserName { get; init; }
    public string Status { get; init; } = "";
    public string PlanCode { get; init; } = "";
    public DateTime? TrialEndsAt { get; init; }
    public DateTime? GraceUntil { get; init; }
    public DateTime? CurrentPeriodEnd { get; init; }
    public string? StripeCustomerId { get; init; }
    public string? StripeSubscriptionId { get; init; }
    public bool WritesAllowed { get; init; }
}

public sealed class StripeWebhookResult
{
    public int StatusCode { get; init; }

    public static StripeWebhookResult Ok() => new() { StatusCode = 200 };
    public static StripeWebhookResult BadRequest() => new() { StatusCode = 400 };
}
