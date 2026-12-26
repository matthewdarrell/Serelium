using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;

namespace BudgetApp.Web.Helpers;

/// <summary>
/// Labels and grouping for recurring transfers in the UI.
/// Card payments stay <see cref="Transfer"/> rows; this only names the payment mode
/// and splits Bank Transfers from Credit Card Payments.
/// </summary>
public static class TransferPaymentDisplay
{
    public const string StatementBalanceLabel = "Statement Balance";
    public const string CurrentBalanceLabel = "Current Balance";
    public const string FixedPaydownPrefix = "Fixed Paydown";

    public static bool IsCreditCardPayment(Transfer transfer, IEnumerable<Account>? accounts = null) =>
        TransferRules.IsCreditCardPayment(transfer, accounts);

    public static IReadOnlyList<Transfer> BankTransfers(IEnumerable<Transfer> transfers, IEnumerable<Account>? accounts = null) =>
        transfers.Where(t => !IsCreditCardPayment(t, accounts)).ToList();

    public static IReadOnlyList<Transfer> CreditCardPayments(IEnumerable<Transfer> transfers, IEnumerable<Account>? accounts = null) =>
        transfers.Where(t => IsCreditCardPayment(t, accounts)).ToList();

    public static IReadOnlyList<Transfer> AutoPaymentsForCard(
        IEnumerable<Transfer> transfers,
        int cardAccountId,
        IEnumerable<Account>? accounts = null) =>
        transfers
            .Where(t => t.ToAccountId == cardAccountId && IsCreditCardPayment(t, accounts))
            .OrderByDescending(t => t.IsActive)
            .ThenBy(t => t.NextDueDate)
            .ThenBy(t => t.Name)
            .ToList();

    /// <summary>
    /// Dynamic payments use the stored <see cref="Transfer.DynamicAmountType"/> strings
    /// (<c>StatementBalance</c> / <c>CurrentBalance</c>). A fixed amount into a card is a
    /// Fixed Paydown that the projection caps at remaining debt.
    /// </summary>
    public static string PaymentModeLabel(Transfer transfer)
    {
        if (transfer.UseDynamicAmount)
        {
            return transfer.DynamicAmountType == "CurrentBalance"
                ? CurrentBalanceLabel
                : StatementBalanceLabel;
        }

        return $"{FixedPaydownPrefix} {transfer.Amount.ToString("C")}";
    }

    public static string PaymentModeBadgeClass(Transfer transfer) =>
        transfer.UseDynamicAmount ? "bg-warning" : "bg-info";

    public static string FromAccountName(Transfer transfer, IEnumerable<Account>? accounts = null) =>
        TransferRules.ResolveFromAccount(transfer, accounts)?.Name ?? "—";

    public static string ToAccountName(Transfer transfer, IEnumerable<Account>? accounts = null) =>
        TransferRules.ResolveToAccount(transfer, accounts)?.Name ?? "—";

    public static Transfer Clone(Transfer source, bool copyId = true) => new()
    {
        Id = copyId ? source.Id : 0,
        Name = source.Name,
        Description = source.Description,
        CategoryId = source.CategoryId,
        Amount = source.Amount,
        FromAccountId = source.FromAccountId,
        ToAccountId = source.ToAccountId,
        StartDate = source.StartDate,
        EndDate = source.EndDate,
        Frequency = source.Frequency,
        FrequencyInterval = source.FrequencyInterval,
        IsAutoPay = source.IsAutoPay,
        UseDynamicAmount = source.UseDynamicAmount,
        DynamicAmountType = string.IsNullOrEmpty(source.DynamicAmountType) ? "StatementBalance" : source.DynamicAmountType,
        IsActive = source.IsActive,
        Notes = source.Notes
    };

    /// <summary>
    /// Next calendar day matching the card's payment day (1–31, clamped to month-end).
    /// Today counts when today is that day.
    /// </summary>
    public static DateTime NextCardPaymentDate(int paymentDay, DateTime today)
    {
        today = today.Date;
        if (paymentDay < 1 || paymentDay > 31)
            return today;

        var actualDay = Math.Min(paymentDay, DateTime.DaysInMonth(today.Year, today.Month));
        var target = new DateTime(today.Year, today.Month, actualDay);
        if (target < today)
        {
            var nextMonth = today.AddMonths(1);
            actualDay = Math.Min(paymentDay, DateTime.DaysInMonth(nextMonth.Year, nextMonth.Month));
            target = new DateTime(nextMonth.Year, nextMonth.Month, actualDay);
        }

        return target;
    }

    public static Transfer NewCardAutoPayment(
        CreditCardAccount card,
        IEnumerable<Account> accounts,
        int defaultCategoryId,
        DateTime today)
    {
        var fromAccountId = accounts
            .Where(a => a.IsActive && a is CheckingAccount)
            .OrderBy(a => a.Name)
            .Select(a => (int?)a.Id)
            .FirstOrDefault()
            ?? accounts
                .Where(a => a.IsActive && a.Id != card.Id && a is not CreditCardAccount && a is not LoanAccount)
                .OrderBy(a => a.Name)
                .Select(a => (int?)a.Id)
                .FirstOrDefault();

        return new Transfer
        {
            Name = $"Pay {card.Name}",
            ToAccountId = card.Id,
            FromAccountId = fromAccountId,
            CategoryId = defaultCategoryId,
            Amount = 0,
            StartDate = NextCardPaymentDate(card.PaymentDate, today),
            Frequency = "Monthly",
            IsAutoPay = true,
            IsActive = true,
            UseDynamicAmount = true,
            DynamicAmountType = "StatementBalance"
        };
    }
}
