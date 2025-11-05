namespace BudgetApp.Application.Interfaces;

public interface IBalanceSyncService
{
    /// <summary>
    /// Syncs the balance for a single account from its external provider
    /// </summary>
    Task<BalanceSyncResult> SyncAccountBalanceAsync(int accountId);

    /// <summary>
    /// Syncs balances for all accounts that have AutoSyncEnabled = true
    /// </summary>
    Task<List<BalanceSyncResult>> SyncAllAccountsAsync();

    /// <summary>
    /// Gets the sync status for an account
    /// </summary>
    Task<AccountSyncStatus> GetSyncStatusAsync(int accountId);
}

/// <summary>
/// Result of a balance sync operation
/// </summary>
public class BalanceSyncResult
{
    public int AccountId { get; set; }
    public string AccountName { get; set; } = string.Empty;
    public bool Success { get; set; }
    public string? ErrorMessage { get; set; }
    public decimal? OldBalance { get; set; }
    public decimal? NewBalance { get; set; }
    public DateTime SyncedAt { get; set; }
}

/// <summary>
/// Sync status information for an account
/// </summary>
public class AccountSyncStatus
{
    public int AccountId { get; set; }
    public string AccountName { get; set; } = string.Empty;
    public bool IsLinked { get; set; }
    public string? Provider { get; set; }
    public DateTime? LastSyncDate { get; set; }
    public string? SyncStatus { get; set; }
    public string? ErrorMessage { get; set; }
    public bool AutoSyncEnabled { get; set; }
}
