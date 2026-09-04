namespace BudgetApp.Core.Interfaces;

/// <summary>
/// Marks an entity that belongs to a single workspace (tenancy boundary).
/// Query filters and insert stamping use this; Identity tables do not implement it.
/// </summary>
public interface IWorkspaceScoped
{
    int WorkspaceId { get; set; }
}
