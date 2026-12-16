namespace BudgetApp.Core.Entities;

/// <summary>
/// Append-only security event. Not workspace-scoped: a query filter must not
/// hide rows from the system admin, and tenant requests have no repository that
/// lists this table. Summaries must not contain passwords, tokens, or API keys.
/// </summary>
public class AuditEvent
{
    public long Id { get; set; }
    public DateTime OccurredUtc { get; set; }
    public string EventType { get; set; } = string.Empty;
    public int? WorkspaceId { get; set; }
    public string? ActorUserId { get; set; }
    public int? ActorApiKeyId { get; set; }
    public string Summary { get; set; } = string.Empty;
    public string? MetadataJson { get; set; }
    public string? IpAddress { get; set; }
}
