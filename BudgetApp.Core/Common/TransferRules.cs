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
}
