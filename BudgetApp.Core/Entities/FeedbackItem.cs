using BudgetApp.Core.Common;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Core.Entities;

/// <summary>
/// A feature request, bug, or complaint filed by an agent for one workspace.
/// Status and the admin note are changed only by a system admin. The API never returns
/// <see cref="SubmittedByUserId"/>, <see cref="ApiKeyId"/>, or <see cref="AdminNote"/>.
/// </summary>
public class FeedbackItem : IWorkspaceScoped
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }

    public string Type { get; set; } = FeedbackKinds.Other;
    public string Source { get; set; } = FeedbackKinds.Agent;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string? Severity { get; set; }
    public string? Context { get; set; }
    public string? AgentName { get; set; }

    /// <summary>Identity user id of the workspace owner the key acted as. Not returned by the API.</summary>
    public string? SubmittedByUserId { get; set; }

    /// <summary>Key that submitted the row, when the auth ticket carried it. Not returned by the API.</summary>
    public int? ApiKeyId { get; set; }

    public string Status { get; set; } = FeedbackKinds.New;

    /// <summary>System-admin note. Not returned by the API.</summary>
    public string? AdminNote { get; set; }

    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}
