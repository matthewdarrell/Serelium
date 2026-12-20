using BudgetApp.Application.DTOs;
using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

/// <summary>
/// 90-day (configurable) spend review over posted bank transactions.
/// Real budget only: bank rows are not plan-scoped.
/// </summary>
public class SpendReviewService : ISpendReviewService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IWorkspaceContext _workspace;
    private readonly IPlanContextService _planContext;

    public SpendReviewService(
        IUnitOfWork unitOfWork,
        IWorkspaceContext workspace,
        IPlanContextService planContext)
    {
        _unitOfWork = unitOfWork;
        _workspace = workspace;
        _planContext = planContext;
    }

    public async Task<SpendReviewResult> ReviewAsync(SpendReviewQuery query)
    {
        EnsureRealBudget();
        ValidateQuery(query);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var windowStart = today.AddDays(-query.LookbackDays);
        var now = DateTime.UtcNow;

        var accounts = (await _unitOfWork.Accounts.GetAllAsync()).ToList();
        var cardIds = accounts.OfType<CreditCardAccount>().Select(a => a.Id).ToHashSet();
        var accountNames = accounts.ToDictionary(a => a.Id, a => a.Name);
        var categories = (await _unitOfWork.Categories.GetAllAsync()).Where(c => c.IsActive).ToList();

        var expenses = (await _unitOfWork.Expenses.GetAllAsync())
            .Where(e => e.IsActive && e.BudgetPlanId == null)
            .ToList();

        var matches = (await _unitOfWork.TransactionMatches.GetAllAsync())
            .Where(m => MatchStatuses.IsActive(m.Status))
            .ToList();
        var matchedTxnIds = matches.Select(m => m.BankTransactionId).ToHashSet();
        var matchesByExpense = matches
            .Where(m => m.ItemType == "Expense")
            .GroupBy(m => m.ItemId)
            .ToDictionary(g => g.Key, g => g.Select(m => m.BankTransactionId).ToHashSet());

        var transactions = (await _unitOfWork.BankTransactions.GetAllAsync())
            .Where(t => !t.Pending && t.PostedDate >= windowStart && t.PostedDate <= today)
            .ToList();
        var txnById = transactions.ToDictionary(t => t.Id);

        var dismissals = (await _unitOfWork.SpendReviewDismissals.GetAllAsync()).ToList();

        var eligible = transactions
            .Where(t => !SpendReviewRules.IsExcludedOutflow(t, t.AccountId is int id && cardIds.Contains(id)))
            .ToList();

        var uncovered = eligible
            .Where(t => !matchedTxnIds.Contains(t.Id) && !expenses.Any(e => SpendReviewRules.CoversExpense(e, t)))
            .ToList();

        var missing = DetectMissingRecurring(uncovered, categories, accountNames);
        var clusteredIds = missing.SelectMany(f => f.TransactionIds).ToHashSet();
        var remaining = uncovered.Where(t => !clusteredIds.Contains(t.Id)).ToList();
        var unbudgeted = DetectUnbudgetedCategories(remaining, query, categories, accountNames);
        var drift = DetectDrift(expenses, eligible, txnById, matchesByExpense, query);

        var suppressed = 0;
        missing = FilterDismissed(missing, f => (SpendReviewKinds.Merchant, f.Finding.MerchantKey), dismissals, now, query.IncludeDismissed, ref suppressed);
        unbudgeted = FilterDismissed(unbudgeted, f => (SpendReviewKinds.Category, f.Finding.CategoryKey), dismissals, now, query.IncludeDismissed, ref suppressed);
        drift = FilterDismissed(drift, f => (SpendReviewKinds.Drift, SpendReviewRules.DriftKey(f.Finding.ExpenseId)), dismissals, now, query.IncludeDismissed, ref suppressed);

        return new SpendReviewResult
        {
            WindowStart = windowStart,
            WindowEnd = today,
            LookbackDays = query.LookbackDays,
            UnbudgetedCategoryMinMonthly = query.UnbudgetedCategoryMinMonthly,
            DriftMinPercent = query.DriftMinPercent,
            DriftMinMonthlyAmount = query.DriftMinMonthlyAmount,
            IncludeDismissed = query.IncludeDismissed,
            MissingRecurring = missing.Select(m => m.Finding).ToList(),
            UnbudgetedCategories = unbudgeted.Select(m => m.Finding).ToList(),
            BudgetDrift = drift.Select(m => m.Finding).ToList(),
            MissingRecurringCount = missing.Count,
            UnbudgetedCategoryCount = unbudgeted.Count,
            BudgetDriftCount = drift.Count,
            FindingCount = missing.Count + unbudgeted.Count + drift.Count,
            SuppressedDismissalCount = suppressed
        };
    }

    public async Task<SpendReviewDismissalDto> UpsertDismissalAsync(SpendReviewDismissalDraft draft)
    {
        EnsureRealBudget();
        var workspaceId = RequireWorkspace();
        var kind = SpendReviewKinds.Canonical(draft.Kind)
            ?? throw new ArgumentException("Kind must be Merchant, Category, or Drift.");
        var targetKey = ResolveTargetKey(kind, draft);
        var reason = OptionalReason(draft.Reason);
        DateTime? until = null;
        if (draft.SnoozeUntil is DateTime raw)
        {
            until = raw.Kind == DateTimeKind.Unspecified
                ? DateTime.SpecifyKind(raw, DateTimeKind.Utc)
                : raw.ToUniversalTime();
        }

        if (until is DateTime snooze && snooze <= DateTime.UtcNow)
            throw new ArgumentException("snoozeUntil must be in the future, or omitted for a permanent dismiss.");

        int? expenseId = null;
        if (kind == SpendReviewKinds.Drift)
        {
            expenseId = draft.ExpenseId ?? (int.TryParse(targetKey, out var parsed) ? parsed : null);
            if (expenseId is not int id)
                throw new ArgumentException("Drift dismissals require expenseId.");
            var expense = await _unitOfWork.Expenses.GetByIdAsync(id);
            if (expense == null || expense.BudgetPlanId != null)
                throw new ArgumentException("Expense was not found in this workspace.");
            targetKey = SpendReviewRules.DriftKey(id);
        }

        var now = DateTime.UtcNow;
        var existing = await _unitOfWork.SpendReviewDismissals.FindByKindAndKeyAsync(kind, targetKey);
        if (existing != null)
        {
            existing.SnoozeUntil = until;
            existing.Reason = reason;
            existing.ExpenseId = expenseId;
            existing.UpdatedUtc = now;
            await _unitOfWork.SpendReviewDismissals.UpdateAsync(existing);
            await _unitOfWork.SaveChangesAsync();
            return ToDto(existing, now);
        }

        var row = new SpendReviewDismissal
        {
            WorkspaceId = workspaceId,
            Kind = kind,
            TargetKey = targetKey,
            ExpenseId = expenseId,
            SnoozeUntil = until,
            Reason = reason,
            CreatedUtc = now,
            UpdatedUtc = now
        };
        await _unitOfWork.SpendReviewDismissals.AddAsync(row);
        await _unitOfWork.SaveChangesAsync();
        return ToDto(row, now);
    }

    public async Task<IReadOnlyList<SpendReviewDismissalDto>> ListDismissalsAsync(bool includeExpired)
    {
        var now = DateTime.UtcNow;
        var rows = (await _unitOfWork.SpendReviewDismissals.GetAllAsync())
            .Where(row => includeExpired || !SpendReviewRules.IsDismissalExpired(row, now))
            .OrderByDescending(row => row.UpdatedUtc)
            .ThenByDescending(row => row.Id)
            .Select(row => ToDto(row, now))
            .ToList();
        return rows;
    }

    public async Task<bool> DeleteDismissalAsync(int id)
    {
        EnsureRealBudget();
        var row = await _unitOfWork.SpendReviewDismissals.GetByIdAsync(id);
        if (row == null)
            return false;
        await _unitOfWork.SpendReviewDismissals.DeleteAsync(row);
        await _unitOfWork.SaveChangesAsync();
        return true;
    }

    private List<MissingCluster> DetectMissingRecurring(
        List<BankTransaction> uncovered,
        List<Category> categories,
        Dictionary<int, string> accountNames)
    {
        var findings = new List<MissingCluster>();
        foreach (var group in uncovered.GroupBy(t => SpendReviewRules.MerchantKey(t.MerchantName, t.Name)))
        {
            if (string.IsNullOrWhiteSpace(group.Key))
                continue;

            var rows = group.OrderBy(t => t.PostedDate).ThenBy(t => t.Id).ToList();
            var charges = rows.Select(t => TransactionMatchRules.Charge(t.Amount)).ToList();
            if (!SpendReviewRules.AmountsAreStable(charges))
                continue;

            var cadence = SpendReviewRules.DetectCadence(rows.Select(t => t.PostedDate).ToList());
            if (cadence == null)
                continue;

            var typical = SpendReviewRules.Median(charges);
            var primary = rows
                .Where(t => t.AccountId != null)
                .GroupBy(t => t.AccountId!.Value)
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key)
                .Select(g => (int?)g.Key)
                .FirstOrDefault();
            var display = DisplayName(rows);
            var last = rows[^1];
            var categoryId = PickCategoryId(categories, last.CategoryPrimary, last.CategoryDetailed, cadence.Frequency);
            var alias = TransactionMatchRules.DescriptorFragment(last.MerchantName, last.Name);

            findings.Add(new MissingCluster(
                rows.Select(t => t.Id).ToHashSet(),
                new MissingRecurringFinding
                {
                    FindingKey = group.Key,
                    MerchantKey = group.Key,
                    DisplayName = display,
                    Cadence = CadenceLabel(cadence),
                    Frequency = cadence.Frequency,
                    FrequencyInterval = cadence.FrequencyInterval,
                    TypicalAmount = typical,
                    OccurrenceCount = rows.Count,
                    FirstSeen = rows[0].PostedDate,
                    LastSeen = last.PostedDate,
                    PrimaryAccountId = primary,
                    PrimaryAccountName = primary is int acct && accountNames.TryGetValue(acct, out var name) ? name : null,
                    CategoryPrimary = last.CategoryPrimary,
                    CategoryDetailed = last.CategoryDetailed,
                    SuggestedExpense = new SuggestedExpensePayload
                    {
                        Name = Truncate(display, 100) ?? "Recurring charge",
                        Description = "Discovered from recurring bank charges.",
                        Amount = typical,
                        StartDate = last.PostedDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
                        Frequency = cadence.Frequency,
                        FrequencyInterval = cadence.FrequencyInterval == 1 ? null : cadence.FrequencyInterval,
                        ExpenseType = "Fixed",
                        AutoPay = true,
                        CategoryId = categoryId,
                        PaymentAccountId = primary,
                        IsActive = true,
                        AmountPolicy = AmountPolicies.Fixed,
                        MatchAlias = string.IsNullOrWhiteSpace(alias) ? null : Truncate(alias, 200)
                    }
                }));
        }

        return findings
            .OrderByDescending(f => f.Finding.TypicalAmount)
            .ThenBy(f => f.Finding.DisplayName)
            .ToList();
    }

    private List<CategoryCluster> DetectUnbudgetedCategories(
        List<BankTransaction> remaining,
        SpendReviewQuery query,
        List<Category> categories,
        Dictionary<int, string> accountNames)
    {
        _ = accountNames;
        var findings = new List<CategoryCluster>();
        foreach (var group in remaining.GroupBy(t => SpendReviewRules.CategoryKey(t.CategoryPrimary, t.CategoryDetailed)))
        {
            var rows = group.OrderByDescending(t => t.PostedDate).ThenByDescending(t => t.Id).ToList();
            var total = TransactionMatchRules.RoundMoney(rows.Sum(t => TransactionMatchRules.Charge(t.Amount)));
            var monthly = SpendReviewRules.MonthlyEquivalent(total, query.LookbackDays);
            if (monthly < query.UnbudgetedCategoryMinMonthly)
                continue;

            var label = SpendReviewRules.CategoryLabel(rows[0].CategoryPrimary, rows[0].CategoryDetailed);
            var merchants = rows
                .GroupBy(t => SpendReviewRules.MerchantKey(t.MerchantName, t.Name))
                .Where(g => !string.IsNullOrWhiteSpace(g.Key))
                .OrderByDescending(g => g.Sum(t => TransactionMatchRules.Charge(t.Amount)))
                .Select(g => DisplayName(g.ToList()))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(5)
                .ToList();
            var primary = rows
                .Where(t => t.AccountId != null)
                .GroupBy(t => t.AccountId!.Value)
                .OrderByDescending(g => g.Count())
                .Select(g => (int?)g.Key)
                .FirstOrDefault();
            var categoryId = PickCategoryId(categories, rows[0].CategoryPrimary, rows[0].CategoryDetailed, "Monthly");
            var alias = string.Join('|', merchants
                .Select(m => TransactionMatchRules.DescriptorFragment(m, m) ?? m)
                .Where(m => !string.IsNullOrWhiteSpace(m))
                .Take(4));

            findings.Add(new CategoryCluster(new UnbudgetedCategoryFinding
            {
                FindingKey = group.Key,
                CategoryKey = group.Key,
                Category = label,
                CategoryPrimary = rows[0].CategoryPrimary,
                CategoryDetailed = rows[0].CategoryDetailed,
                MonthlyEquivalentSpend = monthly,
                TotalSpend = total,
                TransactionCount = rows.Count,
                TopMerchants = merchants,
                Examples = rows.Take(5).Select(t => new SpendReviewExample
                {
                    Date = t.PostedDate,
                    Amount = TransactionMatchRules.Charge(t.Amount),
                    Name = t.Name,
                    MerchantName = t.MerchantName
                }).ToList(),
                SuggestedExpense = new SuggestedExpensePayload
                {
                    Name = Truncate(label, 100) ?? "Uncategorized",
                    Description = "Estimate from unbudgeted category spending.",
                    Amount = monthly,
                    StartDate = DateTime.UtcNow.Date,
                    Frequency = "Monthly",
                    FrequencyInterval = null,
                    ExpenseType = "Variable",
                    AutoPay = false,
                    CategoryId = categoryId,
                    PaymentAccountId = primary,
                    IsActive = true,
                    AmountPolicy = AmountPolicies.Estimate,
                    MatchAlias = string.IsNullOrWhiteSpace(alias) ? null : Truncate(alias, 200)
                }
            }));
        }

        return findings
            .OrderByDescending(f => f.Finding.MonthlyEquivalentSpend)
            .ThenBy(f => f.Finding.Category)
            .ToList();
    }

    private List<DriftCluster> DetectDrift(
        List<Expense> expenses,
        List<BankTransaction> eligible,
        Dictionary<int, BankTransaction> txnById,
        Dictionary<int, HashSet<int>> matchesByExpense,
        SpendReviewQuery query)
    {
        var findings = new List<DriftCluster>();
        foreach (var expense in expenses)
        {
            var matched = new List<BankTransaction>();
            if (matchesByExpense.TryGetValue(expense.Id, out var ids))
            {
                foreach (var id in ids)
                {
                    if (txnById.TryGetValue(id, out var txn) && txn.Amount < 0)
                        matched.Add(txn);
                }
            }

            foreach (var txn in eligible)
            {
                if (matched.Any(m => m.Id == txn.Id))
                    continue;
                if (SpendReviewRules.CoversExpense(expense, txn))
                    matched.Add(txn);
            }

            if (matched.Count == 0)
                continue;

            var actualTotal = matched.Sum(t => TransactionMatchRules.Charge(t.Amount));
            var actualMonthly = SpendReviewRules.MonthlyEquivalent(actualTotal, query.LookbackDays);
            var budgetedMonthly = TransactionMatchRules.RoundMoney(
                RecurrenceCalculator.NormalizeToMonthly(expense.Amount, expense.Frequency, expense.FrequencyInterval));
            if (!SpendReviewRules.IsMaterialDrift(
                    budgetedMonthly, actualMonthly, query.DriftMinPercent, query.DriftMinMonthlyAmount))
                continue;

            var typical = SpendReviewRules.Median(matched.Select(t => TransactionMatchRules.Charge(t.Amount)).ToList());
            var suggestedAmount = string.IsNullOrWhiteSpace(expense.Frequency)
                ? actualMonthly
                : RecurrenceAmountFromMonthly(actualMonthly, expense.Frequency, expense.FrequencyInterval, typical);

            findings.Add(new DriftCluster(new BudgetDriftFinding
            {
                FindingKey = SpendReviewRules.DriftKey(expense.Id),
                ExpenseId = expense.Id,
                ExpenseName = expense.Name,
                AmountPolicy = string.IsNullOrWhiteSpace(expense.AmountPolicy) ? AmountPolicies.Unset : expense.AmountPolicy,
                BudgetedMonthly = budgetedMonthly,
                ActualMonthly = actualMonthly,
                VarianceAmount = TransactionMatchRules.RoundMoney(actualMonthly - budgetedMonthly),
                VariancePercent = SpendReviewRules.VariancePercent(budgetedMonthly, actualMonthly),
                Direction = SpendReviewRules.DriftDirection(budgetedMonthly, actualMonthly),
                MatchedTransactionCount = matched.Count,
                SuggestedUpdate = new SuggestedExpenseUpdate
                {
                    ExpenseId = expense.Id,
                    Name = expense.Name,
                    Description = expense.Description,
                    Amount = suggestedAmount,
                    StartDate = expense.StartDate,
                    EndDate = expense.EndDate,
                    Frequency = expense.Frequency,
                    FrequencyInterval = expense.FrequencyInterval,
                    ExpenseType = expense.ExpenseType,
                    AutoPay = expense.AutoPay,
                    CategoryId = expense.CategoryId,
                    PaymentAccountId = expense.PaymentAccountId,
                    IsActive = expense.IsActive,
                    AmountPolicy = expense.AmountPolicy,
                    MatchAlias = expense.MatchAlias
                }
            }));
        }

        return findings
            .OrderByDescending(f => Math.Abs(f.Finding.VarianceAmount))
            .ThenBy(f => f.Finding.ExpenseName)
            .ToList();
    }

    private static decimal RecurrenceAmountFromMonthly(
        decimal actualMonthly,
        string frequency,
        int? interval,
        decimal typicalCharge)
    {
        var monthlyOfTypical = RecurrenceCalculator.NormalizeToMonthly(typicalCharge, frequency, interval);
        if (monthlyOfTypical > 0m
            && TransactionMatchRules.Relative(monthlyOfTypical, Math.Abs(monthlyOfTypical - actualMonthly)) <= 0.25m)
            return typicalCharge;
        return actualMonthly;
    }

    private static List<T> FilterDismissed<T>(
        List<T> findings,
        Func<T, (string Kind, string Key)> key,
        List<SpendReviewDismissal> dismissals,
        DateTime now,
        bool includeDismissed,
        ref int suppressed)
    {
        var kept = new List<T>();
        foreach (var finding in findings)
        {
            var (kind, target) = key(finding);
            var dismissal = dismissals.FirstOrDefault(d =>
                d.Kind == kind && d.TargetKey == target && SpendReviewRules.IsDismissalActive(d, now));
            if (dismissal != null)
            {
                suppressed++;
                if (!includeDismissed)
                    continue;
                MarkDismissed(finding);
            }
            kept.Add(finding);
        }
        return kept;
    }

    private static void MarkDismissed<T>(T finding)
    {
        switch (finding)
        {
            case MissingCluster missing:
                missing.Finding.Dismissed = true;
                break;
            case CategoryCluster category:
                category.Finding.Dismissed = true;
                break;
            case DriftCluster drift:
                drift.Finding.Dismissed = true;
                break;
        }
    }

    private static int PickCategoryId(
        List<Category> categories,
        string? categoryPrimary,
        string? categoryDetailed,
        string frequency)
    {
        if (categories.Count == 0)
            return 0;

        var needles = new[] { categoryDetailed, categoryPrimary }
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => SpendReviewRules.NormalizeKey(v))
            .Where(v => v.Length > 0)
            .ToList();

        foreach (var needle in needles)
        {
            var hit = categories.FirstOrDefault(c =>
            {
                var name = SpendReviewRules.NormalizeKey(c.Name);
                return name == needle || name.Contains(needle) || needle.Contains(name);
            });
            if (hit != null)
                return hit.Id;
        }

        var preferFixed = frequency is "Monthly" or "Weekly" or "Biweekly" or "Quarterly" or "Yearly" or "Semiannually";
        var typed = categories.FirstOrDefault(c =>
            preferFixed
                ? c.Type == BudgetApp.Core.Enums.CategoryType.Fixed
                : c.Type == BudgetApp.Core.Enums.CategoryType.Flexible);
        return (typed ?? categories.FirstOrDefault(c => c.Type == BudgetApp.Core.Enums.CategoryType.Flexible) ?? categories[0]).Id;
    }

    private static string DisplayName(List<BankTransaction> rows)
    {
        var merchant = rows.Select(t => t.MerchantName).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        if (!string.IsNullOrWhiteSpace(merchant))
            return merchant.Trim();
        return TransactionMatchRules.CleanDescriptor(rows[0].Name) ?? rows[0].Name;
    }

    private static string CadenceLabel(SpendReviewRules.Cadence cadence) =>
        cadence.FrequencyInterval <= 1
            ? cadence.Frequency
            : $"Every {cadence.FrequencyInterval} {cadence.Frequency.ToLowerInvariant()} units";

    private static string ResolveTargetKey(string kind, SpendReviewDismissalDraft draft)
    {
        if (kind == SpendReviewKinds.Drift)
        {
            if (draft.ExpenseId is int id && id > 0)
                return SpendReviewRules.DriftKey(id);
            if (!string.IsNullOrWhiteSpace(draft.TargetKey))
                return SpendReviewRules.NormalizeKey(draft.TargetKey);
            throw new ArgumentException("Drift dismissals require expenseId.");
        }

        var key = SpendReviewRules.NormalizeKey(draft.TargetKey);
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("targetKey is required for Merchant and Category dismissals.");
        return key;
    }

    private static string? OptionalReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return null;
        var trimmed = reason.Trim();
        if (trimmed.Length > SpendReviewRules.MaxReasonLength)
            throw new ArgumentException($"Reason must be at most {SpendReviewRules.MaxReasonLength} characters.");
        return trimmed;
    }

    private static SpendReviewDismissalDto ToDto(SpendReviewDismissal row, DateTime now) => new()
    {
        Id = row.Id,
        WorkspaceId = row.WorkspaceId,
        Kind = row.Kind,
        TargetKey = row.TargetKey,
        ExpenseId = row.ExpenseId,
        SnoozeUntil = row.SnoozeUntil,
        Reason = row.Reason,
        Permanent = row.SnoozeUntil == null,
        Expired = SpendReviewRules.IsDismissalExpired(row, now),
        CreatedUtc = row.CreatedUtc,
        UpdatedUtc = row.UpdatedUtc
    };

    private static void ValidateQuery(SpendReviewQuery query)
    {
        if (!SpendReviewRules.IsLookbackValid(query.LookbackDays))
            throw new ArgumentException($"lookbackDays must be between {SpendReviewRules.MinLookbackDays} and {SpendReviewRules.MaxLookbackDays}.");
        if (query.UnbudgetedCategoryMinMonthly < 0m)
            throw new ArgumentException("unbudgetedCategoryMinMonthly cannot be negative.");
        if (query.DriftMinPercent < 0m)
            throw new ArgumentException("driftMinPercent cannot be negative.");
        if (query.DriftMinMonthlyAmount < 0m)
            throw new ArgumentException("driftMinMonthlyAmount cannot be negative.");
    }

    private void EnsureRealBudget()
    {
        if (_planContext.IsViewingPlan)
            throw new ArgumentException("Spend review runs against the real budget. Omit X-Budget-Plan or send real.");
    }

    private int RequireWorkspace() =>
        _workspace.WorkspaceId ?? throw new InvalidOperationException("No workspace is active.");

    private static string? Truncate(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
            return value;
        var trimmed = value.Trim();
        return trimmed.Length <= max ? trimmed : trimmed[..max];
    }

    private sealed record MissingCluster(HashSet<int> TransactionIds, MissingRecurringFinding Finding);
    private sealed record CategoryCluster(UnbudgetedCategoryFinding Finding);
    private sealed record DriftCluster(BudgetDriftFinding Finding);
}
