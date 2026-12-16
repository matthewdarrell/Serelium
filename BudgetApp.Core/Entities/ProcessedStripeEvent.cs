namespace BudgetApp.Core.Entities;

/// <summary>
/// One Stripe webhook delivery. The event id is the primary key so a retry does no work.
/// The raw payload is not stored. Not workspace-scoped: a tenant query must not list this table.
/// </summary>
public class ProcessedStripeEvent
{
    public string EventId { get; set; } = "";
    public string EventType { get; set; } = "";
    public DateTime ReceivedAt { get; set; }
    public DateTime StripeCreatedUtc { get; set; }
    public int? WorkspaceId { get; set; }
    public string Outcome { get; set; } = "";
}
