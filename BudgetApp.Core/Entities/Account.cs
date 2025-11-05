using System.Text.Json.Serialization;

namespace BudgetApp.Core.Entities;

public abstract class Account
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public decimal Balance { get; set; }
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedDate { get; set; }

    // Balance sync properties
    public string? ExternalAccountId { get; set; } // ID from external provider (Plaid, etc.)
    public string? ExternalProvider { get; set; } // "Plaid", "Manual", etc.
    public DateTime? LastSyncDate { get; set; } // When balance was last synced
    public bool AutoSyncEnabled { get; set; } = false; // Whether to auto-sync this account
    public string? SyncStatus { get; set; } // "Success", "Error", "NeedsReauth", etc.
    public string? SyncErrorMessage { get; set; } // Last error message if sync failed

    // Navigation properties
    [JsonIgnore]
    public virtual ICollection<Transaction> Transactions { get; set; } = new List<Transaction>();
}
