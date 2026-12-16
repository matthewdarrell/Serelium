using BudgetApp.Core.Interfaces;

namespace BudgetApp.Core.Entities.Plaid;

/// <summary>LEGACY: kept only so the EF model and existing database table stay unchanged. Unused since the in-app Plaid integration was removed.</summary>
public class AccountPlaidMapping : IWorkspaceScoped
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }
    public int AccountId { get; set; } // FK to Account
    public int PlaidAccountId { get; set; } // FK to PlaidAccount
    public bool AutoSyncEnabled { get; set; } = true;
    public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
    public bool IsActive { get; set; } = true;

    // Navigation properties
    public virtual Account Account { get; set; } = null!;
    public virtual PlaidAccount PlaidAccount { get; set; } = null!;
}
