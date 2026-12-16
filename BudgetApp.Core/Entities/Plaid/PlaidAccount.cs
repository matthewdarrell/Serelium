using BudgetApp.Core.Interfaces;

namespace BudgetApp.Core.Entities.Plaid;

/// <summary>LEGACY: kept only so the EF model and existing database table stay unchanged. Unused since the in-app Plaid integration was removed.</summary>
public class PlaidAccount : IWorkspaceScoped
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }
    public int PlaidItemId { get; set; } // FK to PlaidItem
    public string PlaidAccountId { get; set; } = string.Empty; // Plaid's account ID
    public string Name { get; set; } = string.Empty;
    public string? OfficialName { get; set; }
    public string Type { get; set; } = string.Empty; // depository, credit, loan, investment
    public string Subtype { get; set; } = string.Empty; // checking, savings, credit card, etc.
    public string? Mask { get; set; } // Last 4 digits
    public decimal CurrentBalance { get; set; }
    public decimal? AvailableBalance { get; set; }
    public decimal? CreditLimit { get; set; }
    public DateTime? LastSyncDate { get; set; }
    public bool IsActive { get; set; } = true;

    // Navigation properties
    public virtual PlaidItem PlaidItem { get; set; } = null!;
    public virtual ICollection<AccountPlaidMapping> AccountMappings { get; set; } = new List<AccountPlaidMapping>();
}
