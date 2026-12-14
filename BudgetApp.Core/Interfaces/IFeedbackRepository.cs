using BudgetApp.Core.Entities;

namespace BudgetApp.Core.Interfaces;

/// <summary>
/// One feedback row plus the workspace name, for the system-admin page only.
/// </summary>
public sealed class FeedbackAdminRow
{
    public required FeedbackItem Item { get; init; }
    public required string WorkspaceName { get; init; }
}

public interface IFeedbackRepository : IRepository<FeedbackItem>
{
    /// <summary>
    /// Every workspace. This is the only feedback read that bypasses the tenant filter.
    /// Application code calls it only from the admin methods on the feedback service.
    /// </summary>
    Task<IReadOnlyList<FeedbackAdminRow>> ListAcrossWorkspacesAsync();

    /// <summary>
    /// One row in any workspace. Same restriction as <see cref="ListAcrossWorkspacesAsync"/>.
    /// </summary>
    Task<FeedbackItem?> FindAcrossWorkspacesAsync(int id);
}
