using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Entities.Plaid;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

public class BalanceSyncService : IBalanceSyncService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IPlaidService _plaidService;

    public BalanceSyncService(IUnitOfWork unitOfWork, IPlaidService plaidService)
    {
        _unitOfWork = unitOfWork;
        _plaidService = plaidService;
    }

    public async Task<BalanceSyncResult> SyncAccountBalanceAsync(int accountId)
    {
        var account = await _unitOfWork.Accounts.GetByIdAsync(accountId);

        if (account == null)
        {
            return new BalanceSyncResult
            {
                AccountId = accountId,
                AccountName = "Unknown",
                Success = false,
                ErrorMessage = "Account not found",
                SyncedAt = DateTime.UtcNow
            };
        }

        // Check if account is linked to Plaid
        var mapping = await _unitOfWork.AccountPlaidMappings.GetByAccountIdAsync(accountId);

        if (mapping == null)
        {
            return new BalanceSyncResult
            {
                AccountId = accountId,
                AccountName = account.Name,
                Success = false,
                ErrorMessage = "Account is not linked to Plaid",
                SyncedAt = DateTime.UtcNow
            };
        }

        try
        {
            var oldBalance = account.Balance;

            // Update balances for the Plaid item
            await _plaidService.UpdateBalancesAsync(mapping.PlaidAccount.PlaidItemId);

            // Reload the PlaidAccount to get updated balance
            var plaidAccount = await _unitOfWork.PlaidAccounts.GetByIdAsync(mapping.PlaidAccountId);

            if (plaidAccount != null)
            {
                account.Balance = plaidAccount.CurrentBalance;
                account.UpdatedDate = DateTime.UtcNow;
                await _unitOfWork.SaveChangesAsync();

                return new BalanceSyncResult
                {
                    AccountId = accountId,
                    AccountName = account.Name,
                    Success = true,
                    OldBalance = oldBalance,
                    NewBalance = plaidAccount.CurrentBalance,
                    SyncedAt = DateTime.UtcNow
                };
            }
            else
            {
                return new BalanceSyncResult
                {
                    AccountId = accountId,
                    AccountName = account.Name,
                    Success = false,
                    ErrorMessage = "Plaid account not found after sync",
                    SyncedAt = DateTime.UtcNow
                };
            }
        }
        catch (Exception ex)
        {
            return new BalanceSyncResult
            {
                AccountId = accountId,
                AccountName = account.Name,
                Success = false,
                ErrorMessage = ex.Message,
                SyncedAt = DateTime.UtcNow
            };
        }
    }

    public async Task<List<BalanceSyncResult>> SyncAllAccountsAsync()
    {
        var mappings = await _unitOfWork.AccountPlaidMappings.GetAllActiveAsync();

        var results = new List<BalanceSyncResult>();

        foreach (var mapping in mappings)
        {
            var result = await SyncAccountBalanceAsync(mapping.AccountId);
            results.Add(result);
        }

        return results;
    }

    public async Task<AccountSyncStatus> GetSyncStatusAsync(int accountId)
    {
        var account = await _unitOfWork.Accounts.GetByIdAsync(accountId);

        if (account == null)
        {
            return new AccountSyncStatus
            {
                AccountId = accountId,
                AccountName = "Unknown",
                IsLinked = false,
                AutoSyncEnabled = false
            };
        }

        var mapping = await _unitOfWork.AccountPlaidMappings.GetByAccountIdAsync(accountId);

        if (mapping == null)
        {
            return new AccountSyncStatus
            {
                AccountId = accountId,
                AccountName = account.Name,
                IsLinked = false,
                Provider = null,
                LastSyncDate = null,
                SyncStatus = null,
                ErrorMessage = null,
                AutoSyncEnabled = false
            };
        }

        return new AccountSyncStatus
        {
            AccountId = accountId,
            AccountName = account.Name,
            IsLinked = true,
            Provider = "Plaid",
            LastSyncDate = mapping.PlaidAccount.LastSyncDate,
            SyncStatus = mapping.PlaidAccount.PlaidItem.SyncStatus,
            ErrorMessage = mapping.PlaidAccount.PlaidItem.SyncErrorMessage,
            AutoSyncEnabled = mapping.AutoSyncEnabled
        };
    }

    public async Task LinkAccountToPlaidAsync(int accountId, int plaidAccountId, bool autoSync = true)
    {
        // Check if mapping already exists
        var existing = await _unitOfWork.AccountPlaidMappings.GetByAccountIdAsync(accountId);

        if (existing != null)
        {
            // Update existing mapping
            existing.PlaidAccountId = plaidAccountId;
            existing.AutoSyncEnabled = autoSync;
            existing.IsActive = true;
        }
        else
        {
            // Create new mapping
            var mapping = new AccountPlaidMapping
            {
                AccountId = accountId,
                PlaidAccountId = plaidAccountId,
                AutoSyncEnabled = autoSync,
                CreatedDate = DateTime.UtcNow,
                IsActive = true
            };
            await _unitOfWork.AccountPlaidMappings.AddAsync(mapping);
        }

        await _unitOfWork.SaveChangesAsync();

        // Immediately sync the account balance
        await SyncAccountBalanceAsync(accountId);
    }

    public async Task UnlinkAccountFromPlaidAsync(int accountId)
    {
        var mapping = await _unitOfWork.AccountPlaidMappings.GetByAccountIdAsync(accountId);

        if (mapping != null)
        {
            mapping.IsActive = false;
            await _unitOfWork.SaveChangesAsync();
        }
    }
}
