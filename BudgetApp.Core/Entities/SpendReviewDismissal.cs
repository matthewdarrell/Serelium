using BudgetApp.Core.Interfaces;

namespace BudgetApp.Core.Entities;

/// <summary>
/// A merchant, category, or expense-drift finding the user asked to hide.
/// <see cref="SnoozeUntil"/> null is a permanent dismiss. A timestamp hides the
/// finding until that instant; after it expires the finding resurfaces.
/// Real-world state: not plan-scoped.
/// </summary>
public class SpendReviewDismissal : IWorkspaceScoped
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }

    /// <summary>Merchant, Category, or Drift.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>
    /// Normalized merchant key, category key, or expense id as a decimal string.
    /// Unique with <see cref="WorkspaceId"/> and <see cref="Kind"/>.
    /// </summary>
    public string TargetKey { get; set; } = string.Empty;

    /// <summary>Set for Drift dismissals. Null for merchant and category.</summary>
    public int? ExpenseId { get; set; }

    /// <summary>Null means permanent. Otherwise the finding stays hidden until this UTC instant.</summary>
    public DateTime? SnoozeUntil { get; set; }

    public string? Reason { get; set; }

    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}
