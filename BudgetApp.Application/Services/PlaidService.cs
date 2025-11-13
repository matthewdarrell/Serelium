using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Configuration;
using BudgetApp.Core.Entities.Plaid;
using BudgetApp.Core.Interfaces;
using Going.Plaid;
using Going.Plaid.Entity;
using Going.Plaid.Link;
using Going.Plaid.Item;
using Going.Plaid.Accounts;
using Microsoft.Extensions.Options;
using PlaidEnvironment = Going.Plaid.Environment;

namespace BudgetApp.Application.Services;

public class PlaidService : IPlaidService
{
    private readonly PlaidClient _plaidClient;
    private readonly PlaidConfiguration _config;
    private readonly IUnitOfWork _unitOfWork;

    public PlaidService(IOptions<PlaidConfiguration> config, IUnitOfWork unitOfWork)
    {
        _config = config.Value;
        _unitOfWork = unitOfWork;

        // Initialize Plaid client based on environment
        var environment = _config.Environment.ToLower() switch
        {
            "sandbox" => PlaidEnvironment.Sandbox,
            "development" => PlaidEnvironment.Development,
            "production" => PlaidEnvironment.Production,
            _ => PlaidEnvironment.Sandbox
        };

        _plaidClient = new PlaidClient(environment);
    }

    public async Task<string> GetLinkTokenAsync(string userId)
    {
        var request = new LinkTokenCreateRequest
        {
            ClientId = _config.ClientId,
            Secret = _config.Secret,
            User = new LinkTokenCreateRequestUser { ClientUserId = userId },
            ClientName = "Budget App",
            Products = _config.EnabledProducts.Select(p => p switch
            {
                "auth" => Products.Auth,
                "transactions" => Products.Transactions,
                "investments" => Products.Investments,
                "liabilities" => Products.Liabilities,
                _ => Products.Auth
            }).ToArray(),
            CountryCodes = new[] { CountryCode.Us },
            Language = Language.English
        };

        if (!string.IsNullOrEmpty(_config.WebhookUrl))
        {
            request.Webhook = _config.WebhookUrl;
        }

        var response = await _plaidClient.LinkTokenCreateAsync(request);

        if (response.Error != null)
        {
            throw new Exception($"Plaid error: {response.Error.ErrorMessage}");
        }

        return response.LinkToken ?? throw new Exception("Link token is null");
    }

    public async Task<int> ExchangePublicTokenAsync(string publicToken)
    {
        var request = new ItemPublicTokenExchangeRequest
        {
            ClientId = _config.ClientId,
            Secret = _config.Secret,
            PublicToken = publicToken
        };

        var response = await _plaidClient.ItemPublicTokenExchangeAsync(request);

        if (response.Error != null)
        {
            throw new Exception($"Plaid error: {response.Error.ErrorMessage}");
        }

        var accessToken = response.AccessToken ?? throw new Exception("Access token is null");
        var itemId = response.ItemId ?? throw new Exception("Item ID is null");

        // Get institution info
        var itemRequest = new ItemGetRequest
        {
            ClientId = _config.ClientId,
            Secret = _config.Secret,
            AccessToken = accessToken
        };

        var itemResponse = await _plaidClient.ItemGetAsync(itemRequest);
        var institutionId = itemResponse.Item?.InstitutionId ?? "unknown";

        // Store PlaidItem in database
        var plaidItem = new PlaidItem
        {
            ItemId = itemId,
            AccessToken = accessToken, // TODO: Encrypt in production
            InstitutionId = institutionId,
            CreatedDate = DateTime.UtcNow,
            IsActive = true
        };

        await _unitOfWork.PlaidItems.AddAsync(plaidItem);
        await _unitOfWork.SaveChangesAsync();

        // Immediately sync accounts for this item
        await SyncPlaidAccountsAsync(plaidItem.Id);

        return plaidItem.Id;
    }

    public async Task SyncPlaidAccountsAsync(int plaidItemId)
    {
        var plaidItem = await _unitOfWork.PlaidItems.GetByIdAsync(plaidItemId);
        if (plaidItem == null)
        {
            throw new Exception("Plaid item not found");
        }

        var request = new AccountsGetRequest
        {
            ClientId = _config.ClientId,
            Secret = _config.Secret,
            AccessToken = plaidItem.AccessToken
        };

        var response = await _plaidClient.AccountsGetAsync(request);

        if (response.Error != null)
        {
            plaidItem.SyncStatus = "Error";
            plaidItem.SyncErrorMessage = response.Error.ErrorMessage;
            await _unitOfWork.SaveChangesAsync();
            throw new Exception($"Plaid error: {response.Error.ErrorMessage}");
        }

        // Store or update accounts
        if (response.Accounts != null)
        {
            foreach (var account in response.Accounts)
            {
                var existing = await _unitOfWork.PlaidAccounts.GetByPlaidAccountIdAsync(account.AccountId);

                if (existing != null)
                {
                    // Update existing account
                    existing.Name = account.Name;
                    existing.OfficialName = account.OfficialName;
                    existing.Type = account.Type.ToString();
                    existing.Subtype = account.Subtype.ToString();
                    existing.Mask = account.Mask;
                    existing.CurrentBalance = (decimal)(account.Balances.Current ?? 0);
                    existing.AvailableBalance = (decimal?)account.Balances.Available;
                    existing.CreditLimit = (decimal?)account.Balances.Limit;
                    existing.LastSyncDate = DateTime.UtcNow;
                }
                else
                {
                    // Create new account
                    var plaidAccount = new PlaidAccount
                    {
                        PlaidItemId = plaidItemId,
                        PlaidAccountId = account.AccountId,
                        Name = account.Name,
                        OfficialName = account.OfficialName,
                        Type = account.Type.ToString(),
                        Subtype = account.Subtype.ToString(),
                        Mask = account.Mask,
                        CurrentBalance = (decimal)(account.Balances.Current ?? 0),
                        AvailableBalance = (decimal?)account.Balances.Available,
                        CreditLimit = (decimal?)account.Balances.Limit,
                        LastSyncDate = DateTime.UtcNow,
                        IsActive = true
                    };
                    await _unitOfWork.PlaidAccounts.AddAsync(plaidAccount);
                }
            }
        }

        plaidItem.LastSyncDate = DateTime.UtcNow;
        plaidItem.SyncStatus = "Success";
        plaidItem.SyncErrorMessage = null;

        await _unitOfWork.SaveChangesAsync();
    }

    public async Task UpdateBalancesAsync(int plaidItemId)
    {
        var plaidItem = await _unitOfWork.PlaidItems.GetByIdAsync(plaidItemId);
        if (plaidItem == null)
        {
            throw new Exception("Plaid item not found");
        }

        var request = new AccountsBalanceGetRequest
        {
            ClientId = _config.ClientId,
            Secret = _config.Secret,
            AccessToken = plaidItem.AccessToken
        };

        var response = await _plaidClient.AccountsBalanceGetAsync(request);

        if (response.Error != null)
        {
            plaidItem.SyncStatus = "Error";
            plaidItem.SyncErrorMessage = response.Error.ErrorMessage;
            await _unitOfWork.SaveChangesAsync();
            throw new Exception($"Plaid error: {response.Error.ErrorMessage}");
        }

        // Update balances
        if (response.Accounts != null)
        {
            foreach (var account in response.Accounts)
            {
                var plaidAccount = await _unitOfWork.PlaidAccounts.GetByPlaidAccountIdAsync(account.AccountId);
                if (plaidAccount != null)
                {
                    plaidAccount.CurrentBalance = (decimal)(account.Balances.Current ?? 0);
                    plaidAccount.AvailableBalance = (decimal?)account.Balances.Available;
                    plaidAccount.CreditLimit = (decimal?)account.Balances.Limit;
                    plaidAccount.LastSyncDate = DateTime.UtcNow;
                }
            }
        }

        plaidItem.LastSyncDate = DateTime.UtcNow;
        plaidItem.SyncStatus = "Success";
        plaidItem.SyncErrorMessage = null;

        await _unitOfWork.SaveChangesAsync();
    }

    public async Task RemovePlaidItemAsync(int plaidItemId)
    {
        var plaidItem = await _unitOfWork.PlaidItems.GetByIdAsync(plaidItemId);
        if (plaidItem != null)
        {
            plaidItem.IsActive = false;
            await _unitOfWork.SaveChangesAsync();
        }
    }
}
