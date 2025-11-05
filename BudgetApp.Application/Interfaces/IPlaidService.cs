namespace BudgetApp.Application.Interfaces;

public interface IPlaidService
{
    /// <summary>
    /// Creates a Link token for Plaid Link UI component
    /// </summary>
    Task<string> GetLinkTokenAsync(string userId);

    /// <summary>
    /// Exchanges a public token from Plaid Link for an access token
    /// </summary>
    Task<string> ExchangePublicTokenAsync(string publicToken);

    /// <summary>
    /// Gets account balances from Plaid
    /// </summary>
    Task<Dictionary<string, decimal>> GetAccountBalancesAsync(string accessToken);

    /// <summary>
    /// Gets account details from Plaid (name, type, etc.)
    /// </summary>
    Task<List<PlaidAccountInfo>> GetAccountDetailsAsync(string accessToken);

    /// <summary>
    /// Stores an access token securely for an account
    /// </summary>
    Task StoreAccessTokenAsync(int accountId, string accessToken, string itemId);

    /// <summary>
    /// Retrieves the stored access token for an account
    /// </summary>
    Task<string?> GetAccessTokenAsync(int accountId);

    /// <summary>
    /// Removes the stored access token for an account (disconnect)
    /// </summary>
    Task RemoveAccessTokenAsync(int accountId);
}

/// <summary>
/// Represents account information from Plaid
/// </summary>
public class PlaidAccountInfo
{
    public string AccountId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string OfficialName { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty; // depository, credit, loan, investment
    public string Subtype { get; set; } = string.Empty; // checking, savings, credit card, etc.
    public decimal CurrentBalance { get; set; }
    public decimal? AvailableBalance { get; set; }
    public decimal? CreditLimit { get; set; }
    public string? InstitutionName { get; set; }
}
