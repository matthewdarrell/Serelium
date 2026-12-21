using System.Text.RegularExpressions;
using BudgetApp.Core.Entities;

namespace BudgetApp.Core.Common;

/// <summary>
/// Pure spend-review rules: exclusions, merchant keys, cadence, coverage, assignment, and drift.
/// Orchestration lives in the application service.
/// </summary>
public static class SpendReviewRules
{
    public const int DefaultLookbackDays = ReviewWindowRules.DefaultDays;
    public const int MinLookbackDays = ReviewWindowRules.MinDays;
    public const int MaxLookbackDays = ReviewWindowRules.MaxDays;
    public const decimal DefaultUnbudgetedCategoryMinMonthly = 100m;
    public const decimal DefaultDriftMinPercent = 15m;
    public const decimal DefaultDriftMinMonthlyAmount = 15m;
    public const decimal AmountStabilityRatio = 0.25m;
    public const int MaxReasonLength = 500;
    public const int MaxTargetKeyLength = 200;
    public const int BurstCollapseDays = 4;
    public const decimal GapConsistencyRatio = 0.40m;
    public const decimal CategoryCoverageShare = 0.50m;
    public const int CategoryCoverageMinTransactions = 2;
    public const int PassThroughWindowDays = 3;

    private static readonly HashSet<string> CategoryStopWords = new(StringComparer.Ordinal)
    {
        "and", "the", "for", "of"
    };

    private const string UncategorizedKey = "uncategorized";

    private static readonly HashSet<string> PassThroughStopWords = new(StringComparer.Ordinal)
    {
        "payment", "card", "purchase", "debit", "credit", "online", "pos", "store",
        "the", "and", "for", "inc", "llc", "com", "www"
    };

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
        return UncategorizedKey;
    }

    public static string CategoryLabel(string? categoryPrimary, string? categoryDetailed)
    {
        if (!string.IsNullOrWhiteSpace(categoryDetailed))
            return Humanize(categoryDetailed);
        if (!string.IsNullOrWhiteSpace(categoryPrimary))
            return Humanize(categoryPrimary);
        return "Uncategorized";
    }

    /// <summary>
    /// Case-insensitive drill-down: the query hits the humanized label, the raw
    /// Plaid primary or detailed value, or the normalized category key.
    /// </summary>
    public static bool MatchesCategoryFilter(string? categoryPrimary, string? categoryDetailed, string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return true;

        var needle = query.Trim();
        var label = CategoryLabel(categoryPrimary, categoryDetailed);
        if (ContainsIgnoreCase(label, needle)
            || ContainsIgnoreCase(categoryDetailed, needle)
            || ContainsIgnoreCase(categoryPrimary, needle))
            return true;

        var queryKey = FoldPlural(NormalizeKey(needle));
        if (queryKey.Length == 0)
            return false;

        return KeyContains(FoldPlural(CategoryKey(categoryPrimary, categoryDetailed)), queryKey)
            || KeyContains(FoldPlural(NormalizeKey(label)), queryKey)
            || KeyContains(FoldPlural(NormalizeKey(categoryDetailed)), queryKey)
            || KeyContains(FoldPlural(NormalizeKey(categoryPrimary)), queryKey);
    }

    /// <summary>Case-insensitive substring on merchant name or the raw transaction name.</summary>
    public static bool MatchesMerchantFilter(string? merchantName, string? transactionName, string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return true;

        var needle = query.Trim();
        return ContainsIgnoreCase(merchantName, needle) || ContainsIgnoreCase(transactionName, needle);
    }

    public static decimal OutflowSpend(decimal amount) =>
        amount < 0m ? TransactionMatchRules.Charge(amount) : 0m;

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
        return MatchesTransferNeedle(name) || MatchesTransferNeedle(merchantName);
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

    public static bool HasEnded(Expense expense, DateOnly asOf) =>
        HasEnded(expense.EndDate, asOf);

    public static bool HasEnded(DateTime? endDate, DateOnly asOf)
    {
        if (endDate is not DateTime end)
            return false;
        return DateOnly.FromDateTime(end) < asOf;
    }

    public static bool IsCurrent(Expense expense, DateOnly asOf) =>
        expense.IsActive && !HasEnded(expense, asOf);

    public static bool IsCurrent(Income income, DateOnly asOf) =>
        income.IsActive && !HasEnded(income.EndDate, asOf);

    public static bool IsCurrent(Transfer transfer, DateOnly asOf) =>
        transfer.IsActive && !HasEnded(transfer.EndDate, asOf);

    public static bool ExpectedInWindow(
        DateTime startDate,
        DateTime? endDate,
        string? frequency,
        int? interval,
        DateOnly windowStart,
        DateOnly windowEnd)
    {
        var start = DateTime.SpecifyKind(windowStart.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
        var end = DateTime.SpecifyKind(windowEnd.ToDateTime(TimeOnly.MaxValue), DateTimeKind.Utc);
        return RecurrenceCalculator.OccurrenceDates(startDate, endDate, frequency, interval, start, end).Count > 0;
    }

    public static bool CadenceExceedsLookback(string? frequency, int? interval, int lookbackDays)
    {
        if (string.IsNullOrWhiteSpace(frequency))
            return true;
        return RecurrenceCalculator.PeriodDays(frequency, interval) > lookbackDays;
    }

    public static bool AmountClose(decimal expected, decimal charge)
    {
        if (expected <= 0m)
            return false;
        var abs = Math.Abs(charge - expected);
        if (abs <= TransactionMatchRules.ExactTolerance)
            return true;
        return TransactionMatchRules.Relative(expected, abs) <= TransactionMatchRules.NearProposalRatio;
    }

    public static bool CoversExpense(Expense expense, BankTransaction txn, DateOnly? asOf = null)
        => CoverageScore(expense, txn, asOf) > 0m;

    /// <summary>
    /// Category-audit coverage. An expense belongs on coveredBy only when its name,
    /// description, or alias matches the category itself, or when it covers a
    /// meaningful share of that category's charges. One unrelated merchant is not enough.
    /// </summary>
    public static bool CoversCategory(
        Expense expense,
        IReadOnlyList<BankTransaction> rows,
        string? categoryPrimary,
        string? categoryDetailed,
        DateOnly asOf)
    {
        if (rows.Count == 0 || !IsCurrent(expense, asOf))
            return false;
        if (ExpenseMatchesCategory(expense, categoryPrimary, categoryDetailed))
            return true;

        var covered = rows.Where(txn => CoversCategoryCharge(expense, txn, asOf)).ToList();
        if (covered.Count == 0)
            return false;

        if (rows.Count > 1 && covered.Count < CategoryCoverageMinTransactions)
            return false;

        var txnShare = (decimal)covered.Count / rows.Count;
        var spend = rows.Sum(txn => OutflowSpend(txn.Amount));
        var coveredSpend = covered.Sum(txn => OutflowSpend(txn.Amount));
        var spendShare = spend <= 0m ? 0m : coveredSpend / spend;
        return txnShare >= CategoryCoverageShare || spendShare >= CategoryCoverageShare;
    }

    /// <summary>
    /// Category-audit charge coverage. Amount alone is never enough. A Fixed or
    /// Unset bill needs a full name-token match, or an alias/merchant/partial
    /// name signal together with the occurrence amount. An Estimate also
    /// matches by merchant or bank category.
    /// </summary>
    public static bool CoversCategoryCharge(Expense expense, BankTransaction txn, DateOnly? asOf = null)
    {
        if (!expense.IsActive)
            return false;
        if (asOf is DateOnly day && HasEnded(expense, day))
            return false;

        var alias = TransactionMatchRules.HasAliasHit(expense.MatchAlias, txn.Name, txn.MerchantName);
        var nameScore = Math.Max(
            TransactionMatchRules.ScoreName(expense.Name, txn.Name, txn.MerchantName),
            TransactionMatchRules.ScoreName(expense.Description, txn.Name, txn.MerchantName));
        var charge = TransactionMatchRules.Charge(txn.Amount);
        var amountClose = AmountClose(expense.Amount, charge);
        var policy = AmountPolicies.Canonical(expense.AmountPolicy) ?? AmountPolicies.Unset;
        var merchantHit = LabelHitsMerchant(expense.Name, txn) || LabelHitsMerchant(expense.Description, txn);
        var aliasMerchantHit = AliasHitsMerchant(expense.MatchAlias, txn);

        if (policy == AmountPolicies.Estimate)
        {
            if (alias || nameScore >= 1.0m)
                return true;
            return EstimateCategoryHit(expense, txn) || EstimateMerchantHit(expense, txn);
        }

        // Fixed/Unset: amount alone is never enough. A full name match still
        // covers. Alias, merchant, and partial name matches also need the
        // occurrence amount so a broad "Tesla" alias cannot steal Supercharger
        // charges onto a lease, while Tesla Finance lease payments still cover.
        if (nameScore >= 1.0m)
            return true;
        if ((alias || merchantHit || aliasMerchantHit) && amountClose)
            return true;
        return DistinctiveNameTokenHit(expense, txn) && amountClose;
    }

    public static bool ExpenseMatchesCategory(Expense expense, string? categoryPrimary, string? categoryDetailed) =>
        LabelMatchesCategory(expense.Name, categoryPrimary, categoryDetailed)
        || LabelMatchesCategory(expense.Description, categoryPrimary, categoryDetailed)
        || AliasMatchesCategory(expense.MatchAlias, categoryPrimary, categoryDetailed);

    /// <summary>
    /// How strongly an expense covers a charge. 0 means no coverage.
    /// Fixed/Unset bills require a name or alias signal and an amount near the budgeted occurrence.
    /// Estimate bills match alias, name, description, merchant, or bank category.
    /// </summary>
    public static decimal CoverageScore(Expense expense, BankTransaction txn, DateOnly? asOf = null)
    {
        if (!expense.IsActive)
            return 0m;
        if (asOf is DateOnly day && HasEnded(expense, day))
            return 0m;

        var alias = TransactionMatchRules.HasAliasHit(expense.MatchAlias, txn.Name, txn.MerchantName);
        var nameScore = Math.Max(
            TransactionMatchRules.ScoreName(expense.Name, txn.Name, txn.MerchantName),
            TransactionMatchRules.ScoreName(expense.Description, txn.Name, txn.MerchantName));
        var nameHit = alias || nameScore >= TransactionMatchRules.NameSignalThreshold;
        var charge = TransactionMatchRules.Charge(txn.Amount);
        var amountClose = AmountClose(expense.Amount, charge);
        var accountMatch = expense.PaymentAccountId is not int pay
            || txn.AccountId is not int acct
            || pay == acct;
        var policy = AmountPolicies.Canonical(expense.AmountPolicy) ?? AmountPolicies.Unset;

        if (policy == AmountPolicies.Estimate)
        {
            var categoryHit = EstimateCategoryHit(expense, txn);
            var merchantHit = EstimateMerchantHit(expense, txn);
            // Partial token overlap is not enough: "Fast Food" must not cover "Whole Foods".
            var estimateNameHit = alias || nameScore >= 1.0m;
            if (!estimateNameHit && !categoryHit && !merchantHit)
                return 0m;

            var estimateScore = 1m;
            if (alias) estimateScore += 4m;
            if (estimateNameHit) estimateScore += 2m + nameScore;
            if (merchantHit) estimateScore += 2m;
            if (categoryHit) estimateScore += 1.5m;
            if (accountMatch) estimateScore += 1m;
            return estimateScore;
        }

        // Cross-account coverage is allowed when the name/alias and amount clearly match,
        // so a rent charge on a card still counts against the checking-account expense.
        if (!nameHit || !amountClose)
            return 0m;

        var score = 2m + nameScore;
        if (alias) score += 4m;
        if (accountMatch) score += 2m;
        var relative = expense.Amount <= 0m
            ? 1m
            : TransactionMatchRules.Relative(expense.Amount, Math.Abs(charge - expense.Amount));
        score += 3m * (1m - Math.Min(relative, 1m));
        return score;
    }

    /// <summary>
    /// The other leg of one bill paid through an intermediary (e.g. rent charged on
    /// a Bilt card and funded from checking): a charge on a different account within
    /// ±3 days whose amount equals both the covered charge and the budgeted Fixed or
    /// Unset amount (2%), and that shares the covered charge's Plaid category or a
    /// distinctive merchant token (so unrelated small charges with near-equal amounts
    /// do not pair). Estimate expenses never claim a second leg.
    /// </summary>
    public static bool IsPassThroughLeg(BankTransaction charge, BankTransaction covered, Expense expense)
    {
        if (charge.Id == covered.Id || charge.Amount >= 0m || covered.Amount >= 0m)
            return false;
        if (charge.AccountId is not int chargeAccount
            || covered.AccountId is not int coveredAccount
            || chargeAccount == coveredAccount)
            return false;
        var policy = AmountPolicies.Canonical(expense.AmountPolicy) ?? AmountPolicies.Unset;
        if (policy == AmountPolicies.Estimate)
            return false;
        if (Math.Abs(charge.PostedDate.DayNumber - covered.PostedDate.DayNumber) > PassThroughWindowDays)
            return false;
        if (!IncomeTransferReviewRules.AmountsPair(covered.Amount, charge.Amount)
            || !IncomeTransferReviewRules.AmountsPair(expense.Amount, charge.Amount))
            return false;
        return SharesPlaidCategory(charge, covered) || SharesMerchantToken(charge, covered);
    }

    private static bool SharesPlaidCategory(BankTransaction a, BankTransaction b)
    {
        var key = CategoryKey(a.CategoryPrimary, a.CategoryDetailed);
        return key != UncategorizedKey
            && key == CategoryKey(b.CategoryPrimary, b.CategoryDetailed);
    }

    private static bool SharesMerchantToken(BankTransaction a, BankTransaction b)
    {
        var left = DistinctiveTokens(a);
        return left.Count > 0 && DistinctiveTokens(b).Any(left.Contains);
    }

    private static HashSet<string> DistinctiveTokens(BankTransaction txn) =>
        NormalizeKey((txn.MerchantName ?? "") + " " + (txn.Name ?? ""))
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(token => token.Length >= 3
                && !PassThroughStopWords.Contains(token)
                && !token.All(char.IsDigit))
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Assign each eligible charge to at most one expense. Database matches win first;
    /// remaining charges go to the highest coverage score.
    /// </summary>
    public static Dictionary<int, List<BankTransaction>> AssignExclusive(
        IReadOnlyList<Expense> expenses,
        IReadOnlyList<BankTransaction> eligible,
        IReadOnlyDictionary<int, HashSet<int>> matchesByExpense,
        IReadOnlyDictionary<int, BankTransaction> txnById,
        DateOnly asOf)
    {
        var live = expenses.Where(e => IsCurrent(e, asOf)).ToList();
        var assigned = live.ToDictionary(e => e.Id, _ => new List<BankTransaction>());
        var taken = new HashSet<int>();

        foreach (var expense in live)
        {
            if (!matchesByExpense.TryGetValue(expense.Id, out var ids))
                continue;
            foreach (var id in ids)
            {
                if (!txnById.TryGetValue(id, out var txn) || txn.Amount >= 0m)
                    continue;
                if (!taken.Add(txn.Id))
                    continue;
                assigned[expense.Id].Add(txn);
            }
        }

        var candidates = new List<(BankTransaction Txn, Expense Expense, decimal Score, decimal AmountDelta)>();
        foreach (var txn in eligible)
        {
            if (taken.Contains(txn.Id))
                continue;
            foreach (var expense in live)
            {
                var score = CoverageScore(expense, txn, asOf);
                if (score <= 0m)
                    continue;
                var delta = Math.Abs(TransactionMatchRules.Charge(txn.Amount) - expense.Amount);
                candidates.Add((txn, expense, score, delta));
            }
        }

        foreach (var candidate in candidates
            .OrderByDescending(c => c.Score)
            .ThenBy(c => c.AmountDelta)
            .ThenBy(c => c.Expense.Id)
            .ThenBy(c => c.Txn.Id))
        {
            if (!taken.Add(candidate.Txn.Id))
                continue;
            assigned[candidate.Expense.Id].Add(candidate.Txn);
        }

        return assigned;
    }

    public static List<DateOnly> CollapseBursts(IReadOnlyList<DateOnly> dates, int burstDays = BurstCollapseDays)
    {
        var ordered = dates.Distinct().OrderBy(d => d).ToList();
        var cycles = new List<DateOnly>();
        foreach (var date in ordered)
        {
            if (cycles.Count == 0 || date.DayNumber - cycles[^1].DayNumber > burstDays)
                cycles.Add(date);
        }
        return cycles;
    }

    public static Cadence? DetectCadence(IReadOnlyList<DateOnly> dates, int? minOccurrences = null)
    {
        var ordered = CollapseBursts(dates);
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

        if (gaps.Any(g =>
        {
            var classified = ClassifyGap(g);
            return classified?.Frequency != hit.Value.Frequency
                || classified?.FrequencyInterval != hit.Value.FrequencyInterval;
        }))
            return null;

        if (median > 0 && gaps.Any(g => Math.Abs(g - median) / (decimal)median > GapConsistencyRatio))
            return null;

        var minCount = minOccurrences ?? (hit.Value.Frequency is "Weekly" or "Biweekly" or "Monthly" ? 3 : 2);
        if (ordered.Count < minCount)
            return null;

        var span = ordered[^1].DayNumber - ordered[0].DayNumber;
        if (span < median)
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

    /// <summary>
    /// Observed per-occurrence amount in the expense's own cadence.
    /// Long cadences and Fixed bills use the typical charge. Short-cadence Estimates
    /// scale the window total onto one period of the expense.
    /// </summary>
    public static decimal ObservedOccurrenceAmount(
        Expense expense,
        IReadOnlyList<decimal> charges,
        decimal windowTotal,
        int lookbackDays)
    {
        var policy = AmountPolicies.Canonical(expense.AmountPolicy) ?? AmountPolicies.Unset;
        var longCadence = CadenceExceedsLookback(expense.Frequency, expense.FrequencyInterval, lookbackDays);
        if (policy != AmountPolicies.Estimate || longCadence)
            return Median(charges);

        var period = RecurrenceCalculator.PeriodDays(expense.Frequency, expense.FrequencyInterval);
        if (lookbackDays <= 0 || period <= 0m)
            return 0m;
        return TransactionMatchRules.RoundMoney(windowTotal * period / lookbackDays);
    }

    public static decimal OccurrenceAmountFromMonthly(decimal monthly, string? frequency, int? interval) =>
        TransactionMatchRules.RoundMoney(RecurrenceCalculator.AmountFromMonthly(monthly, frequency, interval));

    private static bool EstimateCategoryHit(Expense expense, BankTransaction txn) =>
        LabelHitsCategory(expense.Name, txn) || LabelHitsCategory(expense.Description, txn);

    private static bool EstimateMerchantHit(Expense expense, BankTransaction txn) =>
        LabelHitsMerchant(expense.Name, txn) || LabelHitsMerchant(expense.Description, txn);

    private static bool LabelHitsCategory(string? label, BankTransaction txn) =>
        LabelMatchesCategory(label, txn.CategoryPrimary, txn.CategoryDetailed);

    private static bool LabelMatchesCategory(string? label, string? categoryPrimary, string? categoryDetailed)
    {
        var key = FoldPlural(NormalizeKey(label));
        if (!IsCategoryNeedle(key))
            return false;
        return CategoryNeedles(categoryPrimary, categoryDetailed).Any(category =>
            category == key || KeyContains(category, key));
    }

    private static bool AliasMatchesCategory(string? matchAlias, string? categoryPrimary, string? categoryDetailed)
    {
        if (string.IsNullOrWhiteSpace(matchAlias))
            return false;
        foreach (var raw in matchAlias.Split('|'))
        {
            if (LabelMatchesCategory(raw, categoryPrimary, categoryDetailed))
                return true;
        }
        return false;
    }

    private static IEnumerable<string> CategoryNeedles(string? categoryPrimary, string? categoryDetailed)
    {
        yield return FoldPlural(CategoryKey(categoryPrimary, categoryDetailed));
        yield return FoldPlural(NormalizeKey(CategoryLabel(categoryPrimary, categoryDetailed)));
        yield return FoldPlural(NormalizeKey(categoryDetailed));
        yield return FoldPlural(NormalizeKey(categoryPrimary));
    }

    private static bool IsCategoryNeedle(string key)
    {
        if (key.Length < 3 || CategoryStopWords.Contains(key))
            return false;
        return true;
    }

    private static bool DistinctiveNameTokenHit(Expense expense, BankTransaction txn)
    {
        var haystack = TransactionMatchRules.Tokenize((txn.Name ?? "") + " " + (txn.MerchantName ?? ""));
        if (haystack.Count == 0)
            return false;
        var tokens = TransactionMatchRules.Tokenize(expense.Name)
            .Concat(TransactionMatchRules.Tokenize(expense.Description))
            .Where(token => token.Length >= 4)
            .ToHashSet(StringComparer.Ordinal);
        return haystack.Any(tokens.Contains);
    }

    private static bool AliasHitsMerchant(string? matchAlias, BankTransaction txn)
    {
        if (string.IsNullOrWhiteSpace(matchAlias))
            return false;
        foreach (var raw in matchAlias.Split('|'))
        {
            if (LabelHitsMerchant(raw, txn))
                return true;
        }
        return false;
    }

    private static bool LabelHitsMerchant(string? label, BankTransaction txn)
    {
        var key = FoldPlural(NormalizeKey(label));
        if (key.Length < 3)
            return false;
        var merchant = FoldPlural(MerchantKey(txn.MerchantName, txn.Name));
        var name = FoldPlural(NormalizeKey(txn.Name));
        return merchant == key
            || KeyContains(merchant, key)
            || KeyContains(name, key)
            || (merchant.Length >= 3 && KeyContains(key, merchant));
    }

    private static bool KeyContains(string haystack, string needle)
    {
        if (string.IsNullOrWhiteSpace(haystack) || string.IsNullOrWhiteSpace(needle))
            return false;
        if (haystack == needle)
            return true;
        return (" " + haystack + " ").Contains(" " + needle + " ", StringComparison.Ordinal);
    }

    private static string FoldPlural(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return "";
        var parts = key.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length > 3 && parts[i].EndsWith('s') && !parts[i].EndsWith("ss"))
                parts[i] = parts[i][..^1];
        }
        return string.Join(' ', parts);
    }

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

    private static bool ContainsIgnoreCase(string? haystack, string needle) =>
        !string.IsNullOrWhiteSpace(haystack)
        && haystack.Contains(needle, StringComparison.OrdinalIgnoreCase);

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

    private static readonly Regex[] TransferNeedlePatterns = TransferNeedles
        .Select(needle => new Regex(
            $@"\b{Regex.Escape(needle)}\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled))
        .ToArray();

    private static bool MatchesTransferNeedle(string? haystack)
    {
        if (string.IsNullOrWhiteSpace(haystack))
            return false;
        foreach (var pattern in TransferNeedlePatterns)
        {
            if (pattern.IsMatch(haystack))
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
