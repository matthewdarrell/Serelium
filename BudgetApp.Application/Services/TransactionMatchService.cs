using BudgetApp.Application.DTOs;
using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

/// <summary>
/// Matches posted bank charges to real-budget expense occurrences and checks them off
/// with the existing skip mechanism. Plan context is rejected: overlays are not a
/// source of truth for what the bank actually charged.
/// </summary>
public class TransactionMatchService : ITransactionMatchService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IPlanContextService _planContext;
    private readonly IProjectionService _projection;

    public TransactionMatchService(
        IUnitOfWork unitOfWork,
        IPlanContextService planContext,
        IProjectionService projection)
    {
        _unitOfWork = unitOfWork;
        _planContext = planContext;
        _projection = projection;
    }

    public async Task<MatchRunResult> MatchAsync(DateOnly from, DateOnly to, bool dryRun)
    {
        EnsureRealBudget();
        if (to < from)
            throw new ArgumentException("from cannot be after to.");
        if (to.DayNumber - from.DayNumber > 120)
            throw new ArgumentException("Date range cannot exceed 120 days.");

        var expenses = (await _unitOfWork.Expenses.GetAllAsync())
            .Where(e => e.IsActive && e.PaymentAccountId != null && e.BudgetPlanId == null)
            .ToList();
        var transactions = (await _unitOfWork.BankTransactions.GetAllAsync()).ToList();
        var txnById = transactions.ToDictionary(t => t.Id);
        var matches = (await _unitOfWork.TransactionMatches.GetAllAsync()).ToList();
        var exceptions = (await _unitOfWork.RecurringItemExceptions.GetActiveExceptionsAsync()).ToList();

        var active = matches.Where(m => MatchStatuses.IsActive(m.Status)).ToList();
        var takenTxns = active.Select(m => m.BankTransactionId).ToHashSet();
        var takenOcc = active
            .Where(m => m.ItemType == "Expense")
            .Select(m => (m.ItemId, m.OccurrenceDate))
            .ToHashSet();
        var blocked = matches
            .Where(m => m.Status is MatchStatuses.Rejected or MatchStatuses.Undone)
            .Select(m => (m.BankTransactionId, m.ItemId, m.OccurrenceDate))
            .ToHashSet();

        var openTxns = transactions
            .Where(t => !t.Pending && t.Amount < 0 && t.AccountId != null
                && t.PostedDate >= from && t.PostedDate <= to
                && !takenTxns.Contains(t.Id))
            .ToList();

        var occurrenceWindowStart = from.AddDays(-7).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var occurrenceWindowEnd = to.AddDays(5).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        // A locked occurrence is compared at its locked amount and on its locked payment day.
        // Occurrence stays the scheduled day: the match and the skip key on it.
        var occurrences = expenses.ToDictionary(
            e => e.Id,
            e => ResolveOccurrences(e, exceptions, occurrenceWindowStart, occurrenceWindowEnd));

        var candidates = new List<Candidate>();
        foreach (var txn in openTxns)
        {
            var windowStart = txn.PostedDate.AddDays(-7);
            var windowEnd = txn.PostedDate.AddDays(5);
            foreach (var expense in expenses)
            {
                if (expense.PaymentAccountId != txn.AccountId)
                    continue;
                var score = TransactionMatchRules.ScoreName(expense.Name, txn.Name, txn.MerchantName);
                var alias = TransactionMatchRules.HasAliasHit(expense.MatchAlias, txn.Name, txn.MerchantName);
                var charge = TransactionMatchRules.Charge(txn.Amount);
                foreach (var (occurrence, paymentDay, expected) in occurrences[expense.Id])
                {
                    if (paymentDay < windowStart || paymentDay > windowEnd)
                        continue;
                    if (takenOcc.Contains((expense.Id, occurrence)))
                        continue;
                    if (blocked.Contains((txn.Id, expense.Id, occurrence)))
                        continue;

                    var decision = TransactionMatchRules.Classify(
                        expense.AmountPolicy, expected, charge, score, alias);
                    if (decision == null)
                        continue;

                    candidates.Add(new Candidate(
                        txn, expense, occurrence, decision.Kind, decision.Status,
                        score, TransactionMatchRules.RoundMoney(charge - expected),
                        decision.Note, expected, paymentDay));
                }
            }
        }

        var chosen = Assign(candidates);
        var updates = new List<PendingUpdate>();
        var proposals = new List<AmountProposalDto>();
        PlanAmountChanges(expenses, matches, txnById, chosen, updates, proposals, dryRun);

        if (!dryRun)
            await PersistAsync(chosen, updates, txnById);

        var applied = new List<MatchItemDto>();
        var proposed = new List<MatchItemDto>();
        foreach (var match in chosen.OrderBy(c => c.Occurrence).ThenBy(c => c.Expense.Name))
        {
            var item = ToItem(match, dryRun);
            if (match.Status == MatchStatuses.Applied)
                applied.Add(item);
            else
                proposed.Add(item);
        }

        var assignedTxns = chosen.Select(c => c.Txn.Id).ToHashSet();
        var assignedOcc = chosen.Select(c => (c.Expense.Id, c.Occurrence)).ToHashSet();
        var unmatchedTransactions = transactions.Count(t =>
            !t.Pending && t.Amount < 0 && t.AccountId != null
            && t.PostedDate >= from && t.PostedDate <= to
            && !takenTxns.Contains(t.Id)
            && !assignedTxns.Contains(t.Id));

        return new MatchRunResult
        {
            DryRun = dryRun,
            From = from,
            To = to,
            Applied = applied,
            Proposed = proposed,
            AmountUpdates = updates.Select(u => u.ToDto()).OrderBy(u => u.ExpenseId).ToList(),
            AmountProposals = proposals.OrderBy(p => p.ExpenseId).ToList(),
            UnmatchedTransactionCount = unmatchedTransactions,
            UnmatchedOccurrences = UnmatchedOccurrences(expenses, exceptions, from, to, takenOcc, assignedOcc)
        };
    }

    public async Task<IReadOnlyList<MatchItemDto>> ListAsync(string? status, DateOnly? from, DateOnly? to)
    {
        string? canonical = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            canonical = MatchStatuses.Canonical(status)
                ?? throw new ArgumentException("Status must be Applied, Proposed, Rejected, or Undone.");
        }
        if (from is DateOnly start && to is DateOnly end && end < start)
            throw new ArgumentException("from cannot be after to.");

        var txns = (await _unitOfWork.BankTransactions.GetAllAsync()).ToDictionary(t => t.Id);
        var expenses = (await _unitOfWork.Expenses.GetAllAsync()).ToDictionary(e => e.Id);
        var rows = (await _unitOfWork.TransactionMatches.GetAllAsync()).AsEnumerable();
        if (canonical != null)
            rows = rows.Where(m => m.Status == canonical);
        if (from is DateOnly fromDate)
            rows = rows.Where(m => m.OccurrenceDate >= fromDate);
        if (to is DateOnly toDate)
            rows = rows.Where(m => m.OccurrenceDate <= toDate);

        return rows
            .OrderByDescending(m => m.OccurrenceDate)
            .ThenByDescending(m => m.Id)
            .Select(m => ToItem(m, txns.GetValueOrDefault(m.BankTransactionId), expenses.GetValueOrDefault(m.ItemId), null))
            .ToList();
    }

    public async Task<MatchItemDto?> GetAsync(int id)
    {
        var match = await _unitOfWork.TransactionMatches.GetByIdAsync(id);
        if (match == null)
            return null;
        var txn = await _unitOfWork.BankTransactions.GetByIdAsync(match.BankTransactionId);
        var expense = await _unitOfWork.Expenses.GetByIdAsync(match.ItemId);
        return ToItem(match, txn, expense, null);
    }

    public async Task<MatchItemDto?> ConfirmAsync(int id, bool updateAmount)
    {
        EnsureRealBudget();
        var match = await _unitOfWork.TransactionMatches.GetByIdAsync(id);
        if (match == null)
            return null;
        if (match.Status != MatchStatuses.Proposed)
            throw new InvalidOperationException("Only a proposed match can be confirmed.");

        var txn = await _unitOfWork.BankTransactions.GetByIdAsync(match.BankTransactionId)
            ?? throw new InvalidOperationException("The bank transaction for this match is missing.");
        var expense = await _unitOfWork.Expenses.GetByIdAsync(match.ItemId)
            ?? throw new InvalidOperationException("The expense for this match is missing.");

        var amountDiffers = string.Equals(match.Note, TransactionMatchRules.AmountDiffersNote, StringComparison.Ordinal);
        if (updateAmount && !amountDiffers)
            throw new InvalidOperationException("updateAmount applies only to an amount-differs proposal.");

        if (!HasNameSignal(match))
        {
            var fragment = TransactionMatchRules.DescriptorFragment(txn.MerchantName, txn.Name);
            expense.MatchAlias = TransactionMatchRules.AppendAlias(expense.MatchAlias, fragment);
        }

        if (updateAmount)
        {
            var charge = TransactionMatchRules.RoundMoney(TransactionMatchRules.Charge(txn.Amount));
            await WriteAmountAsync(expense, charge, AmountHistorySources.ProposalAccepted, txn.Id.ToString());
        }

        match.RecurringItemExceptionId = await ApplySkipAsync(expense.Id, match.OccurrenceDate, $"auto-match {txn.ProviderTxnId}");
        match.Status = MatchStatuses.Applied;
        match.UpdatedUtc = DateTime.UtcNow;
        await _unitOfWork.SaveChangesAsync();
        return ToItem(match, txn, expense, null);
    }

    public async Task<MatchItemDto?> RejectAsync(int id)
    {
        EnsureRealBudget();
        var match = await _unitOfWork.TransactionMatches.GetByIdAsync(id);
        if (match == null)
            return null;
        if (match.Status != MatchStatuses.Proposed)
            throw new InvalidOperationException("Only a proposed match can be rejected.");

        match.Status = MatchStatuses.Rejected;
        match.UpdatedUtc = DateTime.UtcNow;
        await _unitOfWork.SaveChangesAsync();
        return await GetAsync(id);
    }

    public async Task<MatchItemDto?> UndoAsync(int id)
    {
        EnsureRealBudget();
        var match = await _unitOfWork.TransactionMatches.GetByIdAsync(id);
        if (match == null)
            return null;
        if (match.Status != MatchStatuses.Applied)
            throw new InvalidOperationException("Only an applied match can be undone.");

        if (match.RecurringItemExceptionId != null)
        {
            await _projection.UnskipProjectedItemAsync(
                "Expense", match.ItemId, ToUtc(match.OccurrenceDate), null);
        }

        match.Status = MatchStatuses.Undone;
        match.UpdatedUtc = DateTime.UtcNow;
        await _unitOfWork.SaveChangesAsync();
        return await GetAsync(id);
    }

    public async Task<MatchItemDto> LinkManuallyAsync(int bankTransactionId, int expenseId, DateOnly occurrenceDate)
    {
        EnsureRealBudget();
        if (occurrenceDate == default)
            throw new ArgumentException("Occurrence date is required.");

        var txn = await _unitOfWork.BankTransactions.GetByIdAsync(bankTransactionId)
            ?? throw new InvalidOperationException("Bank transaction was not found in this workspace.");
        var expense = await _unitOfWork.Expenses.GetByIdAsync(expenseId)
            ?? throw new InvalidOperationException("Expense was not found in this workspace.");
        if (txn.Pending)
            throw new InvalidOperationException("Pending transactions cannot be matched.");
        if (!expense.IsActive)
            throw new InvalidOperationException("Inactive expenses cannot be matched.");

        var existing = (await _unitOfWork.TransactionMatches.GetAllAsync()).ToList();
        if (existing.Any(m => m.BankTransactionId == txn.Id && MatchStatuses.IsActive(m.Status)))
            throw new InvalidOperationException("That transaction already has a match.");
        if (existing.Any(m => m.ItemType == "Expense" && m.ItemId == expense.Id
                && m.OccurrenceDate == occurrenceDate && MatchStatuses.IsActive(m.Status)))
            throw new InvalidOperationException("That occurrence already has a match.");

        var charge = TransactionMatchRules.Charge(txn.Amount);
        var expected = await ExpectedAmountAsync(expense, occurrenceDate);
        var now = DateTime.UtcNow;
        var match = new TransactionMatch
        {
            BankTransactionId = txn.Id,
            ItemType = "Expense",
            ItemId = expense.Id,
            OccurrenceDate = occurrenceDate,
            MatchKind = MatchKinds.Manual,
            NameScore = TransactionMatchRules.ScoreName(expense.Name, txn.Name, txn.MerchantName),
            AmountDelta = TransactionMatchRules.RoundMoney(charge - expected),
            Status = MatchStatuses.Applied,
            Note = "manual",
            CreatedUtc = now,
            UpdatedUtc = now,
            RecurringItemExceptionId = await ApplySkipAsync(expense.Id, occurrenceDate, $"manual-match {txn.ProviderTxnId}")
        };
        await _unitOfWork.TransactionMatches.AddAsync(match);
        await _unitOfWork.SaveChangesAsync();
        return ToItem(match, txn, expense, null);
    }

    public async Task<IReadOnlyList<ExpenseAmountHistoryDto>?> GetAmountHistoryAsync(int expenseId)
    {
        var expense = await _unitOfWork.Expenses.GetByIdAsync(expenseId);
        if (expense == null)
            return null;

        return (await _unitOfWork.ExpenseAmountHistory.GetAllAsync())
            .Where(h => h.ExpenseId == expenseId)
            .OrderByDescending(h => h.CreatedUtc)
            .ThenByDescending(h => h.Id)
            .Select(h => new ExpenseAmountHistoryDto
            {
                Id = h.Id,
                ExpenseId = h.ExpenseId,
                OldAmount = h.OldAmount,
                NewAmount = h.NewAmount,
                Source = h.Source,
                BankTransactionIds = h.BankTransactionIds,
                CreatedUtc = h.CreatedUtc
            })
            .ToList();
    }

    public async Task RecordManualAmountChangeAsync(int expenseId, decimal oldAmount, decimal newAmount)
    {
        if (_planContext.IsViewingPlan || oldAmount == newAmount)
            return;

        var expense = await _unitOfWork.Expenses.GetByIdAsync(expenseId);
        if (expense == null || expense.BudgetPlanId != null)
            return;

        await _unitOfWork.ExpenseAmountHistory.AddAsync(new ExpenseAmountHistory
        {
            ExpenseId = expenseId,
            OldAmount = oldAmount,
            NewAmount = newAmount,
            Source = AmountHistorySources.Manual,
            BankTransactionIds = "",
            CreatedUtc = DateTime.UtcNow
        });
        await _unitOfWork.SaveChangesAsync();
    }

    private async Task PersistAsync(
        List<Candidate> chosen,
        List<PendingUpdate> updates,
        IReadOnlyDictionary<int, BankTransaction> txnById)
    {
        var now = DateTime.UtcNow;
        foreach (var match in chosen.Where(c => c.Status == MatchStatuses.Applied))
            match.ExceptionId = await ApplySkipAsync(match.Expense.Id, match.Occurrence, $"auto-match {match.Txn.ProviderTxnId}");

        foreach (var update in updates)
        {
            foreach (var prior in update.PriorsToApply)
            {
                var providerId = txnById.GetValueOrDefault(prior.BankTransactionId)?.ProviderTxnId
                    ?? prior.BankTransactionId.ToString();
                prior.RecurringItemExceptionId = await ApplySkipAsync(
                    prior.ItemId, prior.OccurrenceDate, $"auto-match {providerId}");
            }

            update.Expense.Amount = update.NewAmount;
            update.Expense.UpdatedDate = now;
            await _unitOfWork.ExpenseAmountHistory.AddAsync(new ExpenseAmountHistory
            {
                ExpenseId = update.Expense.Id,
                OldAmount = update.OldAmount,
                NewAmount = update.NewAmount,
                Source = AmountHistorySources.AutoUpdate,
                BankTransactionIds = string.Join(',', update.TransactionIds),
                CreatedUtc = now
            });
        }

        foreach (var match in chosen)
        {
            var entity = new TransactionMatch
            {
                BankTransactionId = match.Txn.Id,
                ItemType = "Expense",
                ItemId = match.Expense.Id,
                OccurrenceDate = match.Occurrence,
                MatchKind = match.Kind,
                NameScore = match.NameScore,
                AmountDelta = match.AmountDelta,
                RecurringItemExceptionId = match.ExceptionId,
                Status = match.Status,
                Note = match.Note,
                CreatedUtc = now,
                UpdatedUtc = now
            };
            await _unitOfWork.TransactionMatches.AddAsync(entity);
            match.Saved = entity;
        }

        await _unitOfWork.SaveChangesAsync();
    }

    // Returns the exception id when this match created the skip or turned a lock into it, so undo
    // brings the occurrence back. A skip that was already there is the user's and stays on undo.
    private async Task<int?> ApplySkipAsync(int expenseId, DateOnly occurrence, string reason)
    {
        var when = ToUtc(occurrence);
        var existing = await FindExpenseExceptionAsync(expenseId, when);
        var wasLock = existing?.IsLock == true;
        await _projection.SkipProjectedItemAsync("Expense", expenseId, when, null, reason);
        if (existing != null)
            return wasLock ? existing.Id : null;

        var created = await FindExpenseExceptionAsync(expenseId, when);
        return created?.Id;
    }

    private async Task<RecurringItemException?> FindExpenseExceptionAsync(int expenseId, DateTime when) =>
        (await _unitOfWork.RecurringItemExceptions.GetExceptionsByItemAsync("Expense", expenseId))
            .Where(e => e.SkipDate.Date == when.Date)
            .OrderBy(e => e.AccountId == null ? 0 : 1)
            .FirstOrDefault();

    private static List<(DateOnly Occurrence, DateOnly PaymentDay, decimal Amount)> ResolveOccurrences(
        Expense expense,
        IEnumerable<RecurringItemException> exceptions,
        DateTime windowStart,
        DateTime windowEnd) =>
        OccurrenceOverrides.Resolve(
                "Expense", expense.Id, expense.StartDate, expense.EndDate, expense.Frequency, expense.FrequencyInterval,
                windowStart, windowEnd, exceptions)
            .Select(o => (
                DateOnly.FromDateTime(o.ScheduledDate),
                DateOnly.FromDateTime(o.PaymentDate),
                o.AmountOr(expense.Amount)))
            .DistinctBy(o => o.Item1)
            .ToList();

    private async Task<decimal> ExpectedAmountAsync(Expense expense, DateOnly occurrence)
    {
        var existing = await FindExpenseExceptionAsync(expense.Id, ToUtc(occurrence));
        return existing?.AmountOverride ?? expense.Amount;
    }

    private async Task WriteAmountAsync(Expense expense, decimal newAmount, string source, string transactionIds)
    {
        if (expense.Amount == newAmount)
            return;
        var old = expense.Amount;
        expense.Amount = newAmount;
        expense.UpdatedDate = DateTime.UtcNow;
        await _unitOfWork.ExpenseAmountHistory.AddAsync(new ExpenseAmountHistory
        {
            ExpenseId = expense.Id,
            OldAmount = old,
            NewAmount = newAmount,
            Source = source,
            BankTransactionIds = transactionIds,
            CreatedUtc = DateTime.UtcNow
        });
    }

    private void PlanAmountChanges(
        List<Expense> expenses,
        List<TransactionMatch> existing,
        Dictionary<int, BankTransaction> txnById,
        List<Candidate> chosen,
        List<PendingUpdate> updates,
        List<AmountProposalDto> proposals,
        bool dryRun)
    {
        var chosenByExpense = chosen.GroupBy(c => c.Expense.Id).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var expense in expenses.Where(e => e.AmountPolicy == AmountPolicies.Fixed))
        {
            var samples = new List<ChargeSample>();
            foreach (var match in existing.Where(m =>
                m.ItemType == "Expense" && m.ItemId == expense.Id
                && MatchStatuses.IsActive(m.Status)
                && m.MatchKind is MatchKinds.Exact or MatchKinds.Near or MatchKinds.Alias))
            {
                if (!txnById.TryGetValue(match.BankTransactionId, out var txn))
                    continue;
                samples.Add(new ChargeSample(
                    match.OccurrenceDate,
                    TransactionMatchRules.Charge(txn.Amount),
                    match.BankTransactionId,
                    Planned: null,
                    Prior: match));
            }

            if (chosenByExpense.TryGetValue(expense.Id, out var planned))
            {
                foreach (var match in planned.Where(c =>
                    c.Kind is MatchKinds.Exact or MatchKinds.Near or MatchKinds.Alias))
                {
                    samples.Add(new ChargeSample(
                        match.Occurrence,
                        TransactionMatchRules.Charge(match.Txn.Amount),
                        match.Txn.Id,
                        match,
                        Prior: null));
                }
            }

            var distinct = samples
                .GroupBy(s => s.Occurrence)
                .Select(g => g.OrderByDescending(s => s.TransactionId).First())
                .OrderByDescending(s => s.Occurrence)
                .ToList();

            if (!TransactionMatchRules.IsLongCadence(expense.Frequency, expense.FrequencyInterval)
                && distinct.Count >= 2
                && TransactionMatchRules.AreConsecutiveOccurrences(
                    distinct[1].Occurrence, distinct[0].Occurrence, expense.Frequency, expense.FrequencyInterval)
                && Math.Abs(distinct[0].Charge - distinct[1].Charge) <= TransactionMatchRules.ExactTolerance
                && Math.Abs(distinct[0].Charge - expense.Amount) > TransactionMatchRules.ExactTolerance
                && TransactionMatchRules.Relative(expense.Amount, Math.Abs(distinct[0].Charge - expense.Amount))
                    <= TransactionMatchRules.NearProposalRatio)
            {
                var newAmount = TransactionMatchRules.RoundMoney(distinct[0].Charge);
                var ids = new[] { distinct[0].TransactionId, distinct[1].TransactionId }.OrderBy(id => id).ToList();
                var priors = new List<TransactionMatch>();
                Flip(distinct[0], priors, dryRun);
                Flip(distinct[1], priors, dryRun);
                updates.Add(new PendingUpdate(expense, expense.Amount, newAmount, ids, priors));
                continue;
            }

            var latest = LatestCharge(expense, existing, txnById, chosenByExpense);
            if (latest == null)
                continue;
            if (Math.Abs(latest.Value.Charge - expense.Amount) <= TransactionMatchRules.ExactTolerance)
                continue;

            var observed = distinct
                .OrderBy(s => s.Occurrence)
                .Select(s => TransactionMatchRules.RoundMoney(s.Charge))
                .ToList();
            if (observed.Count == 0)
                observed.Add(TransactionMatchRules.RoundMoney(latest.Value.Charge));

            proposals.Add(new AmountProposalDto
            {
                ExpenseId = expense.Id,
                Name = expense.Name,
                CurrentAmount = expense.Amount,
                ObservedAmounts = observed,
                Reason = ProposalReason(expense, latest.Value.Charge)
            });
        }
    }

    private static void Flip(ChargeSample sample, List<TransactionMatch> priors, bool dryRun)
    {
        if (sample.Planned != null
            && sample.Planned.Status == MatchStatuses.Proposed
            && sample.Planned.Note == TransactionMatchRules.AmountDiffersNote)
        {
            sample.Planned.Status = MatchStatuses.Applied;
        }

        if (dryRun || sample.Prior == null)
            return;
        if (sample.Prior.Status == MatchStatuses.Proposed
            && sample.Prior.Note == TransactionMatchRules.AmountDiffersNote)
        {
            sample.Prior.Status = MatchStatuses.Applied;
            sample.Prior.UpdatedUtc = DateTime.UtcNow;
            priors.Add(sample.Prior);
        }
    }

    private static (decimal Charge, int TransactionId)? LatestCharge(
        Expense expense,
        List<TransactionMatch> existing,
        Dictionary<int, BankTransaction> txnById,
        Dictionary<int, List<Candidate>> chosenByExpense)
    {
        var samples = new List<(DateOnly Occurrence, decimal Charge, int TransactionId)>();
        foreach (var match in existing.Where(m =>
            m.ItemType == "Expense" && m.ItemId == expense.Id && MatchStatuses.IsActive(m.Status)))
        {
            if (txnById.TryGetValue(match.BankTransactionId, out var txn))
                samples.Add((match.OccurrenceDate, TransactionMatchRules.Charge(txn.Amount), txn.Id));
        }

        if (chosenByExpense.TryGetValue(expense.Id, out var planned))
        {
            foreach (var match in planned)
                samples.Add((match.Occurrence, TransactionMatchRules.Charge(match.Txn.Amount), match.Txn.Id));
        }

        if (samples.Count == 0)
            return null;
        var latest = samples
            .OrderByDescending(s => s.Occurrence)
            .ThenByDescending(s => s.TransactionId)
            .First();
        return (latest.Charge, latest.TransactionId);
    }

    private static string ProposalReason(Expense expense, decimal charge)
    {
        if (TransactionMatchRules.IsLongCadence(expense.Frequency, expense.FrequencyInterval))
            return "Infrequent schedule (yearly, quarterly, or every 3 months or longer).";
        if (TransactionMatchRules.Relative(expense.Amount, Math.Abs(charge - expense.Amount))
            > TransactionMatchRules.NearProposalRatio)
            return "Latest charge differs by more than 25%.";
        return "Latest charge differs from the budgeted amount.";
    }

    private static List<UnmatchedOccurrenceDto> UnmatchedOccurrences(
        List<Expense> expenses,
        IReadOnlyList<RecurringItemException> exceptions,
        DateOnly from,
        DateOnly to,
        HashSet<(int ItemId, DateOnly Occurrence)> alreadyMatched,
        HashSet<(int ExpenseId, DateOnly Occurrence)> assigned)
    {
        var windowStart = from.AddDays(-5);
        var windowEnd = to.AddDays(-7);
        if (windowStart > windowEnd)
            return new List<UnmatchedOccurrenceDto>();

        var start = windowStart.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var end = windowEnd.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var rows = new List<UnmatchedOccurrenceDto>();
        foreach (var expense in expenses.Where(e =>
            e.AmountPolicy is AmountPolicies.Fixed or AmountPolicies.Unset))
        {
            // Window by payment day; OccurrenceDate stays the scheduled day (the skip key).
            foreach (var occurrence in OccurrenceOverrides.Resolve(
                "Expense", expense.Id, expense.StartDate, expense.EndDate, expense.Frequency, expense.FrequencyInterval,
                start, end, exceptions))
            {
                if (occurrence.IsSkipped)
                    continue;
                var day = DateOnly.FromDateTime(occurrence.ScheduledDate);
                if (alreadyMatched.Contains((expense.Id, day)) || assigned.Contains((expense.Id, day)))
                    continue;

                rows.Add(new UnmatchedOccurrenceDto
                {
                    ExpenseId = expense.Id,
                    Name = expense.Name,
                    OccurrenceDate = day,
                    Amount = occurrence.AmountOr(expense.Amount)
                });
            }
        }

        return rows.OrderBy(r => r.OccurrenceDate).ThenBy(r => r.Name).ToList();
    }

    private static List<Candidate> Assign(List<Candidate> candidates)
    {
        var ordered = candidates
            .OrderBy(c => c.Status == MatchStatuses.Applied ? 0 : 1)
            .ThenBy(c => Math.Abs(c.Txn.PostedDate.DayNumber - c.PaymentDay.DayNumber))
            .ThenBy(c => Math.Abs(c.AmountDelta))
            .ThenByDescending(c => c.NameScore)
            .ThenBy(c => c.Txn.Id)
            .ThenBy(c => c.Expense.Id)
            .ToList();

        var usedTxn = new HashSet<int>();
        var usedOcc = new HashSet<(int, DateOnly)>();
        var chosen = new List<Candidate>();
        foreach (var candidate in ordered)
        {
            if (usedTxn.Contains(candidate.Txn.Id) || usedOcc.Contains((candidate.Expense.Id, candidate.Occurrence)))
                continue;
            usedTxn.Add(candidate.Txn.Id);
            usedOcc.Add((candidate.Expense.Id, candidate.Occurrence));
            chosen.Add(candidate);
        }

        return chosen;
    }

    private static bool HasNameSignal(TransactionMatch match) =>
        match.MatchKind is MatchKinds.Exact or MatchKinds.Near or MatchKinds.Alias
        || match.NameScore >= TransactionMatchRules.NameSignalThreshold;

    private void EnsureRealBudget()
    {
        if (_planContext.IsViewingPlan)
            throw new InvalidOperationException(
                "Bank transaction matching runs against the real budget. Omit X-Budget-Plan or send real.");
    }

    private static DateTime ToUtc(DateOnly date) => date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

    private static MatchItemDto ToItem(Candidate match, bool dryRun) => new()
    {
        MatchId = dryRun ? null : match.Saved?.Id,
        RecurringItemExceptionId = dryRun ? null : match.ExceptionId,
        Transaction = ToRef(match.Txn),
        Expense = new ExpenseRefDto
        {
            Id = match.Expense.Id,
            Name = match.Expense.Name,
            Amount = match.BudgetedAmount,
            AmountPolicy = match.Expense.AmountPolicy
        },
        OccurrenceDate = match.Occurrence,
        Kind = match.Kind,
        Status = match.Status,
        NameScore = match.NameScore,
        AmountDelta = match.AmountDelta,
        Note = match.Note
    };

    internal static MatchItemDto ToItem(TransactionMatch match, BankTransaction? txn, Expense? expense, decimal? budgetedAmount)
    {
        return new MatchItemDto
        {
            MatchId = match.Id,
            RecurringItemExceptionId = match.RecurringItemExceptionId,
            Transaction = txn == null
                ? new BankTxnRefDto { Id = match.BankTransactionId }
                : ToRef(txn),
            Expense = new ExpenseRefDto
            {
                Id = match.ItemId,
                Name = expense?.Name ?? "",
                Amount = budgetedAmount ?? expense?.Amount ?? 0,
                AmountPolicy = expense?.AmountPolicy ?? AmountPolicies.Unset
            },
            OccurrenceDate = match.OccurrenceDate,
            Kind = match.MatchKind,
            Status = match.Status,
            NameScore = match.NameScore,
            AmountDelta = match.AmountDelta,
            Note = match.Note
        };
    }

    private static BankTxnRefDto ToRef(BankTransaction txn) => new()
    {
        Id = txn.Id,
        ProviderTxnId = txn.ProviderTxnId,
        Date = txn.PostedDate,
        Amount = txn.Amount,
        Name = txn.Name,
        MerchantName = txn.MerchantName,
        AccountId = txn.AccountId
    };

    private sealed class Candidate
    {
        public Candidate(
            BankTransaction txn,
            Expense expense,
            DateOnly occurrence,
            string kind,
            string status,
            decimal nameScore,
            decimal amountDelta,
            string? note,
            decimal budgetedAmount,
            DateOnly paymentDay)
        {
            Txn = txn;
            Expense = expense;
            Occurrence = occurrence;
            Kind = kind;
            Status = status;
            NameScore = nameScore;
            AmountDelta = amountDelta;
            Note = note;
            BudgetedAmount = budgetedAmount;
            PaymentDay = paymentDay;
        }

        public BankTransaction Txn { get; }
        public Expense Expense { get; }
        public DateOnly Occurrence { get; }
        public DateOnly PaymentDay { get; }
        public string Kind { get; }
        public string Status { get; set; }
        public decimal NameScore { get; }
        public decimal AmountDelta { get; }
        public string? Note { get; }
        public decimal BudgetedAmount { get; }
        public int? ExceptionId { get; set; }
        public TransactionMatch? Saved { get; set; }
    }

    private sealed record ChargeSample(
        DateOnly Occurrence,
        decimal Charge,
        int TransactionId,
        Candidate? Planned,
        TransactionMatch? Prior);

    private sealed record PendingUpdate(
        Expense Expense,
        decimal OldAmount,
        decimal NewAmount,
        List<int> TransactionIds,
        List<TransactionMatch> PriorsToApply)
    {
        public AmountUpdateDto ToDto() => new()
        {
            ExpenseId = Expense.Id,
            Name = Expense.Name,
            OldAmount = OldAmount,
            NewAmount = NewAmount,
            TransactionIds = TransactionIds
        };
    }
}
