using BudgetApp.Core.Entities;

namespace BudgetApp.Core.Common;

/// <summary>
/// Income and transfer classification for spend review: exclusions, pair matching,
/// coverage against budgeted Income and Transfer rows, and cadence.
/// </summary>
public static class IncomeTransferReviewRules
{
    public const int PairWindowDays = 3;
    public const decimal PairAmountRatio = 0.02m;

    public sealed record TransferLeg(
        BankTransaction Outflow,
        BankTransaction? Inflow,
        int? FromAccountId,
        int? ToAccountId,
        decimal Amount,
        DateOnly Date,
        string DisplayName,
        string FindingKey);

    public static bool IsIncomeCategory(string? categoryPrimary, string? categoryDetailed) =>
        ContainsAny(categoryPrimary, "income") || ContainsAny(categoryDetailed, "income");

    public static bool IsRefundOrReversal(string? categoryPrimary, string? categoryDetailed, string? name, string? merchantName) =>
        ContainsAny(categoryPrimary, "refund")
        || ContainsAny(categoryDetailed, "refund")
        || ContainsAny(name, "refund", "reversal", "return")
        || ContainsAny(merchantName, "refund");

    public static bool IsLoanPaymentCategory(string? categoryPrimary, string? categoryDetailed) =>
        ContainsAny(categoryPrimary, "loan_payments", "loan payments")
        || ContainsAny(categoryDetailed, "loan_payments", "loan payment");

    public static bool IsIncomeInflow(
        BankTransaction txn,
        bool postedOnCreditCard,
        bool pairedAsTransfer)
    {
        if (txn.Pending || txn.Amount <= 0m)
            return false;
        if (pairedAsTransfer)
            return false;
        if (postedOnCreditCard)
            return false;
        if (SpendReviewRules.IsInternalTransfer(txn.CategoryPrimary, txn.CategoryDetailed, txn.Name, txn.MerchantName))
            return false;
        if (SpendReviewRules.IsCreditCardPayment(
                txn.Amount, txn.CategoryPrimary, txn.CategoryDetailed, txn.Name, txn.MerchantName, postedOnCreditCard))
            return false;
        if (IsRefundOrReversal(txn.CategoryPrimary, txn.CategoryDetailed, txn.Name, txn.MerchantName))
            return false;
        if (IsLoanPaymentCategory(txn.CategoryPrimary, txn.CategoryDetailed))
            return false;
        return true;
    }

    public static bool IsTransferLike(
        BankTransaction txn,
        bool postedOnCreditCard)
    {
        if (txn.Pending)
            return false;
        if (SpendReviewRules.IsInternalTransfer(txn.CategoryPrimary, txn.CategoryDetailed, txn.Name, txn.MerchantName))
            return true;
        if (SpendReviewRules.IsCreditCardPayment(
                txn.Amount, txn.CategoryPrimary, txn.CategoryDetailed, txn.Name, txn.MerchantName, postedOnCreditCard))
            return true;
        if (IsLoanPaymentCategory(txn.CategoryPrimary, txn.CategoryDetailed))
            return true;
        return false;
    }

    public static bool AmountsPair(decimal left, decimal right)
    {
        var a = Math.Abs(left);
        var b = Math.Abs(right);
        if (a <= 0m || b <= 0m)
            return false;
        var delta = Math.Abs(a - b);
        if (delta <= TransactionMatchRules.ExactTolerance)
            return true;
        return TransactionMatchRules.Relative(Math.Max(a, b), delta) <= PairAmountRatio;
    }

    /// <summary>
    /// Pair opposite-sign, same-amount rows on two linked accounts within ±3 days.
    /// Each transaction is used at most once. Unpaired transfer-like rows stay as
    /// single-leg findings.
    /// </summary>
    public static List<TransferLeg> BuildTransferLegs(
        IReadOnlyList<BankTransaction> posted,
        IReadOnlySet<int> cardIds)
    {
        var rows = posted.Where(t => !t.Pending).OrderBy(t => t.PostedDate).ThenBy(t => t.Id).ToList();
        var taken = new HashSet<int>();
        var legs = new List<TransferLeg>();

        var outflows = rows.Where(t => t.Amount < 0m).ToList();
        var inflows = rows.Where(t => t.Amount > 0m).ToList();

        foreach (var outflow in outflows)
        {
            BankTransaction? best = null;
            var bestGap = int.MaxValue;
            foreach (var inflow in inflows)
            {
                if (taken.Contains(inflow.Id))
                    continue;
                if (outflow.AccountId is not int from || inflow.AccountId is not int to || from == to)
                    continue;
                if (!AmountsPair(outflow.Amount, inflow.Amount))
                    continue;
                var gap = Math.Abs(outflow.PostedDate.DayNumber - inflow.PostedDate.DayNumber);
                if (gap > PairWindowDays)
                    continue;
                if (gap < bestGap || (gap == bestGap && (best == null || inflow.Id < best.Id)))
                {
                    best = inflow;
                    bestGap = gap;
                }
            }

            if (best == null)
                continue;

            taken.Add(outflow.Id);
            taken.Add(best.Id);
            legs.Add(ToLeg(outflow, best));
        }

        foreach (var row in rows)
        {
            if (taken.Contains(row.Id))
                continue;
            var onCard = row.AccountId is int id && cardIds.Contains(id);
            if (!IsTransferLike(row, onCard))
                continue;
            taken.Add(row.Id);
            legs.Add(ToLeg(row, null));
        }

        return legs;
    }

    public static HashSet<int> PairedTransactionIds(IReadOnlyList<TransferLeg> legs)
    {
        var ids = new HashSet<int>();
        foreach (var leg in legs)
        {
            ids.Add(leg.Outflow.Id);
            if (leg.Inflow != null)
                ids.Add(leg.Inflow.Id);
        }
        return ids;
    }

    public static bool CoversIncome(Income income, BankTransaction txn, DateOnly asOf)
    {
        if (!SpendReviewRules.IsCurrent(income, asOf) || txn.Amount <= 0m)
            return false;

        var nameScore = Math.Max(
            TransactionMatchRules.ScoreName(income.Name, txn.Name, txn.MerchantName),
            TransactionMatchRules.ScoreName(income.Description, txn.Name, txn.MerchantName));
        var nameHit = nameScore >= 1.0m
            || MerchantEquals(income.Name, txn)
            || MerchantEquals(income.Description, txn);
        var amountClose = SpendReviewRules.AmountClose(income.Amount, txn.Amount);
        var accountMatch = income.DepositAccountId is not int deposit
            || txn.AccountId is not int acct
            || deposit == acct;
        var incomeLike = IsIncomeCategory(txn.CategoryPrimary, txn.CategoryDetailed);

        if (nameHit && (amountClose || incomeLike || accountMatch))
            return true;
        return accountMatch && amountClose && incomeLike;
    }

    public static bool CoversTransfer(Transfer transfer, TransferLeg leg, DateOnly asOf)
    {
        if (!SpendReviewRules.IsCurrent(transfer, asOf))
            return false;

        var txn = leg.Outflow;
        var nameScore = Math.Max(
            TransactionMatchRules.ScoreName(transfer.Name, txn.Name, txn.MerchantName),
            TransactionMatchRules.ScoreName(transfer.Description, txn.Name, txn.MerchantName));
        if (leg.Inflow != null)
        {
            nameScore = Math.Max(nameScore, Math.Max(
                TransactionMatchRules.ScoreName(transfer.Name, leg.Inflow.Name, leg.Inflow.MerchantName),
                TransactionMatchRules.ScoreName(transfer.Description, leg.Inflow.Name, leg.Inflow.MerchantName)));
        }

        var nameHit = nameScore >= 1.0m
            || MerchantEquals(transfer.Name, txn)
            || MerchantEquals(transfer.Description, txn)
            || (leg.Inflow != null && (MerchantEquals(transfer.Name, leg.Inflow) || MerchantEquals(transfer.Description, leg.Inflow)));
        var amountClose = transfer.UseDynamicAmount || SpendReviewRules.AmountClose(transfer.Amount, leg.Amount);
        var fromMatch = transfer.FromAccountId is not int from
            || leg.FromAccountId is not int actualFrom
            || from == actualFrom;
        var toMatch = transfer.ToAccountId is not int to
            || leg.ToAccountId is not int actualTo
            || to == actualTo;
        var accountsAlign = fromMatch && toMatch
            && (transfer.FromAccountId == null || leg.FromAccountId != null || transfer.ToAccountId == null || leg.ToAccountId != null);

        if (nameHit && amountClose)
            return true;
        if (accountsAlign && amountClose && (transfer.FromAccountId != null || transfer.ToAccountId != null))
            return true;
        return nameHit && accountsAlign;
    }

    public static SpendReviewRules.Cadence? DetectIncomeCadence(
        IReadOnlyList<DateOnly> dates,
        bool incomeCategory)
    {
        var cadence = SpendReviewRules.DetectCadence(dates, minOccurrences: 2);
        if (cadence != null)
            return cadence;
        if (!incomeCategory)
            return null;

        var ordered = SpendReviewRules.CollapseBursts(dates);
        if (ordered.Count < 2)
            return null;
        return new SpendReviewRules.Cadence("Monthly", 1, Math.Max(1, ordered[^1].DayNumber - ordered[0].DayNumber) / Math.Max(1, ordered.Count - 1));
    }

    public static string ItemKey(int id) => id.ToString();

    public static string TransferFindingKey(TransferLeg leg)
    {
        var merchant = SpendReviewRules.MerchantKey(leg.Outflow.MerchantName, leg.Outflow.Name);
        if (string.IsNullOrWhiteSpace(merchant) && leg.Inflow != null)
            merchant = SpendReviewRules.MerchantKey(leg.Inflow.MerchantName, leg.Inflow.Name);
        if (string.IsNullOrWhiteSpace(merchant))
            merchant = "transfer";
        var from = leg.FromAccountId?.ToString() ?? "x";
        var to = leg.ToAccountId?.ToString() ?? "x";
        var key = $"{merchant} {from} {to}";
        return SpendReviewRules.NormalizeKey(key);
    }

    private static TransferLeg ToLeg(BankTransaction primary, BankTransaction? pair)
    {
        BankTransaction outflow;
        BankTransaction? inflow;
        if (primary.Amount < 0m)
        {
            outflow = primary;
            inflow = pair;
        }
        else
        {
            outflow = pair ?? primary;
            inflow = pair == null ? primary : pair;
            if (pair == null)
            {
                // Single inflow leg: treat the posting account as the destination.
                var displayIn = DisplayName(primary);
                var inflowLeg = new TransferLeg(
                    primary,
                    null,
                    null,
                    primary.AccountId,
                    Math.Abs(primary.Amount),
                    primary.PostedDate,
                    displayIn,
                    "");
                return inflowLeg with { FindingKey = TransferFindingKey(inflowLeg) };
            }
        }

        int? from = outflow.Amount < 0m ? outflow.AccountId : null;
        int? to = inflow?.AccountId ?? (outflow.Amount > 0m ? outflow.AccountId : null);
        if (outflow.Amount > 0m && inflow == null)
        {
            from = null;
            to = outflow.AccountId;
        }

        var display = DisplayName(outflow.Amount < 0m ? outflow : inflow ?? outflow);
        var date = outflow.PostedDate;
        if (inflow != null && inflow.PostedDate < date)
            date = inflow.PostedDate;
        var amount = Math.Abs(outflow.Amount < 0m ? outflow.Amount : (inflow?.Amount ?? outflow.Amount));
        var leg = new TransferLeg(outflow, inflow, from, to, TransactionMatchRules.RoundMoney(amount), date, display, "");
        return leg with { FindingKey = TransferFindingKey(leg) };
    }

    private static string DisplayName(BankTransaction txn)
    {
        if (!string.IsNullOrWhiteSpace(txn.MerchantName))
            return txn.MerchantName.Trim();
        return TransactionMatchRules.CleanDescriptor(txn.Name) ?? txn.Name;
    }

    private static bool MerchantEquals(string? label, BankTransaction txn)
    {
        var key = SpendReviewRules.NormalizeKey(label);
        if (key.Length < 3)
            return false;
        var merchant = SpendReviewRules.MerchantKey(txn.MerchantName, txn.Name);
        var name = SpendReviewRules.NormalizeKey(txn.Name);
        return merchant == key || name == key;
    }

    private static bool ContainsAny(string? haystack, params string[] needles)
    {
        if (string.IsNullOrWhiteSpace(haystack))
            return false;
        foreach (var needle in needles)
        {
            if (haystack.Contains(needle, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
