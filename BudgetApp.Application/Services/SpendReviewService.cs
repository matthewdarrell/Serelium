using BudgetApp.Application.DTOs;
using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

/// <summary>
/// Configurable-window spend review over posted bank transactions.
/// Real budget only: bank rows are not plan-scoped.
/// </summary>
public class SpendReviewService : ISpendReviewService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IWorkspaceContext _workspace;
    private readonly IPlanContextService _planContext;
    private readonly IDynamicTransferAmountResolver _dynamicAmounts;

    public SpendReviewService(
        IUnitOfWork unitOfWork,
        IWorkspaceContext workspace,
        IPlanContextService planContext,
        IDynamicTransferAmountResolver dynamicAmounts)
    {
        _unitOfWork = unitOfWork;
        _workspace = workspace;
        _planContext = planContext;
        _dynamicAmounts = dynamicAmounts;
    }

    public async Task<SpendReviewResult> ReviewAsync(SpendReviewQuery query)
    {
        EnsureRealBudget();
        ValidateQuery(query);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var window = ReviewWindowRules.Resolve(new ReviewWindowRules.Request
        {
            Days = query.Days,
            LookbackDays = query.LookbackDays,
            StartDate = query.StartDate,
            EndDate = query.EndDate
        }, today);
        var windowStart = window.Start;
        var windowEnd = window.End;
        var earliest = await _unitOfWork.BankTransactions.GetEarliestPostedDateAsync();
        var scalingDays = ReviewWindowRules.EffectiveDays(windowStart, windowEnd, earliest);
        var now = DateTime.UtcNow;

        var accounts = (await _unitOfWork.Accounts.GetAllAsync()).ToList();
        var cardIds = accounts.OfType<CreditCardAccount>().Select(a => a.Id).ToHashSet();
        var accountNames = accounts.ToDictionary(a => a.Id, a => a.Name);
        var categories = (await _unitOfWork.Categories.GetAllAsync()).Where(c => c.IsActive).ToList();

        var expenses = (await _unitOfWork.Expenses.GetAllAsync())
            .Where(e => e.IsActive && e.BudgetPlanId == null)
            .ToList();
        var liveExpenses = expenses.Where(e => SpendReviewRules.IsCurrent(e, today)).ToList();
        var liveIncomes = (await _unitOfWork.Incomes.GetAllAsync())
            .Where(i => i.BudgetPlanId == null && SpendReviewRules.IsCurrent(i, today))
            .ToList();
        var liveTransfers = (await _unitOfWork.Transfers.GetAllAsync())
            .Where(t => t.BudgetPlanId == null && SpendReviewRules.IsCurrent(t, today))
            .ToList();

        var matches = (await _unitOfWork.TransactionMatches.GetAllAsync())
            .Where(m => MatchStatuses.IsActive(m.Status))
            .ToList();
        var matchedTxnIds = matches.Select(m => m.BankTransactionId).ToHashSet();
        var matchesByExpense = matches
            .Where(m => m.ItemType == "Expense")
            .GroupBy(m => m.ItemId)
            .ToDictionary(g => g.Key, g => g.Select(m => m.BankTransactionId).ToHashSet());

        // Padded so a pass-through leg just inside the window still finds its
        // covered partner just outside it.
        var padded = (await _unitOfWork.BankTransactions.GetInRangeAsync(
            windowStart.AddDays(-SpendReviewRules.PassThroughWindowDays),
            windowEnd.AddDays(SpendReviewRules.PassThroughWindowDays),
            postedOnly: true)).ToList();
        var transactions = padded
            .Where(t => t.PostedDate >= windowStart && t.PostedDate <= windowEnd)
            .ToList();
        var txnById = transactions.ToDictionary(t => t.Id);

        var dismissals = (await _unitOfWork.SpendReviewDismissals.GetAllAsync()).ToList();

        var eligible = transactions
            .Where(t => !SpendReviewRules.IsExcludedOutflow(t, t.AccountId is int id && cardIds.Contains(id)))
            .ToList();

        var assigned = SpendReviewRules.AssignExclusive(
            liveExpenses, eligible, matchesByExpense, txnById, today);
        var assignedIds = assigned.Values.SelectMany(rows => rows.Select(t => t.Id)).ToHashSet();

        var uncovered = eligible
            .Where(t => !matchedTxnIds.Contains(t.Id)
                && !assignedIds.Contains(t.Id)
                && !liveExpenses.Any(e => SpendReviewRules.CoversExpense(e, t, today)))
            .ToList();
        var coveredCharges = CoveredCharges(padded, liveExpenses, matches, today);
        uncovered = uncovered
            .Where(t => !coveredCharges.Any(c => SpendReviewRules.IsPassThroughLeg(t, c.Txn, c.Expense)))
            .ToList();

        var missing = DetectMissingRecurring(uncovered, categories, accountNames);
        var clusteredIds = missing.SelectMany(f => f.TransactionIds).ToHashSet();
        // A dismissed merchant stays out of unbudgeted categories on every window,
        // not only on windows long enough for its charges to form a cadence.
        var dismissedMerchants = dismissals
            .Where(d => d.Kind == SpendReviewKinds.Merchant && SpendReviewRules.IsDismissalActive(d, now))
            .Select(d => d.TargetKey)
            .ToHashSet(StringComparer.Ordinal);
        var remaining = uncovered
            .Where(t => !clusteredIds.Contains(t.Id)
                && !dismissedMerchants.Contains(SpendReviewRules.MerchantKey(t.MerchantName, t.Name)))
            .ToList();
        var unbudgeted = DetectUnbudgetedCategories(remaining, query, categories, accountNames, scalingDays);
        var drift = DetectDrift(liveExpenses, assigned, query, scalingDays);

        var suppressed = 0;
        missing = FilterDismissed(missing, f => (SpendReviewKinds.Merchant, f.Finding.MerchantKey), dismissals, now, query.IncludeDismissed, ref suppressed);
        unbudgeted = FilterDismissed(unbudgeted, f => (SpendReviewKinds.Category, f.Finding.CategoryKey), dismissals, now, query.IncludeDismissed, ref suppressed);
        drift = FilterDismissed(drift, f => (SpendReviewKinds.Drift, SpendReviewRules.DriftKey(f.Finding.ExpenseId)), dismissals, now, query.IncludeDismissed, ref suppressed);

        var transferLegs = IncomeTransferReviewRules.BuildTransferLegs(transactions, cardIds);
        var pairedIds = IncomeTransferReviewRules.PairedTransactionIds(transferLegs);
        var incomeRows = transactions
            .Where(t => IncomeTransferReviewRules.IsIncomeInflow(
                t, t.AccountId is int id && cardIds.Contains(id), pairedIds.Contains(t.Id)))
            .ToList();
        var budgetedIncomeRows = transactions
            .Where(IncomeTransferReviewRules.IsBudgetedIncomeCandidate)
            .ToList();

        var missingIncome = DetectMissingIncome(incomeRows, liveIncomes, categories, accountNames, today);
        var incomeDrift = DetectIncomeDrift(liveIncomes, budgetedIncomeRows, query, today);
        var staleIncome = DetectStaleIncome(liveIncomes, budgetedIncomeRows, windowStart, windowEnd);
        var missingTransfers = DetectMissingTransfers(transferLegs, liveTransfers, categories, accountNames);
        var transferDrift = DetectTransferDrift(liveTransfers, transferLegs, query, today);
        var dynamicResolutions = await _dynamicAmounts.ResolveManyAsync(liveTransfers);
        var staleTransfers = DetectStaleTransfers(liveTransfers, transferLegs, windowStart, windowEnd, dynamicResolutions);

        missingIncome = FilterDismissed(missingIncome, f => (SpendReviewKinds.Income, f.Finding.FindingKey), dismissals, now, query.IncludeDismissed, ref suppressed);
        incomeDrift = FilterDismissed(incomeDrift, f => (SpendReviewKinds.IncomeDrift, f.Finding.FindingKey), dismissals, now, query.IncludeDismissed, ref suppressed);
        staleIncome = FilterDismissed(staleIncome, f => (SpendReviewKinds.IncomeStale, f.Finding.FindingKey), dismissals, now, query.IncludeDismissed, ref suppressed);
        missingTransfers = FilterDismissed(missingTransfers, f => (SpendReviewKinds.Transfer, f.Finding.FindingKey), dismissals, now, query.IncludeDismissed, ref suppressed);
        transferDrift = FilterDismissed(transferDrift, f => (SpendReviewKinds.TransferDrift, f.Finding.FindingKey), dismissals, now, query.IncludeDismissed, ref suppressed);
        staleTransfers = FilterDismissed(staleTransfers, f => (SpendReviewKinds.TransferStale, f.Finding.FindingKey), dismissals, now, query.IncludeDismissed, ref suppressed);

        return new SpendReviewResult
        {
            WindowStart = windowStart,
            WindowEnd = windowEnd,
            LookbackDays = window.WindowDays,
            WindowDays = window.WindowDays,
            EarliestTransactionDate = earliest,
            EffectiveDays = scalingDays,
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
            IncomeReview = new IncomeReviewSection
            {
                MissingRecurring = missingIncome.Select(m => m.Finding).ToList(),
                Drift = incomeDrift.Select(m => m.Finding).ToList(),
                Stale = staleIncome.Select(m => m.Finding).ToList()
            },
            TransferReview = new TransferReviewSection
            {
                MissingRecurring = missingTransfers.Select(m => m.Finding).ToList(),
                Drift = transferDrift.Select(m => m.Finding).ToList(),
                Stale = staleTransfers.Select(m => m.Finding).ToList()
            },
            MissingIncomeCount = missingIncome.Count,
            IncomeDriftCount = incomeDrift.Count,
            StaleIncomeCount = staleIncome.Count,
            MissingTransferCount = missingTransfers.Count,
            TransferDriftCount = transferDrift.Count,
            StaleTransferCount = staleTransfers.Count,
            IncomeReviewCount = missingIncome.Count + incomeDrift.Count + staleIncome.Count,
            TransferReviewCount = missingTransfers.Count + transferDrift.Count + staleTransfers.Count,
            SuppressedDismissalCount = suppressed
        };
    }

    public async Task<SpendReviewDismissalDto> UpsertDismissalAsync(SpendReviewDismissalDraft draft)
    {
        EnsureRealBudget();
        var workspaceId = RequireWorkspace();
        var kind = SpendReviewKinds.Canonical(draft.Kind)
            ?? throw new ArgumentException(SpendReviewKinds.AllowedKindsMessage);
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
        else if (kind is SpendReviewKinds.IncomeDrift or SpendReviewKinds.IncomeStale)
        {
            var incomeId = draft.IncomeId ?? (int.TryParse(targetKey, out var parsed) ? parsed : null);
            if (incomeId is not int id)
                throw new ArgumentException("Income drift and stale dismissals require incomeId or targetKey.");
            var income = await _unitOfWork.Incomes.GetByIdAsync(id);
            if (income == null || income.BudgetPlanId != null)
                throw new ArgumentException("Income was not found in this workspace.");
            targetKey = IncomeTransferReviewRules.ItemKey(id);
        }
        else if (kind is SpendReviewKinds.TransferDrift or SpendReviewKinds.TransferStale)
        {
            var transferId = draft.TransferId ?? (int.TryParse(targetKey, out var parsed) ? parsed : null);
            if (transferId is not int id)
                throw new ArgumentException("Transfer drift and stale dismissals require transferId or targetKey.");
            var transfer = await _unitOfWork.Transfers.GetByIdAsync(id);
            if (transfer == null || transfer.BudgetPlanId != null)
                throw new ArgumentException("Transfer was not found in this workspace.");
            targetKey = IncomeTransferReviewRules.ItemKey(id);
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
        Dictionary<int, string> accountNames,
        int scalingDays)
    {
        _ = accountNames;
        var findings = new List<CategoryCluster>();
        foreach (var group in remaining.GroupBy(t => SpendReviewRules.CategoryKey(t.CategoryPrimary, t.CategoryDetailed)))
        {
            var rows = group.OrderByDescending(t => t.PostedDate).ThenByDescending(t => t.Id).ToList();
            var total = TransactionMatchRules.RoundMoney(rows.Sum(t => TransactionMatchRules.Charge(t.Amount)));
            var monthly = SpendReviewRules.MonthlyEquivalent(total, scalingDays);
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
        Dictionary<int, List<BankTransaction>> assigned,
        SpendReviewQuery query,
        int scalingDays)
    {
        var findings = new List<DriftCluster>();
        foreach (var expense in expenses)
        {
            if (!assigned.TryGetValue(expense.Id, out var matched) || matched.Count == 0)
                continue;

            var charges = matched.Select(t => TransactionMatchRules.Charge(t.Amount)).ToList();
            var actualTotal = charges.Sum();
            var observed = SpendReviewRules.ObservedOccurrenceAmount(
                expense, charges, actualTotal, scalingDays);
            var budgetedMonthly = TransactionMatchRules.RoundMoney(
                RecurrenceCalculator.NormalizeToMonthly(expense.Amount, expense.Frequency, expense.FrequencyInterval));
            var actualMonthly = TransactionMatchRules.RoundMoney(
                RecurrenceCalculator.NormalizeToMonthly(observed, expense.Frequency, expense.FrequencyInterval));
            if (!SpendReviewRules.IsMaterialDrift(
                    budgetedMonthly, actualMonthly, query.DriftMinPercent, query.DriftMinMonthlyAmount))
                continue;

            var suggestedAmount = observed;
            if (suggestedAmount <= 0m)
            {
                suggestedAmount = SpendReviewRules.OccurrenceAmountFromMonthly(
                    actualMonthly, expense.Frequency, expense.FrequencyInterval);
            }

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

    private List<MissingIncomeCluster> DetectMissingIncome(
        List<BankTransaction> incomeRows,
        List<Income> liveIncomes,
        List<Category> categories,
        Dictionary<int, string> accountNames,
        DateOnly today)
    {
        var uncovered = incomeRows
            .Where(t => !liveIncomes.Any(income => IncomeTransferReviewRules.CoversIncome(income, t, today)))
            .ToList();
        var findings = new List<MissingIncomeCluster>();
        foreach (var group in uncovered.GroupBy(t => SpendReviewRules.MerchantKey(t.MerchantName, t.Name)))
        {
            if (string.IsNullOrWhiteSpace(group.Key))
                continue;

            var rows = group.OrderBy(t => t.PostedDate).ThenBy(t => t.Id).ToList();
            if (rows.Count < 2)
                continue;
            var amounts = rows.Select(t => t.Amount).ToList();
            if (!SpendReviewRules.AmountsAreStable(amounts))
                continue;

            var incomeCategory = rows.Any(t =>
                IncomeTransferReviewRules.IsIncomeCategory(t.CategoryPrimary, t.CategoryDetailed));
            var cadence = IncomeTransferReviewRules.DetectIncomeCadence(
                rows.Select(t => t.PostedDate).ToList(), incomeCategory);
            if (cadence == null)
                continue;

            var typical = SpendReviewRules.Median(amounts);
            if (typical < IncomeTransferReviewRules.MinMissingIncomeAmount)
                continue;
            var primary = rows
                .Where(t => t.AccountId != null)
                .GroupBy(t => t.AccountId!.Value)
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key)
                .Select(g => (int?)g.Key)
                .FirstOrDefault();
            var display = DisplayName(rows);
            var last = rows[^1];
            var categoryId = PickIncomeCategoryId(categories, last.CategoryPrimary, last.CategoryDetailed);

            findings.Add(new MissingIncomeCluster(new MissingIncomeFinding
            {
                FindingKey = group.Key,
                MerchantKey = group.Key,
                DisplayName = display,
                Description = last.Name,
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
                Occurrences = rows.Select(ToExample).ToList(),
                SuggestedCreate = new SuggestedIncomePayload
                {
                    Name = Truncate(display, 100) ?? "Recurring income",
                    Description = "Discovered from recurring bank deposits.",
                    Amount = typical,
                    StartDate = last.PostedDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
                    Frequency = cadence.Frequency,
                    FrequencyInterval = cadence.FrequencyInterval == 1 ? null : cadence.FrequencyInterval,
                    AutoPay = true,
                    CategoryId = categoryId,
                    DepositAccountId = primary,
                    IsActive = true
                }
            }));
        }

        return findings
            .OrderByDescending(f => f.Finding.TypicalAmount)
            .ThenBy(f => f.Finding.DisplayName)
            .ToList();
    }

    private List<IncomeDriftCluster> DetectIncomeDrift(
        List<Income> incomes,
        List<BankTransaction> incomeRows,
        SpendReviewQuery query,
        DateOnly today)
    {
        var findings = new List<IncomeDriftCluster>();
        foreach (var income in incomes)
        {
            var matched = MatchBudgetedIncomeRows(income, incomeRows, today);
            if (matched.Count == 0)
                continue;

            var amounts = matched.Select(t => t.Amount).ToList();
            var observed = SpendReviewRules.Median(amounts);
            var budgetedMonthly = TransactionMatchRules.RoundMoney(
                RecurrenceCalculator.NormalizeToMonthly(income.Amount, income.Frequency, income.FrequencyInterval));
            var actualMonthly = TransactionMatchRules.RoundMoney(
                RecurrenceCalculator.NormalizeToMonthly(observed, income.Frequency, income.FrequencyInterval));
            if (!SpendReviewRules.IsMaterialDrift(
                    budgetedMonthly, actualMonthly, query.DriftMinPercent, query.DriftMinMonthlyAmount))
                continue;

            findings.Add(new IncomeDriftCluster(new IncomeDriftFinding
            {
                FindingKey = IncomeTransferReviewRules.ItemKey(income.Id),
                IncomeId = income.Id,
                IncomeName = income.Name,
                BudgetedAmount = income.Amount,
                ActualAmount = observed,
                Delta = TransactionMatchRules.RoundMoney(observed - income.Amount),
                PercentChange = SpendReviewRules.VariancePercent(income.Amount, observed),
                BudgetedMonthly = budgetedMonthly,
                ActualMonthly = actualMonthly,
                Direction = SpendReviewRules.DriftDirection(budgetedMonthly, actualMonthly),
                OccurrenceCount = matched.Count,
                Occurrences = matched.Select(ToExample).ToList(),
                SuggestedUpdate = new SuggestedIncomeUpdate
                {
                    IncomeId = income.Id,
                    Name = income.Name,
                    Description = income.Description,
                    Amount = observed,
                    StartDate = income.StartDate,
                    EndDate = income.EndDate,
                    Frequency = income.Frequency,
                    FrequencyInterval = income.FrequencyInterval,
                    AutoPay = income.IsAutoPay,
                    CategoryId = income.CategoryId,
                    DepositAccountId = income.DepositAccountId,
                    IsActive = income.IsActive
                }
            }));
        }

        return findings
            .OrderByDescending(f => Math.Abs(f.Finding.Delta))
            .ThenBy(f => f.Finding.IncomeName)
            .ToList();
    }

    private List<StaleIncomeCluster> DetectStaleIncome(
        List<Income> incomes,
        List<BankTransaction> incomeRows,
        DateOnly windowStart,
        DateOnly today)
    {
        var findings = new List<StaleIncomeCluster>();
        foreach (var income in incomes)
        {
            if (!SpendReviewRules.ExpectedInWindow(
                    income.StartDate, income.EndDate, income.Frequency, income.FrequencyInterval, windowStart, today))
                continue;
            if (MatchBudgetedIncomeRows(income, incomeRows, today).Count > 0)
                continue;

            var expected = RecurrenceCalculator.OccurrenceDates(
                income.StartDate,
                income.EndDate,
                income.Frequency,
                income.FrequencyInterval,
                windowStart.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
                today.ToDateTime(TimeOnly.MaxValue, DateTimeKind.Utc)).Count;

            findings.Add(new StaleIncomeCluster(new StaleIncomeFinding
            {
                FindingKey = IncomeTransferReviewRules.ItemKey(income.Id),
                IncomeId = income.Id,
                IncomeName = income.Name,
                BudgetedAmount = income.Amount,
                Frequency = income.Frequency,
                FrequencyInterval = income.FrequencyInterval,
                StartDate = income.StartDate,
                EndDate = income.EndDate,
                ExpectedOccurrenceCount = expected
            }));
        }

        return findings
            .OrderBy(f => f.Finding.IncomeName)
            .ToList();
    }

    private List<MissingTransferCluster> DetectMissingTransfers(
        List<IncomeTransferReviewRules.TransferLeg> legs,
        List<Transfer> liveTransfers,
        List<Category> categories,
        Dictionary<int, string> accountNames)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var uncovered = legs
            .Where(leg => !liveTransfers.Any(transfer => IncomeTransferReviewRules.CoversTransfer(transfer, leg, today)))
            .ToList();
        var findings = new List<MissingTransferCluster>();
        foreach (var group in uncovered.GroupBy(leg => leg.FindingKey))
        {
            if (string.IsNullOrWhiteSpace(group.Key))
                continue;
            var rows = group.OrderBy(leg => leg.Date).ToList();
            if (rows.Count < 2)
                continue;
            var amounts = rows.Select(leg => leg.Amount).ToList();
            if (!IncomeTransferReviewRules.TransferAmountsAreConsistent(amounts))
                continue;
            var cadence = SpendReviewRules.DetectCadence(rows.Select(leg => leg.Date).ToList(), minOccurrences: 2);
            if (cadence == null)
                continue;

            var typical = SpendReviewRules.Median(amounts);
            var last = rows[^1];
            var from = rows
                .Where(leg => leg.FromAccountId != null)
                .GroupBy(leg => leg.FromAccountId!.Value)
                .OrderByDescending(g => g.Count())
                .Select(g => (int?)g.Key)
                .FirstOrDefault();
            var to = rows
                .Where(leg => leg.ToAccountId != null)
                .GroupBy(leg => leg.ToAccountId!.Value)
                .OrderByDescending(g => g.Count())
                .Select(g => (int?)g.Key)
                .FirstOrDefault();
            var categoryId = PickCategoryId(categories, last.Outflow.CategoryPrimary, last.Outflow.CategoryDetailed, cadence.Frequency);

            findings.Add(new MissingTransferCluster(new MissingTransferFinding
            {
                FindingKey = group.Key,
                DisplayName = last.DisplayName,
                Cadence = CadenceLabel(cadence),
                Frequency = cadence.Frequency,
                FrequencyInterval = cadence.FrequencyInterval,
                TypicalAmount = typical,
                OccurrenceCount = rows.Count,
                FirstSeen = rows[0].Date,
                LastSeen = last.Date,
                FromAccountId = from,
                FromAccountName = from is int fromId && accountNames.TryGetValue(fromId, out var fromName) ? fromName : null,
                ToAccountId = to,
                ToAccountName = to is int toId && accountNames.TryGetValue(toId, out var toName) ? toName : null,
                CategoryPrimary = last.Outflow.CategoryPrimary,
                CategoryDetailed = last.Outflow.CategoryDetailed,
                Occurrences = rows.Select(leg => ToExample(leg.Outflow.Amount < 0m ? leg.Outflow : leg.Inflow ?? leg.Outflow)).ToList(),
                SuggestedCreate = new SuggestedTransferPayload
                {
                    Name = Truncate(last.DisplayName, 100) ?? "Recurring transfer",
                    Description = "Discovered from recurring bank transfers.",
                    Amount = typical,
                    StartDate = last.Date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
                    Frequency = cadence.Frequency,
                    FrequencyInterval = cadence.FrequencyInterval == 1 ? null : cadence.FrequencyInterval,
                    AutoPay = true,
                    CategoryId = categoryId,
                    FromAccountId = from,
                    ToAccountId = to,
                    IsActive = true
                }
            }));
        }

        return findings
            .OrderByDescending(f => f.Finding.TypicalAmount)
            .ThenBy(f => f.Finding.DisplayName)
            .ToList();
    }

    private List<TransferDriftCluster> DetectTransferDrift(
        List<Transfer> transfers,
        List<IncomeTransferReviewRules.TransferLeg> legs,
        SpendReviewQuery query,
        DateOnly today)
    {
        var findings = new List<TransferDriftCluster>();
        foreach (var transfer in transfers)
        {
            if (transfer.UseDynamicAmount)
                continue;
            var matched = legs
                .Where(leg => IncomeTransferReviewRules.CoversTransfer(transfer, leg, today))
                .OrderBy(leg => leg.Date)
                .ToList();
            if (matched.Count == 0)
                continue;

            var amounts = matched.Select(leg => leg.Amount).ToList();
            var observed = SpendReviewRules.Median(amounts);
            var budgetedMonthly = TransactionMatchRules.RoundMoney(
                RecurrenceCalculator.NormalizeToMonthly(transfer.Amount, transfer.Frequency, transfer.FrequencyInterval));
            var actualMonthly = TransactionMatchRules.RoundMoney(
                RecurrenceCalculator.NormalizeToMonthly(observed, transfer.Frequency, transfer.FrequencyInterval));
            if (!SpendReviewRules.IsMaterialDrift(
                    budgetedMonthly, actualMonthly, query.DriftMinPercent, query.DriftMinMonthlyAmount))
                continue;

            findings.Add(new TransferDriftCluster(new TransferDriftFinding
            {
                FindingKey = IncomeTransferReviewRules.ItemKey(transfer.Id),
                TransferId = transfer.Id,
                TransferName = transfer.Name,
                BudgetedAmount = transfer.Amount,
                ActualAmount = observed,
                Delta = TransactionMatchRules.RoundMoney(observed - transfer.Amount),
                PercentChange = SpendReviewRules.VariancePercent(transfer.Amount, observed),
                BudgetedMonthly = budgetedMonthly,
                ActualMonthly = actualMonthly,
                Direction = SpendReviewRules.DriftDirection(budgetedMonthly, actualMonthly),
                OccurrenceCount = matched.Count,
                Occurrences = matched.Select(leg => ToExample(leg.Outflow.Amount < 0m ? leg.Outflow : leg.Inflow ?? leg.Outflow)).ToList(),
                SuggestedUpdate = new SuggestedTransferUpdate
                {
                    TransferId = transfer.Id,
                    Name = transfer.Name,
                    Description = transfer.Description,
                    Amount = observed,
                    StartDate = transfer.StartDate,
                    EndDate = transfer.EndDate,
                    Frequency = transfer.Frequency,
                    FrequencyInterval = transfer.FrequencyInterval,
                    Notes = transfer.Notes,
                    AutoPay = transfer.IsAutoPay,
                    UseDynamicAmount = transfer.UseDynamicAmount,
                    DynamicAmountType = transfer.DynamicAmountType,
                    CategoryId = transfer.CategoryId,
                    FromAccountId = transfer.FromAccountId,
                    ToAccountId = transfer.ToAccountId,
                    IsActive = transfer.IsActive
                }
            }));
        }

        return findings
            .OrderByDescending(f => Math.Abs(f.Finding.Delta))
            .ThenBy(f => f.Finding.TransferName)
            .ToList();
    }

    private List<StaleTransferCluster> DetectStaleTransfers(
        List<Transfer> transfers,
        List<IncomeTransferReviewRules.TransferLeg> legs,
        DateOnly windowStart,
        DateOnly today,
        IReadOnlyDictionary<int, DynamicTransferResolution> dynamicResolutions)
    {
        var findings = new List<StaleTransferCluster>();
        foreach (var transfer in transfers)
        {
            if (!SpendReviewRules.ExpectedInWindow(
                    transfer.StartDate, transfer.EndDate, transfer.Frequency, transfer.FrequencyInterval, windowStart, today))
                continue;
            if (legs.Any(leg => IncomeTransferReviewRules.CoversTransfer(transfer, leg, today)))
                continue;

            var expected = RecurrenceCalculator.OccurrenceDates(
                transfer.StartDate,
                transfer.EndDate,
                transfer.Frequency,
                transfer.FrequencyInterval,
                windowStart.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
                today.ToDateTime(TimeOnly.MaxValue, DateTimeKind.Utc)).Count;

            findings.Add(new StaleTransferCluster(new StaleTransferFinding
            {
                FindingKey = IncomeTransferReviewRules.ItemKey(transfer.Id),
                TransferId = transfer.Id,
                TransferName = transfer.Name,
                BudgetedAmount = BudgetedTransferAmount(transfer, dynamicResolutions),
                Frequency = transfer.Frequency,
                FrequencyInterval = transfer.FrequencyInterval,
                StartDate = transfer.StartDate,
                EndDate = transfer.EndDate,
                FromAccountId = transfer.FromAccountId,
                ToAccountId = transfer.ToAccountId,
                ExpectedOccurrenceCount = expected
            }));
        }

        return findings
            .OrderBy(f => f.Finding.TransferName)
            .ToList();
    }

    private static decimal BudgetedTransferAmount(
        Transfer transfer,
        IReadOnlyDictionary<int, DynamicTransferResolution> dynamicResolutions)
    {
        if (transfer.UseDynamicAmount
            && dynamicResolutions.TryGetValue(transfer.Id, out var resolution)
            && resolution.ResolvedNextAmount is decimal resolved)
        {
            return resolved;
        }

        return transfer.Amount;
    }

    private static List<BankTransaction> MatchBudgetedIncomeRows(
        Income income,
        List<BankTransaction> rows,
        DateOnly today)
    {
        var named = rows
            .Where(t => IncomeTransferReviewRules.HasNameSignalForBudgetedIncome(income, t, today))
            .OrderBy(t => t.PostedDate)
            .ThenBy(t => t.Id)
            .ToList();
        if (named.Count > 0)
            return named;

        var amountHits = rows
            .Where(t => SpendReviewRules.IsCurrent(income, today)
                && t.Amount > 0m
                && IncomeTransferReviewRules.AmountNearBudgetedIncome(income.Amount, t.Amount))
            .OrderBy(t => t.PostedDate)
            .ThenBy(t => t.Id)
            .ToList();
        return IncomeTransferReviewRules.RepeatingAmountSupportsIncome(income, amountHits)
            ? amountHits
            : [];
    }

    /// <summary>
    /// Every posted outflow (including transfers and card payments) that a live
    /// expense covers, by database match or by coverage score.
    /// </summary>
    private static List<(BankTransaction Txn, Expense Expense)> CoveredCharges(
        List<BankTransaction> rows,
        List<Expense> liveExpenses,
        List<TransactionMatch> matches,
        DateOnly today)
    {
        var byId = liveExpenses.ToDictionary(e => e.Id);
        var matchedExpenses = matches
            .Where(m => m.ItemType == "Expense" && byId.ContainsKey(m.ItemId))
            .GroupBy(m => m.BankTransactionId)
            .ToDictionary(g => g.Key, g => g.Select(m => byId[m.ItemId]).ToList());

        var covered = new List<(BankTransaction, Expense)>();
        foreach (var txn in rows.Where(t => t.Amount < 0m))
        {
            if (matchedExpenses.TryGetValue(txn.Id, out var linked))
            {
                covered.AddRange(linked.Select(e => (txn, e)));
                continue;
            }
            covered.AddRange(liveExpenses
                .Where(e => SpendReviewRules.CoverageScore(e, txn, today) > 0m)
                .Select(e => (txn, e)));
        }
        return covered;
    }

    private static SpendReviewExample ToExample(BankTransaction txn) => new()
    {
        Date = txn.PostedDate,
        Amount = txn.Amount,
        Name = txn.Name,
        MerchantName = txn.MerchantName
    };

    private static int PickIncomeCategoryId(
        List<Category> categories,
        string? categoryPrimary,
        string? categoryDetailed)
    {
        var income = categories.FirstOrDefault(c => c.Type == BudgetApp.Core.Enums.CategoryType.Income);
        if (income != null)
            return income.Id;
        return PickCategoryId(categories, categoryPrimary, categoryDetailed, "Monthly");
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
            case MissingIncomeCluster missingIncome:
                missingIncome.Finding.Dismissed = true;
                break;
            case IncomeDriftCluster incomeDrift:
                incomeDrift.Finding.Dismissed = true;
                break;
            case StaleIncomeCluster staleIncome:
                staleIncome.Finding.Dismissed = true;
                break;
            case MissingTransferCluster missingTransfer:
                missingTransfer.Finding.Dismissed = true;
                break;
            case TransferDriftCluster transferDrift:
                transferDrift.Finding.Dismissed = true;
                break;
            case StaleTransferCluster staleTransfer:
                staleTransfer.Finding.Dismissed = true;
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

        if (kind is SpendReviewKinds.IncomeDrift or SpendReviewKinds.IncomeStale)
        {
            if (draft.IncomeId is int incomeId && incomeId > 0)
                return IncomeTransferReviewRules.ItemKey(incomeId);
            if (!string.IsNullOrWhiteSpace(draft.TargetKey))
                return SpendReviewRules.NormalizeKey(draft.TargetKey);
            throw new ArgumentException("Income drift and stale dismissals require incomeId or targetKey.");
        }

        if (kind is SpendReviewKinds.TransferDrift or SpendReviewKinds.TransferStale)
        {
            if (draft.TransferId is int transferId && transferId > 0)
                return IncomeTransferReviewRules.ItemKey(transferId);
            if (!string.IsNullOrWhiteSpace(draft.TargetKey))
                return SpendReviewRules.NormalizeKey(draft.TargetKey);
            throw new ArgumentException("Transfer drift and stale dismissals require transferId or targetKey.");
        }

        var key = SpendReviewRules.NormalizeKey(draft.TargetKey);
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("targetKey is required for Merchant, Category, Income, and Transfer dismissals.");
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
    private sealed record MissingIncomeCluster(MissingIncomeFinding Finding);
    private sealed record IncomeDriftCluster(IncomeDriftFinding Finding);
    private sealed record StaleIncomeCluster(StaleIncomeFinding Finding);
    private sealed record MissingTransferCluster(MissingTransferFinding Finding);
    private sealed record TransferDriftCluster(TransferDriftFinding Finding);
    private sealed record StaleTransferCluster(StaleTransferFinding Finding);
}
