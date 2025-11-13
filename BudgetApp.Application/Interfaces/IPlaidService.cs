namespace BudgetApp.Application.Interfaces;

public interface IPlaidService
{
    /// <summary>
    /// Creates a Link token for Plaid Link UI component
    /// </summary>
    Task<string> GetLinkTokenAsync(string userId);

    /// <summary>
    /// Exchanges a public token from Plaid Link for an access token and stores the Plaid Item
    /// Returns the PlaidItem ID
    /// </summary>
    Task<int> ExchangePublicTokenAsync(string publicToken);

    /// <summary>
    /// Syncs all accounts for a Plaid Item and stores them in the database
    /// </summary>
    Task SyncPlaidAccountsAsync(int plaidItemId);

    /// <summary>
    /// Updates balances for all Plaid accounts linked to a Plaid Item
    /// </summary>
    Task UpdateBalancesAsync(int plaidItemId);

    /// <summary>
    /// Removes a Plaid Item and all its associated data
    /// </summary>
    Task RemovePlaidItemAsync(int plaidItemId);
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
