using BudgetApp.Core.Entities;

namespace BudgetApp.Core.Common;

/// <summary>Shared validation rules for recurring transfers.</summary>
public static class TransferRules
{
    public const string DynamicAmountRequiresCreditCardMessage =
        "A dynamic amount transfer must pay a credit card. Choose a credit card as the To account, or turn off dynamic amount.";

    /// <summary>
    /// A dynamic amount (CurrentBalance or StatementBalance) is read off the card the transfer pays,
    /// so the destination has to be a <see cref="CreditCardAccount"/>.
    /// </summary>
    public static bool IsValidDynamicTarget(Account? toAccount) => toAccount is CreditCardAccount;

    /// <summary>
    /// A credit-card payment is a transfer whose destination is a <see cref="CreditCardAccount"/>.
    /// Bank transfers are every other transfer, including those with no To account.
    /// </summary>
    public static bool IsCreditCardPayment(Account? toAccount) => toAccount is CreditCardAccount;

    /// <summary>
    /// Resolves the destination account from the hydrated navigation, then from a lookup list.
    /// </summary>
    public static Account? ResolveToAccount(Transfer transfer, IEnumerable<Account>? accounts = null)
    {
        if (transfer.ToAccount != null)
            return transfer.ToAccount;
        if (transfer.ToAccountId is int toId)
            return accounts?.FirstOrDefault(a => a.Id == toId);
        return null;
    }

    /// <summary>
    /// Resolves the source account from the hydrated navigation, then from a lookup list.
    /// </summary>
    public static Account? ResolveFromAccount(Transfer transfer, IEnumerable<Account>? accounts = null)
    {
        if (transfer.FromAccount != null)
            return transfer.FromAccount;
        if (transfer.FromAccountId is int fromId)
            return accounts?.FirstOrDefault(a => a.Id == fromId);
        return null;
    }

    public static bool IsCreditCardPayment(Transfer transfer, IEnumerable<Account>? accounts = null) =>
        IsCreditCardPayment(ResolveToAccount(transfer, accounts));
}
