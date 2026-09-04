namespace BudgetApp.Core.Interfaces;

/// <summary>
/// Outbound Plaid port. Implemented in Infrastructure (Going.Plaid SDK).
/// </summary>
public interface IPlaidService
{
    Task<string> GetLinkTokenAsync(string userId);
    Task<int> ExchangePublicTokenAsync(string publicToken);
    Task SyncPlaidAccountsAsync(int plaidItemId);
    Task UpdateBalancesAsync(int plaidItemId);
    Task RemovePlaidItemAsync(int plaidItemId);
}

public class PlaidAccountInfo
{
    public string AccountId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string OfficialName { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string Subtype { get; set; } = string.Empty;
    public decimal CurrentBalance { get; set; }
    public decimal? AvailableBalance { get; set; }
    public decimal? CreditLimit { get; set; }
    public string? InstitutionName { get; set; }
}
