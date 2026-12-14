namespace BudgetApp.Application.DTOs;

public sealed class FeedbackDraft
{
    public required string Type { get; init; }
    public required string Source { get; init; }
    public required string Title { get; init; }
    public required string Description { get; init; }
    public string? Severity { get; init; }
    public string? Context { get; init; }
    public string? AgentName { get; init; }
    public int? ApiKeyId { get; init; }
}

/// <summary>
/// Cross-workspace row for the system-admin page. Includes the admin note.
/// The API response is a different type and does not include it.
/// </summary>
public sealed class FeedbackAdminItem
{
    public int Id { get; init; }
    public int WorkspaceId { get; init; }
    public string WorkspaceName { get; init; } = "";
    public string Type { get; init; } = "";
    public string Source { get; init; } = "";
    public string? Severity { get; init; }
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public string? Context { get; init; }
    public string? AgentName { get; init; }
    public string Status { get; init; } = "";
    public string? AdminNote { get; init; }
    public DateTime CreatedUtc { get; init; }
    public DateTime UpdatedUtc { get; init; }
}
