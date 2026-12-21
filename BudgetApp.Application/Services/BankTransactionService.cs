using BudgetApp.Application.DTOs;
using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

public class BankTransactionService : IBankTransactionService
{
    public const int MaxBatch = 1000;
    public const int MaxList = 1000;
    public const int DefaultList = 200;

    public const int DefaultCategoryLookbackDays = ReviewWindowRules.DefaultDays;
    public const int MaxCategoryWindowDays = ReviewWindowRules.MaxDays;

    private readonly IUnitOfWork _unitOfWork;
    private readonly IPlanContextService _planContext;

    public BankTransactionService(IUnitOfWork unitOfWork, IPlanContextService planContext)
    {
        _unitOfWork = unitOfWork;
        _planContext = planContext;
    }

    public async Task<IngestResult> IngestAsync(IReadOnlyList<BankTransactionDraft> transactions, int removePendingOlderThanDays)
    {
        if (transactions.Count > MaxBatch)
            throw new ArgumentException($"At most {MaxBatch} transactions per call.");
        if (removePendingOlderThanDays < 0 || removePendingOlderThanDays > 3650)
            throw new ArgumentException("removePendingOlderThanDays must be between 0 and 3650.");

        var drafts = transactions.Select(Normalize).ToList();
        var accountIds = drafts.Where(d => d.AccountId != null).Select(d => d.AccountId!.Value).Distinct().ToList();
        if (accountIds.Count > 0)
        {
            var accounts = (await _unitOfWork.Accounts.GetAllAsync())
                .Where(a => a.BudgetPlanId == null)
                .Select(a => a.Id)
                .ToHashSet();
            foreach (var draft in drafts)
            {
                if (draft.AccountId is int accountId && !accounts.Contains(accountId))
                    throw new ArgumentException(
                        $"Account {accountId} on transaction '{draft.ProviderTxnId}' is not in this workspace.");
            }
        }

        var now = DateTime.UtcNow;
        var cutoff = now.AddDays(-removePendingOlderThanDays);
        var existing = (await _unitOfWork.BankTransactions.GetAllAsync())
            .ToDictionary(t => t.ProviderTxnId, StringComparer.Ordinal);
        var result = new IngestResult();

        foreach (var draft in drafts)
        {
            if (!existing.TryGetValue(draft.ProviderTxnId, out var row))
            {
                row = new BankTransaction
                {
                    ProviderTxnId = draft.ProviderTxnId,
                    ProviderAccountId = draft.ProviderAccountId,
                    AccountId = draft.AccountId,
                    PostedDate = draft.PostedDate,
                    Amount = draft.Amount,
                    Name = draft.Name,
                    MerchantName = draft.MerchantName,
                    CategoryPrimary = draft.CategoryPrimary,
                    CategoryDetailed = draft.CategoryDetailed,
                    Pending = draft.Pending,
                    FirstSeenUtc = now,
                    LastSeenUtc = now
                };
                await _unitOfWork.BankTransactions.AddAsync(row);
                existing[row.ProviderTxnId] = row;
                result.Inserted++;
                continue;
            }

            row.LastSeenUtc = now;
            if (Same(row, draft))
            {
                result.Unchanged++;
                continue;
            }

            row.ProviderAccountId = draft.ProviderAccountId;
            row.AccountId = draft.AccountId;
            row.PostedDate = draft.PostedDate;
            row.Amount = draft.Amount;
            row.Name = draft.Name;
            row.MerchantName = draft.MerchantName;
            row.CategoryPrimary = draft.CategoryPrimary;
            row.CategoryDetailed = draft.CategoryDetailed;
            row.Pending = draft.Pending;
            result.Updated++;
        }

        var matchedTxnIds = (await _unitOfWork.TransactionMatches.GetAllAsync())
            .Select(m => m.BankTransactionId)
            .ToHashSet();
        foreach (var row in existing.Values)
        {
            if (!row.Pending || row.LastSeenUtc >= cutoff || matchedTxnIds.Contains(row.Id))
                continue;
            await _unitOfWork.BankTransactions.DeleteAsync(row);
        }

        await _unitOfWork.SaveChangesAsync();
        return result;
    }

    public async Task<IReadOnlyList<BankTransactionDto>> ListAsync(
        DateOnly? from,
        DateOnly? to,
        int? accountId,
        bool? pending,
        bool? matched,
        int limit,
        string? category = null,
        string? merchant = null,
        int offset = 0)
    {
        if (limit < 1 || limit > MaxList)
            throw new ArgumentException($"limit must be between 1 and {MaxList}.");
        if (offset < 0)
            throw new ArgumentException("offset must be zero or greater.");
        if (from is DateOnly start && to is DateOnly end && end < start)
            throw new ArgumentException("from cannot be after to.");

        var rows = (await _unitOfWork.BankTransactions.GetAllAsync()).AsEnumerable();
        if (from is DateOnly fromDate)
            rows = rows.Where(t => t.PostedDate >= fromDate);
        if (to is DateOnly toDate)
            rows = rows.Where(t => t.PostedDate <= toDate);
        if (accountId is int id)
            rows = rows.Where(t => t.AccountId == id);
        if (pending is bool isPending)
            rows = rows.Where(t => t.Pending == isPending);
        if (!string.IsNullOrWhiteSpace(category))
            rows = rows.Where(t => SpendReviewRules.MatchesCategoryFilter(t.CategoryPrimary, t.CategoryDetailed, category));
        if (!string.IsNullOrWhiteSpace(merchant))
            rows = rows.Where(t => SpendReviewRules.MatchesMerchantFilter(t.MerchantName, t.Name, merchant));

        var listed = rows
            .OrderByDescending(t => t.PostedDate)
            .ThenByDescending(t => t.Id)
            .ToList();

        var active = (await _unitOfWork.TransactionMatches.GetAllAsync())
            .Where(m => MatchStatuses.IsActive(m.Status))
            .GroupBy(m => m.BankTransactionId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(m => m.Id).First());

        if (matched == true)
            listed = listed.Where(t => active.ContainsKey(t.Id)).ToList();
        else if (matched == false)
            listed = listed.Where(t => !active.ContainsKey(t.Id)).ToList();

        var expenses = (await _unitOfWork.Expenses.GetAllAsync()).ToDictionary(e => e.Id);
        return listed.Skip(offset).Take(limit).Select(row =>
        {
            active.TryGetValue(row.Id, out var match);
            return ToDto(row, match, expenses);
        }).ToList();
    }

    public async Task<BankTransactionCategoryAudit> GetCategoryAuditAsync(BankTransactionCategoryQuery query)
    {
        EnsureRealBudget();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var window = ReviewWindowRules.Resolve(new ReviewWindowRules.Request
        {
            Days = query.Days,
            StartDate = query.StartDate,
            EndDate = query.EndDate,
            From = query.From,
            To = query.To
        }, today);
        var windowStart = window.Start;
        var windowEnd = window.End;
        var earliest = await _unitOfWork.BankTransactions.GetEarliestPostedDateAsync();
        var scalingDays = ReviewWindowRules.EffectiveDays(windowStart, windowEnd, earliest);

        var accounts = (await _unitOfWork.Accounts.GetAllAsync()).ToList();
        var cardIds = accounts.OfType<CreditCardAccount>().Select(a => a.Id).ToHashSet();
        var liveExpenses = (await _unitOfWork.Expenses.GetAllAsync())
            .Where(e => e.BudgetPlanId == null && SpendReviewRules.IsCurrent(e, today))
            .ToList();

        var transactions = (await _unitOfWork.BankTransactions.GetInRangeAsync(
                windowStart, windowEnd, query.AccountId))
            .Where(t => query.IncludeExcluded
                || !SpendReviewRules.IsExcludedOutflow(t, t.AccountId is int acct && cardIds.Contains(acct)))
            .ToList();

        var categories = transactions
            .GroupBy(t => SpendReviewRules.CategoryKey(t.CategoryPrimary, t.CategoryDetailed))
            .Select(group => BuildCategory(group.ToList(), liveExpenses, scalingDays, today))
            .OrderByDescending(c => c.TotalSpend)
            .ThenBy(c => c.Category, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var merchantKeys = transactions
            .Select(t => MerchantGroupKey(t))
            .Distinct(StringComparer.Ordinal)
            .Count();

        return new BankTransactionCategoryAudit
        {
            WindowStart = windowStart,
            WindowEnd = windowEnd,
            WindowDays = window.WindowDays,
            EarliestTransactionDate = earliest,
            EffectiveDays = scalingDays,
            CategoryCount = categories.Count,
            TotalSpend = TransactionMatchRules.RoundMoney(categories.Sum(c => c.TotalSpend)),
            TotalTransactionCount = transactions.Count,
            UniqueMerchantCount = merchantKeys,
            Categories = categories
        };
    }

    public static (DateOnly Start, DateOnly End) ResolveCategoryWindow(DateOnly? from, DateOnly? to, DateOnly today)
    {
        var window = ReviewWindowRules.Resolve(new ReviewWindowRules.Request
        {
            From = from,
            To = to
        }, today);
        return (window.Start, window.End);
    }

    internal static BankTransactionDto ToDto(
        BankTransaction row,
        TransactionMatch? match,
        IReadOnlyDictionary<int, Expense> expenses)
    {
        var dto = new BankTransactionDto
        {
            Id = row.Id,
            ProviderTxnId = row.ProviderTxnId,
            ProviderAccountId = row.ProviderAccountId,
            AccountId = row.AccountId,
            Date = row.PostedDate,
            Amount = row.Amount,
            Name = row.Name,
            MerchantName = row.MerchantName,
            CategoryPrimary = row.CategoryPrimary,
            CategoryDetailed = row.CategoryDetailed,
            Pending = row.Pending,
            FirstSeenUtc = row.FirstSeenUtc,
            LastSeenUtc = row.LastSeenUtc
        };
        if (match != null)
            dto.Match = TransactionMatchService.ToItem(match, row, expenses.GetValueOrDefault(match.ItemId), budgetedAmount: null);
        return dto;
    }

    private static BankTransactionDraft Normalize(BankTransactionDraft draft)
    {
        var providerTxnId = draft.ProviderTxnId?.Trim() ?? "";
        if (providerTxnId.Length == 0)
            throw new ArgumentException("providerTxnId is required.");
        if (providerTxnId.Length > 128)
            throw new ArgumentException($"providerTxnId '{providerTxnId}' is longer than 128 characters.");
        if (draft.PostedDate == default)
            throw new ArgumentException($"Transaction '{providerTxnId}' is missing a date.");
        if (draft.AccountId is <= 0)
            throw new ArgumentException($"Account id on transaction '{providerTxnId}' must be a positive integer.");

        var name = draft.Name?.Trim() ?? "";
        if (name.Length == 0)
            throw new ArgumentException($"Transaction '{providerTxnId}' is missing a name.");
        if (name.Length > 500)
            throw new ArgumentException($"Transaction '{providerTxnId}' name is longer than 500 characters.");

        return draft with
        {
            ProviderTxnId = providerTxnId,
            ProviderAccountId = TrimTo(draft.ProviderAccountId, 128) ?? "",
            Name = name,
            MerchantName = TrimTo(draft.MerchantName, 200),
            CategoryPrimary = TrimTo(draft.CategoryPrimary, 100),
            CategoryDetailed = TrimTo(draft.CategoryDetailed, 200)
        };
    }

    private static string? TrimTo(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var trimmed = value.Trim();
        if (trimmed.Length > max)
            throw new ArgumentException($"A bank transaction field is longer than {max} characters.");
        return trimmed;
    }

    private static BankTransactionCategoryGroup BuildCategory(
        List<BankTransaction> rows,
        List<Expense> liveExpenses,
        int lookbackDays,
        DateOnly asOf)
    {
        var ordered = rows.OrderByDescending(t => t.PostedDate).ThenByDescending(t => t.Id).ToList();
        var representative = ordered
            .GroupBy(t => (t.CategoryPrimary ?? "", t.CategoryDetailed ?? ""))
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key.Item2, StringComparer.OrdinalIgnoreCase)
            .First()
            .First();
        var total = TransactionMatchRules.RoundMoney(rows.Sum(t => SpendReviewRules.OutflowSpend(t.Amount)));
        var merchants = rows
            .GroupBy(MerchantGroupKey)
            .Select(BuildMerchant)
            .OrderByDescending(m => m.TotalSpend)
            .ThenBy(m => m.MerchantName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var covering = liveExpenses
            .Where(expense => SpendReviewRules.CoversCategory(
                expense, rows, representative.CategoryPrimary, representative.CategoryDetailed, asOf))
            .OrderBy(expense => expense.Id)
            .ToList();

        return new BankTransactionCategoryGroup
        {
            Category = SpendReviewRules.CategoryLabel(representative.CategoryPrimary, representative.CategoryDetailed),
            CategoryPrimary = representative.CategoryPrimary,
            CategoryDetailed = representative.CategoryDetailed,
            TotalSpend = total,
            MonthlyEquivalent = SpendReviewRules.MonthlyEquivalent(total, lookbackDays),
            TransactionCount = rows.Count,
            UniqueMerchantCount = merchants.Count,
            IsCovered = covering.Count > 0,
            CoveredByExpenseIds = covering.Select(e => e.Id).ToList(),
            CoveredByExpenseNames = covering.Select(e => e.Name).ToList(),
            Merchants = merchants
        };
    }

    private static BankTransactionMerchantGroup BuildMerchant(IGrouping<string, BankTransaction> group)
    {
        var rows = group.OrderBy(t => t.PostedDate).ThenBy(t => t.Id).ToList();
        var total = TransactionMatchRules.RoundMoney(rows.Sum(t => SpendReviewRules.OutflowSpend(t.Amount)));
        var latest = rows.OrderByDescending(t => t.PostedDate).ThenByDescending(t => t.Id).First();
        return new BankTransactionMerchantGroup
        {
            MerchantName = DisplayName(rows),
            SampleRawName = latest.Name,
            TransactionCount = rows.Count,
            TotalSpend = total,
            AverageAmount = TransactionMatchRules.RoundMoney(total / rows.Count),
            FirstSeen = rows[0].PostedDate,
            LastSeen = rows[^1].PostedDate
        };
    }

    private static string MerchantGroupKey(BankTransaction txn)
    {
        var key = SpendReviewRules.MerchantKey(txn.MerchantName, txn.Name);
        return string.IsNullOrWhiteSpace(key) ? SpendReviewRules.NormalizeKey(txn.Name) : key;
    }

    private static string DisplayName(List<BankTransaction> rows)
    {
        var merchant = rows.Select(t => t.MerchantName).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        if (!string.IsNullOrWhiteSpace(merchant))
            return merchant.Trim();
        return TransactionMatchRules.CleanDescriptor(rows[0].Name) ?? rows[0].Name;
    }

    private void EnsureRealBudget()
    {
        if (_planContext.IsViewingPlan)
            throw new ArgumentException(
                "Bank transaction category audit runs against the real budget. Omit X-Budget-Plan or send real.");
    }

    private static bool Same(BankTransaction row, BankTransactionDraft draft) =>
        row.ProviderAccountId == draft.ProviderAccountId
        && row.AccountId == draft.AccountId
        && row.PostedDate == draft.PostedDate
        && row.Amount == draft.Amount
        && row.Name == draft.Name
        && row.MerchantName == draft.MerchantName
        && row.CategoryPrimary == draft.CategoryPrimary
        && row.CategoryDetailed == draft.CategoryDetailed
        && row.Pending == draft.Pending;
}
