using BudgetApp.Core.Interfaces;

namespace BudgetApp.Core.Entities;

/// <summary>
/// A bank or card transaction submitted by an agent through POST /bank-transactions/ingest.
/// Amount uses the app sign: negative is money out, positive is money in.
/// Real-world state: not plan-scoped.
/// </summary>
public class BankTransaction : IWorkspaceScoped
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }

    public string ProviderTxnId { get; set; } = string.Empty;
    public string ProviderAccountId { get; set; } = string.Empty;
    public int? AccountId { get; set; }

    public DateOnly PostedDate { get; set; }
    public decimal Amount { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? MerchantName { get; set; }
    public string? CategoryPrimary { get; set; }
    public string? CategoryDetailed { get; set; }
    public bool Pending { get; set; }

    public DateTime FirstSeenUtc { get; set; }
    public DateTime LastSeenUtc { get; set; }

    public Account? Account { get; set; }
}
