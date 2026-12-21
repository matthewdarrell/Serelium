using System.Text.RegularExpressions;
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
    public const decimal MinMissingIncomeAmount = 10.00m;
    public const decimal BudgetedIncomeAmountRatio = 0.10m;

    private static readonly string[] TransferSignalNeedles =
    [
        "transfer", "payment", "autopay", "ach", "venmo", "zelle", "wire", "xfer",
        "credit card", "checking", "savings"
    ];

    private static readonly Regex[] TransferSignalPatterns = TransferSignalNeedles
        .Select(needle => new Regex(
            $@"\b{Regex.Escape(needle)}\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled))
        .ToArray();

    private static readonly string[] RetailCategoryNeedles =
    [
        "food_and_drink", "food and drink", "general_merchandise", "general merchandise",
        "transportation", "travel", "entertainment", "personal_care", "personal care",
        "general_services", "general services"
    ];

    private static readonly string[] CardPurchaseCategoryNeedles =
    [
        .. RetailCategoryNeedles,
        "medical", "rent_and_utilities", "rent and utilities", "home_improvement", "home improvement"
    ];

    private static readonly HashSet<string> IncomeKeywordStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "refund", "credit", "return", "reversal", "reimbursement", "deposit",
        "payment", "income", "monthly", "bundle", "from", "with"
    };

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
        return HasTransferSignal(txn, postedOnCreditCard);
    }

    public static bool HasTransferSignal(BankTransaction txn, bool postedOnCreditCard)
    {
        if (HasCategoryTransferSignal(txn, postedOnCreditCard))
            return true;
        // Retail, dining, travel, and similar Plaid categories are never a
        // transfer from a name keyword alone.
        if (IsRetailSpendCategory(txn.CategoryPrimary, txn.CategoryDetailed))
            return false;
        return HasNameTransferSignal(txn, postedOnCreditCard);
    }

    /// <summary>
    /// Plaid transfer, card-payment, and loan-payment categories, plus a
    /// credit posted on the card itself. Name keywords are not included.
    /// </summary>
    public static bool HasCategoryTransferSignal(BankTransaction txn, bool postedOnCreditCard)
    {
        if (postedOnCreditCard && txn.Amount > 0m)
            return true;
        if (ContainsAny(txn.CategoryPrimary, "transfer")
            || ContainsAny(txn.CategoryDetailed, "transfer"))
            return true;
        if (SpendReviewRules.IsCreditCardPayment(
                txn.Amount, txn.CategoryPrimary, txn.CategoryDetailed, null, null, postedOnCreditCard))
            return true;
        if (IsLoanPaymentCategory(txn.CategoryPrimary, txn.CategoryDetailed))
            return true;
        return ContainsAny(txn.CategoryPrimary, "transfer_in", "transfer_out", "loan_payments")
            || ContainsAny(txn.CategoryDetailed, "transfer_in", "transfer_out", "loan_payments");
    }

    public static bool HasKeywordTransferSignal(BankTransaction txn) =>
        MatchesTransferKeyword(txn.Name) || MatchesTransferKeyword(txn.MerchantName);

    private static bool HasNameTransferSignal(BankTransaction txn, bool postedOnCreditCard)
    {
        if (SpendReviewRules.IsInternalTransfer(null, null, txn.Name, txn.MerchantName))
            return true;
        if (SpendReviewRules.IsCreditCardPayment(
                txn.Amount, null, null, txn.Name, txn.MerchantName, postedOnCreditCard))
            return true;
        return HasKeywordTransferSignal(txn);
    }

    public static bool IsRetailSpendCategory(string? categoryPrimary, string? categoryDetailed) =>
        ContainsAny(categoryPrimary, RetailCategoryNeedles)
        || ContainsAny(categoryDetailed, RetailCategoryNeedles);

    public static bool IsCardPurchaseCategory(string? categoryPrimary, string? categoryDetailed) =>
        ContainsAny(categoryPrimary, CardPurchaseCategoryNeedles)
        || ContainsAny(categoryDetailed, CardPurchaseCategoryNeedles);

    /// <summary>
    /// Opposite-sign pairs need a transfer-like signal on at least one leg.
    /// Two credit-card retail purchases or refunds never pair, even when the
    /// amounts happen to match. A merchant purchase on a card is never the
    /// source of a transfer into checking or savings: money moves from a
    /// bank account to a card (a payment), not out of a card purchase, so a
    /// medical charge and a same-amount HSA reimbursement stay unpaired.
    /// </summary>
    public static bool CanPairAsTransfer(
        BankTransaction outflow,
        BankTransaction inflow,
        IReadOnlySet<int> cardIds)
    {
        var outflowOnCard = outflow.AccountId is int from && cardIds.Contains(from);
        var inflowOnCard = inflow.AccountId is int to && cardIds.Contains(to);
        if (outflowOnCard && inflowOnCard
            && IsRetailSpendCategory(outflow.CategoryPrimary, outflow.CategoryDetailed)
            && IsRetailSpendCategory(inflow.CategoryPrimary, inflow.CategoryDetailed))
            return false;
        if (outflowOnCard && !inflowOnCard
            && IsCardPurchaseCategory(outflow.CategoryPrimary, outflow.CategoryDetailed)
            && !HasCategoryTransferSignal(outflow, postedOnCreditCard: true))
            return false;

        return HasTransferSignal(outflow, outflowOnCard) || HasTransferSignal(inflow, inflowOnCard);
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
                if (!CanPairAsTransfer(outflow, inflow, cardIds))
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

    /// <summary>
    /// Inflows that can prove a budgeted Income is still arriving. Unlike
    /// <see cref="IsIncomeInflow"/>, this keeps statement credits, refunds,
    /// card-side credits, and TRANSFER_IN deposits.
    /// </summary>
    public static bool IsBudgetedIncomeCandidate(BankTransaction txn) =>
        !txn.Pending && txn.Amount > 0m;

    public static bool AmountNearBudgetedIncome(decimal budgeted, decimal inflow)
    {
        if (budgeted <= 0m || inflow <= 0m)
            return false;
        var abs = Math.Abs(inflow - budgeted);
        if (abs <= TransactionMatchRules.ExactTolerance)
            return true;
        return TransactionMatchRules.Relative(budgeted, abs) <= BudgetedIncomeAmountRatio;
    }

    public static bool NameOverlapsIncome(Income income, BankTransaction txn) =>
        DistinctiveTokensOverlap(income.Name, txn) || DistinctiveTokensOverlap(income.Description, txn);

    /// <summary>
    /// Existing budgeted income: name/keyword overlap, the stricter CoversIncome
    /// rules, or a near-amount inflow. Callers that use the amount path must
    /// still require a repeating cadence so a one-off transfer does not count.
    /// </summary>
    public static bool MatchesBudgetedIncome(Income income, BankTransaction txn, DateOnly asOf)
    {
        if (!SpendReviewRules.IsCurrent(income, asOf) || txn.Amount <= 0m)
            return false;
        if (CoversIncome(income, txn, asOf) || NameOverlapsIncome(income, txn))
            return true;
        return AmountNearBudgetedIncome(income.Amount, txn.Amount);
    }

    public static bool HasNameSignalForBudgetedIncome(Income income, BankTransaction txn, DateOnly asOf) =>
        SpendReviewRules.IsCurrent(income, asOf)
        && txn.Amount > 0m
        && (CoversIncome(income, txn, asOf) || NameOverlapsIncome(income, txn));

    public static bool RepeatingAmountSupportsIncome(
        Income income,
        IReadOnlyList<BankTransaction> amountHits)
    {
        if (amountHits.Count < 2)
            return false;
        var amounts = amountHits.Select(t => t.Amount).ToList();
        if (!SpendReviewRules.AmountsAreStable(amounts)
            && !amountHits.All(t => AmountNearBudgetedIncome(income.Amount, t.Amount)))
            return false;

        var dates = amountHits.Select(t => t.PostedDate).ToList();
        var cadence = DetectIncomeCadence(dates, incomeCategory: true)
            ?? SpendReviewRules.DetectCadence(dates, minOccurrences: 2);
        if (cadence == null)
            return amountHits.Count >= 2 && AmountNearBudgetedIncome(income.Amount, SpendReviewRules.Median(amounts));

        if (string.IsNullOrWhiteSpace(income.Frequency))
            return true;
        return string.Equals(cadence.Frequency, income.Frequency, StringComparison.OrdinalIgnoreCase)
            || cadence.Frequency is "Monthly" or "Biweekly" or "Weekly";
    }

    public static bool TransferAmountsAreConsistent(IReadOnlyList<decimal> amounts)
    {
        if (amounts.Count == 0)
            return false;
        if (amounts.Count < 3)
        {
            var ordered = amounts.OrderBy(v => v).ToList();
            var median = ordered[ordered.Count / 2];
            if (median <= 0m)
                return false;
            return amounts.All(amount =>
                TransactionMatchRules.Relative(median, Math.Abs(amount - median)) <= SpendReviewRules.AmountStabilityRatio);
        }

        return SpendReviewRules.AmountsAreStable(amounts);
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

    private static bool DistinctiveTokensOverlap(string? label, BankTransaction txn)
    {
        var tokens = TransactionMatchRules.Tokenize(label)
            .Where(token => !IncomeKeywordStopWords.Contains(token))
            .ToList();
        if (tokens.Count == 0)
            return false;

        var posted = TransactionMatchRules.Tokenize((txn.Name ?? "") + " " + (txn.MerchantName ?? ""));
        return tokens.Any(token => posted.Contains(token, StringComparer.Ordinal));
    }

    private static bool MatchesTransferKeyword(string? haystack)
    {
        if (string.IsNullOrWhiteSpace(haystack))
            return false;
        foreach (var pattern in TransferSignalPatterns)
        {
            if (pattern.IsMatch(haystack))
                return true;
        }
        return false;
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
