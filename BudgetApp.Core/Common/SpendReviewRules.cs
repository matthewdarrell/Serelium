using System.Text.RegularExpressions;
using BudgetApp.Core.Entities;

namespace BudgetApp.Core.Common;

/// <summary>
/// Pure spend-review rules: exclusions, merchant keys, cadence, coverage, and drift.
/// Orchestration lives in the application service.
/// </summary>
public static class SpendReviewRules
{
    public const int DefaultLookbackDays = 90;
    public const int MinLookbackDays = 30;
    public const int MaxLookbackDays = 365;
    public const decimal DefaultUnbudgetedCategoryMinMonthly = 100m;
    public const decimal DefaultDriftMinPercent = 15m;
    public const decimal DefaultDriftMinMonthlyAmount = 15m;
    public const decimal AmountStabilityRatio = 0.25m;
    public const int MaxReasonLength = 500;
    public const int MaxTargetKeyLength = 200;

    private static readonly Regex NonKey = new(@"[^a-z0-9]+", RegexOptions.Compiled);

    private static readonly string[] TransferNeedles =
    [
        "transfer", "xfer", "internal transfer", "online banking transfer",
        "acct transfer", "account transfer"
    ];

    private static readonly string[] CardPaymentNeedles =
    [
        "credit card payment", "card payment", "cc payment", "autopay payment",
        "payment thank you", "thank you payment", "cardmember payment",
        "crd autopay", "credit crd", "epayment", "e-payment", "card pymt"
    ];

    public sealed record Cadence(string Frequency, int FrequencyInterval, int MedianGapDays);

    public static bool IsLookbackValid(int lookbackDays) =>
        lookbackDays is >= MinLookbackDays and <= MaxLookbackDays;

    public static decimal MonthlyEquivalent(decimal totalSpend, int lookbackDays)
    {
        if (lookbackDays <= 0)
            return 0m;
        return TransactionMatchRules.RoundMoney(totalSpend * RecurrenceCalculator.DaysPerMonth / lookbackDays);
    }

    public static string MerchantKey(string? merchantName, string? transactionName)
    {
        var raw = TransactionMatchRules.DescriptorFragment(merchantName, transactionName)
            ?? transactionName
            ?? merchantName
            ?? "";
        return NormalizeKey(raw);
    }

    public static string CategoryKey(string? categoryPrimary, string? categoryDetailed)
    {
        if (!string.IsNullOrWhiteSpace(categoryDetailed))
            return NormalizeKey(categoryDetailed);
        if (!string.IsNullOrWhiteSpace(categoryPrimary))
            return NormalizeKey(categoryPrimary);
        return "uncategorized";
    }

    public static string CategoryLabel(string? categoryPrimary, string? categoryDetailed)
    {
        if (!string.IsNullOrWhiteSpace(categoryDetailed))
            return Humanize(categoryDetailed);
        if (!string.IsNullOrWhiteSpace(categoryPrimary))
            return Humanize(categoryPrimary);
        return "Uncategorized";
    }

    public static string NormalizeKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "";
        var collapsed = NonKey.Replace(value.Trim().ToLowerInvariant(), " ").Trim();
        collapsed = Regex.Replace(collapsed, @"\s+", " ");
        if (collapsed.Length > MaxTargetKeyLength)
            collapsed = collapsed[..MaxTargetKeyLength].Trim();
        return collapsed;
    }

    public static string DriftKey(int expenseId) => expenseId.ToString();

    /// <summary>Money in: income, refunds, and credits. App sign is negative = outflow.</summary>
    public static bool IsIncomeRefundOrCredit(decimal amount, string? categoryPrimary, string? categoryDetailed, string? name, string? merchantName)
    {
        if (amount >= 0m)
            return true;
        return ContainsAny(categoryPrimary, "income", "refund")
            || ContainsAny(categoryDetailed, "income", "refund")
            || ContainsAny(name, "refund", "reversal")
            || ContainsAny(merchantName, "refund");
    }

    public static bool IsInternalTransfer(string? categoryPrimary, string? categoryDetailed, string? name, string? merchantName)
    {
        if (ContainsAny(categoryPrimary, "transfer") || ContainsAny(categoryDetailed, "transfer"))
            return true;
        return ContainsNeedle(name, TransferNeedles) || ContainsNeedle(merchantName, TransferNeedles);
    }

    public static bool IsCreditCardPayment(
        decimal amount,
        string? categoryPrimary,
        string? categoryDetailed,
        string? name,
        string? merchantName,
        bool postedOnCreditCard)
    {
        if (postedOnCreditCard && amount > 0m)
            return true;

        if (ContainsAny(categoryPrimary, "credit_card_payment", "credit card payment")
            || ContainsAny(categoryDetailed, "credit_card_payment", "credit card payment", "loan_payments_credit_card"))
            return true;

        if (ContainsAny(categoryPrimary, "loan_payments") && ContainsNeedle(name, CardPaymentNeedles))
            return true;

        return ContainsNeedle(name, CardPaymentNeedles) || ContainsNeedle(merchantName, CardPaymentNeedles);
    }

    public static bool IsExcludedOutflow(
        BankTransaction txn,
        bool postedOnCreditCard)
    {
        if (txn.Pending)
            return true;
        if (IsIncomeRefundOrCredit(txn.Amount, txn.CategoryPrimary, txn.CategoryDetailed, txn.Name, txn.MerchantName))
            return true;
        if (IsInternalTransfer(txn.CategoryPrimary, txn.CategoryDetailed, txn.Name, txn.MerchantName))
            return true;
        if (IsCreditCardPayment(txn.Amount, txn.CategoryPrimary, txn.CategoryDetailed, txn.Name, txn.MerchantName, postedOnCreditCard))
            return true;
        return txn.Amount >= 0m;
    }

    public static bool CoversExpense(Expense expense, BankTransaction txn)
    {
        if (!expense.IsActive)
            return false;
        if (expense.PaymentAccountId is int pay && txn.AccountId is int acct && pay != acct)
            return false;

        var alias = TransactionMatchRules.HasAliasHit(expense.MatchAlias, txn.Name, txn.MerchantName);
        var policy = AmountPolicies.Canonical(expense.AmountPolicy) ?? AmountPolicies.Unset;
        if (policy == AmountPolicies.Estimate)
            return alias;

        var score = TransactionMatchRules.ScoreName(expense.Name, txn.Name, txn.MerchantName);
        return alias || score >= TransactionMatchRules.NameSignalThreshold;
    }

    public static Cadence? DetectCadence(IReadOnlyList<DateOnly> dates)
    {
        var ordered = dates.Distinct().OrderBy(d => d).ToList();
        if (ordered.Count < 2)
            return null;

        var gaps = new List<int>();
        for (var i = 1; i < ordered.Count; i++)
            gaps.Add(ordered[i].DayNumber - ordered[i - 1].DayNumber);
        gaps.Sort();
        var median = gaps[gaps.Count / 2];

        var hit = ClassifyGap(median);
        if (hit == null)
            return null;

        var inBand = gaps.Count(g => ClassifyGap(g)?.Frequency == hit.Value.Frequency
            && ClassifyGap(g)?.FrequencyInterval == hit.Value.FrequencyInterval);
        if (inBand * 2 < gaps.Count)
            return null;

        var minCount = hit.Value.Frequency is "Weekly" or "Biweekly" ? 3 : 2;
        if (ordered.Count < minCount)
            return null;

        return new Cadence(hit.Value.Frequency, hit.Value.FrequencyInterval, median);
    }

    public static bool AmountsAreStable(IReadOnlyList<decimal> charges)
    {
        if (charges.Count == 0)
            return false;
        var ordered = charges.OrderBy(c => c).ToList();
        var median = ordered[ordered.Count / 2];
        if (median <= 0m)
            return false;
        var stable = charges.Count(c => TransactionMatchRules.Relative(median, Math.Abs(c - median)) <= AmountStabilityRatio);
        return stable * 2 >= charges.Count;
    }

    public static decimal Median(IReadOnlyList<decimal> values)
    {
        if (values.Count == 0)
            return 0m;
        var ordered = values.OrderBy(v => v).ToList();
        return TransactionMatchRules.RoundMoney(ordered[ordered.Count / 2]);
    }

    public static bool IsMaterialDrift(
        decimal budgetedMonthly,
        decimal actualMonthly,
        decimal minPercent,
        decimal minMonthlyAmount)
    {
        var variance = Math.Abs(actualMonthly - budgetedMonthly);
        if (variance < minMonthlyAmount)
            return false;
        if (budgetedMonthly <= 0m)
            return actualMonthly >= minMonthlyAmount;
        var percent = variance / budgetedMonthly * 100m;
        return percent >= minPercent;
    }

    public static string DriftDirection(decimal budgetedMonthly, decimal actualMonthly) =>
        actualMonthly >= budgetedMonthly ? SpendReviewDirections.OverBudget : SpendReviewDirections.UnderBudget;

    public static decimal VariancePercent(decimal budgetedMonthly, decimal actualMonthly)
    {
        if (budgetedMonthly <= 0m)
            return actualMonthly == 0m ? 0m : 100m;
        return TransactionMatchRules.RoundMoney(Math.Abs(actualMonthly - budgetedMonthly) / budgetedMonthly * 100m);
    }

    public static bool IsDismissalActive(SpendReviewDismissal dismissal, DateTime utcNow) =>
        dismissal.SnoozeUntil == null || dismissal.SnoozeUntil > utcNow;

    public static bool IsDismissalExpired(SpendReviewDismissal dismissal, DateTime utcNow) =>
        dismissal.SnoozeUntil != null && dismissal.SnoozeUntil <= utcNow;

    private static (string Frequency, int FrequencyInterval)? ClassifyGap(int days) => days switch
    {
        >= 6 and <= 8 => ("Weekly", 1),
        >= 13 and <= 16 => ("Biweekly", 1),
        >= 20 and <= 22 => ("Weekly", 3),
        >= 26 and <= 35 => ("Monthly", 1),
        >= 55 and <= 70 => ("Monthly", 2),
        >= 80 and <= 100 => ("Quarterly", 1),
        >= 170 and <= 200 => ("Semiannually", 1),
        >= 350 and <= 380 => ("Yearly", 1),
        _ => null
    };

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

    private static bool ContainsNeedle(string? haystack, string[] needles) =>
        ContainsAny(haystack, needles);

    private static string Humanize(string value)
    {
        var text = value.Replace('_', ' ').Trim();
        if (text.Length == 0)
            return "Uncategorized";
        return char.ToUpperInvariant(text[0]) + text[1..].ToLowerInvariant();
    }
}
