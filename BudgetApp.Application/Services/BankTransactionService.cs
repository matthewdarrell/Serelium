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

    private readonly IUnitOfWork _unitOfWork;

    public BankTransactionService(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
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
        int limit)
    {
        if (limit < 1 || limit > MaxList)
            throw new ArgumentException($"limit must be between 1 and {MaxList}.");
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
        return listed.Take(limit).Select(row =>
        {
            active.TryGetValue(row.Id, out var match);
            return ToDto(row, match, expenses);
        }).ToList();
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
