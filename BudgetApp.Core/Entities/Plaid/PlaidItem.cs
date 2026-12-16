using BudgetApp.Core.Interfaces;

namespace BudgetApp.Core.Entities.Plaid;

/// <summary>LEGACY: kept only so the EF model and existing database table stay unchanged. Unused since the in-app Plaid integration was removed.</summary>
public class PlaidItem : IWorkspaceScoped
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }
    public string ItemId { get; set; } = string.Empty; // Plaid's Item ID
    public string AccessToken { get; set; } = string.Empty; // Encrypted access token (should use encryption in production)
    public string InstitutionId { get; set; } = string.Empty; // Plaid's institution ID
    public string? InstitutionName { get; set; }
    public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
    public DateTime? LastSyncDate { get; set; }
    public string? SyncStatus { get; set; } // "Success", "Error", "NeedsReauth", etc.
    public string? SyncErrorMessage { get; set; }
    public bool IsActive { get; set; } = true;

    // Navigation properties
    public virtual ICollection<PlaidAccount> PlaidAccounts { get; set; } = new List<PlaidAccount>();
}
