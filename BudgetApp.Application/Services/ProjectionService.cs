using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

public class ProjectionService : IProjectionService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IPlanContextService _planContext;
    private readonly IPlanOverlayService _overlay;

    public ProjectionService(IUnitOfWork unitOfWork, IPlanContextService planContext, IPlanOverlayService overlay)
    {
        _unitOfWork = unitOfWork;
        _planContext = planContext;
        _overlay = overlay;
    }

    // Convenience constructor for tests that don't care about overlay (real-budget only).
    public ProjectionService(IUnitOfWork unitOfWork, IPlanContextService planContext)
        : this(unitOfWork, planContext, new PlanOverlayService())
    {
    }

    // Occurrences are generated from this many days before today. The buffer keeps a bill that
    // is a few days late: a look-back occurrence that is not skipped and has no applied or
    // proposed bank match has not posted yet, so it is applied on today (see EffectiveDate).
    // A skipped or matched one is already in the stored balance and is never generated.
    // The window also lets a dynamic card payment see a statement close that already happened.
    private const int StatementLookbackDays = 7;

    /// <summary>
    /// The day the balance walk applies an occurrence. Stored balances are as of today, so a
    /// still-expected look-back occurrence lands on today. A look-back statement close keeps
    /// its date: it only re-snapshots the card statement before today's activity.
    /// </summary>
    private static DateTime EffectiveDate(Transaction transaction, DateTime today) =>
        transaction.TransactionType != "StatementClose" && transaction.TransactionDate.Date < today
            ? today
            : transaction.TransactionDate;

    public async Task<IEnumerable<ProjectionItem>> GetAllAccountsProjectionAsync(int daysAhead = 365)
    {
        var ledgers = await BuildAllAccountLedgersAsync(daysAhead);
        return ledgers.Values
            .SelectMany(ledger => ledger.Rows)
            .OrderBy(p => p.EffectiveDate)
            .ThenBy(p => p.AccountName);
    }

    public async Task<Dictionary<int, AccountProjectionSummary>> GetAllAccountProjectionSummariesAsync(int daysAhead)
    {
        var ledgers = await BuildAllAccountLedgersAsync(daysAhead);
        return ledgers.ToDictionary(entry => entry.Key, entry => Summarize(entry.Value.Account, entry.Value.Rows));
    }

    public async Task<IEnumerable<ProjectionItem>> GetCashFlowProjectionAsync(int daysAhead = 365)
    {
        var allAccounts = await LoadMergedAccountsAsync();
        var today = DateTime.UtcNow.Date;
        var endDate = today.AddDays(daysAhead);

        var allProjectedTransactions = await GenerateProjectedTransactionsInMemory(today.AddDays(-StatementLookbackDays), endDate);

        var projectionItems = new List<ProjectionItem>();
        var totalBalance = allAccounts.Sum(a => a.Balance);

        // Statement closes are $0 markers for the card simulation, not cash movements.
        foreach (var transaction in allProjectedTransactions
            .Where(t => t.TransactionType != "StatementClose")
            .OrderBy(t => EffectiveDate(t, today))
            .ThenBy(t => t.TransactionDate))
        {
            totalBalance += transaction.Amount;

            var account = allAccounts.FirstOrDefault(a => a.Id == transaction.AccountId);

            projectionItems.Add(new ProjectionItem
            {
                Date = transaction.TransactionDate,
                OriginalDate = transaction.ScheduledDate,
                EffectiveDate = EffectiveDate(transaction, today),
                IsPastDue = transaction.TransactionDate.Date < today,
                Description = transaction.Description,
                Amount = transaction.Amount,
                RunningBalance = totalBalance,
                Type = transaction.TransactionType,
                AccountName = account?.Name,
                SourceItemId = transaction.ExpenseId ?? transaction.IncomeId ?? transaction.TransferId ?? transaction.LoanAccountId,
                CanSkip = true // Cash flow view doesn't have statement closing days
            });
        }

        return projectionItems;
    }

    public async Task<IEnumerable<ProjectionItem>> GetAccountProjectionAsync(int accountId, int daysAhead = 365)
    {
        var account = await LoadMergedAccountByIdAsync(accountId);
        if (account == null)
            return Enumerable.Empty<ProjectionItem>();

        return await BuildAccountLedgerAsync(account, DateTime.UtcNow.Date.AddDays(daysAhead));
    }

    private async Task<Dictionary<int, (Account Account, List<ProjectionItem> Rows)>> BuildAllAccountLedgersAsync(int daysAhead)
    {
        var allAccounts = await LoadMergedAccountsAsync();
        var today = DateTime.UtcNow.Date;
        var endDate = today.AddDays(daysAhead);

        var transactions = await GenerateProjectedTransactionsInMemory(today.AddDays(-StatementLookbackDays), endDate);
        var exceptions = (await LoadMergedExceptionsAsync()).ToList();
        var byAccount = transactions
            .Where(t => t.AccountId.HasValue && t.TransactionDate <= endDate)
            .ToLookup(t => t.AccountId!.Value);

        var ledgers = new Dictionary<int, (Account, List<ProjectionItem>)>();
        foreach (var account in allAccounts.Where(a => a.IsActive))
            ledgers[account.Id] = (account, BuildLedgerRows(account, byAccount[account.Id], today, exceptions));
        return ledgers;
    }

    private async Task<List<ProjectionItem>> BuildAccountLedgerAsync(Account account, DateTime endDate)
    {
        var today = DateTime.UtcNow.Date;
        var transactions = await GenerateProjectedTransactionsInMemory(today.AddDays(-StatementLookbackDays), endDate);
        var exceptions = (await LoadMergedExceptionsAsync()).ToList();
        return BuildLedgerRows(
            account,
            transactions.Where(t => t.AccountId == account.Id && t.TransactionDate <= endDate),
            today,
            exceptions);
    }

    /// <summary>
    /// The one per-account walk behind the projection rows, the summaries, the projected balance,
    /// and the overdraft checks. It starts on today with the stored balance. Still-expected
    /// look-back occurrences follow as past-due rows applied on today, then future occurrences.
    /// </summary>
    private List<ProjectionItem> BuildLedgerRows(Account account, IEnumerable<Transaction> accountTransactions, DateTime today, IList<RecurringItemException> exceptions)
    {
        var ordered = OrderForWalk(accountTransactions, today);

        var previousRow = CreateInitialRow(account, today);

        // The engine re-snapshots the statement at a look-back close; the first row shows that state.
        if (previousRow.CurrentDebt is decimal debt
            && ordered.Any(t => t.TransactionDate < today && t.TransactionType == "StatementClose"))
        {
            previousRow.StatementBalance = debt;
        }

        var rows = new List<ProjectionItem> { previousRow };
        foreach (var transaction in ordered.Where(t => EffectiveDate(t, today) >= today))
        {
            var newRow = CalculateNewRow(previousRow, transaction, account, exceptions);
            newRow.EffectiveDate = EffectiveDate(transaction, today);
            newRow.IsPastDue = transaction.TransactionDate.Date < today;
            rows.Add(newRow);
            previousRow = newRow;
        }

        return rows;
    }

    // Effective date, then statement close / items / interest, then scheduled date so past-due
    // rows keep their original order.
    private static List<Transaction> OrderForWalk(IEnumerable<Transaction> transactions, DateTime today) =>
        transactions
            .OrderBy(t => EffectiveDate(t, today))
            .ThenBy(t => SameDayOrder(t.TransactionType))
            .ThenBy(t => t.TransactionDate)
            .ToList();

    /// <summary>
    /// Reads the overdraft fields straight off the ledger rows, including the starting row, so an
    /// account that is already below zero today is flagged today. For credit cards the running
    /// balance is available credit, so below zero is over the limit.
    /// </summary>
    private static AccountProjectionSummary Summarize(Account account, IReadOnlyList<ProjectionItem> rows)
    {
        var isCreditCard = account is CreditCardAccount;

        // A loan's balance is the principal negated, so it is always below zero. That is not an
        // overdraft. A credit card with no limit can never be "over limit".
        var tracksOverdraft = account is not LoanAccount
            && (account is not CreditCardAccount card || card.CreditLimit.HasValue);

        DateTime? firstOverdraftDate = null;
        decimal? firstOverdraftAmount = null;
        DateTime? worstOverdraftDate = null;
        decimal? worstOverdraftAmount = null;

        if (tracksOverdraft)
        {
            foreach (var row in rows.Where(r => r.RunningBalance < 0))
            {
                if (firstOverdraftDate == null)
                {
                    firstOverdraftDate = row.EffectiveDate;
                    firstOverdraftAmount = row.RunningBalance;
                }

                if (worstOverdraftAmount == null || row.RunningBalance < worstOverdraftAmount)
                {
                    worstOverdraftAmount = row.RunningBalance;
                    worstOverdraftDate = row.EffectiveDate;
                }
            }
        }

        var interestPosted = rows
            .Where(r => r.Type == InterestTransactionType)
            .Sum(r => r.Amount);

        return new AccountProjectionSummary
        {
            ProjectedBalance = rows[^1].RunningBalance,
            ProjectedInterestEarned = isCreditCard ? 0m : interestPosted,
            ProjectedInterestCharged = isCreditCard ? -interestPosted : 0m,
            WillOverdraft = firstOverdraftDate.HasValue,
            FirstOverdraftDate = firstOverdraftDate,
            FirstOverdraftAmount = firstOverdraftAmount,
            WorstOverdraftDate = worstOverdraftDate,
            WorstOverdraftAmount = worstOverdraftAmount
        };
    }

    private bool IsStatementDay(DateTime date, int statementDay)
    {
        // Check if this date is the statement day, accounting for months with fewer days
        var daysInMonth = DateTime.DaysInMonth(date.Year, date.Month);
        var actualStatementDay = Math.Min(statementDay, daysInMonth);
        return date.Day == actualStatementDay;
    }

    /// <summary>
    /// Calculates all statement closing dates within a date range
    /// </summary>
    private List<DateTime> CalculateStatementClosingDates(int statementDay, DateTime startDate, DateTime endDate)
    {
        var dates = new List<DateTime>();

        // Skip if statement day is invalid (0 or negative means not configured)
        if (statementDay <= 0)
            return dates;

        // Start from the first day of the month containing startDate
        var currentDate = new DateTime(startDate.Year, startDate.Month, 1);

        while (currentDate <= endDate)
        {
            // Calculate the actual statement day for this month (handle months with fewer days)
            var daysInMonth = DateTime.DaysInMonth(currentDate.Year, currentDate.Month);
            var actualStatementDay = Math.Min(statementDay, daysInMonth);
            var statementCloseDate = new DateTime(currentDate.Year, currentDate.Month, actualStatementDay);

            // Only add if it's within the range
            if (statementCloseDate >= startDate && statementCloseDate <= endDate)
            {
                dates.Add(statementCloseDate);
            }

            // Move to next month
            currentDate = currentDate.AddMonths(1);
        }

        return dates;
    }

    private ProjectionItem CreateInitialRow(Account account, DateTime date)
    {
        // Create initial row with database balances (before any transactions)
        var initialRow = new ProjectionItem
        {
            Date = date,
            EffectiveDate = date,
            Description = "Starting Balance",
            Amount = 0,
            Type = "Initial",
            AccountName = account.Name,
            CanSkip = false
        };

        if (account is CreditCardAccount creditCard)
        {
            // For credit cards, use database balances
            initialRow.CurrentDebt = creditCard.CurrentBalance;
            initialRow.StatementBalance = creditCard.StatementBalance;
            initialRow.AvailableCredit = creditCard.CreditLimit.HasValue
                ? creditCard.CreditLimit.Value - creditCard.CurrentBalance
                : null;
            initialRow.RunningBalance = initialRow.AvailableCredit ?? 0;
        }
        else
        {
            // For regular accounts, use database balance
            initialRow.RunningBalance = account.Balance;
        }

        return initialRow;
    }

    private ProjectionItem CalculateNewRow(ProjectionItem previousRow, Transaction transaction, Account account, IList<RecurringItemException>? exceptions = null)
    {
        // Create new row based on previous row's ending balances + this transaction
        var newRow = new ProjectionItem
        {
            Date = transaction.TransactionDate,
            Description = transaction.Description,
            Amount = transaction.Amount,
            Type = transaction.TransactionType,
            AccountName = account.Name,
            SourceItemId = transaction.ExpenseId ?? transaction.IncomeId ?? transaction.TransferId ?? transaction.LoanAccountId,
            OriginalDate = transaction.ScheduledDate,
            CanSkip = transaction.TransactionType != "StatementClose" // Can't skip statement closes or interest
                && transaction.TransactionType != InterestTransactionType
        };

        // Expense and income locks: the amount already in effect is the locked one.
        if ((transaction.ExpenseId ?? transaction.IncomeId) is int recurringId && exceptions != null)
        {
            var itemType = transaction.ExpenseId.HasValue ? "Expense" : "Income";
            var occurrenceDay = (transaction.ScheduledDate ?? transaction.TransactionDate).Date;
            var itemLock = exceptions.FirstOrDefault(e =>
                e.ItemType == itemType &&
                e.ItemId == recurringId &&
                e.SkipDate.Date == occurrenceDay &&
                e.IsLock);
            if (itemLock != null)
            {
                newRow.IsLocked = true;
                newRow.LockedAmount = itemLock.AmountOverride ?? Math.Abs(transaction.Amount);
            }
        }

        // Surface lock state for transfer occurrences (per-side amount override)
        if (transaction.TransferId.HasValue && transaction.AccountId.HasValue && exceptions != null)
        {
            var lockingException = exceptions.FirstOrDefault(e =>
                e.ItemType == "Transfer" &&
                e.ItemId == transaction.TransferId.Value &&
                e.SkipDate.Date == transaction.TransactionDate.Date &&
                (e.AccountId == transaction.AccountId.Value || e.AccountId == null) &&
                e.AmountOverride != null);
            if (lockingException != null)
            {
                newRow.IsLocked = true;
                newRow.LockedAmount = lockingException.AmountOverride;
            }
        }

        // A loan lock replaces the payment on both sides. Later rows stay on the original schedule.
        if (transaction.LoanAccountId.HasValue && exceptions != null)
        {
            var loanLock = exceptions.FirstOrDefault(e =>
                e.ItemType == "Loan" &&
                e.ItemId == transaction.LoanAccountId.Value &&
                e.SkipDate.Date == transaction.TransactionDate.Date &&
                e.AmountOverride != null);
            if (loanLock != null)
            {
                newRow.IsLocked = true;
                newRow.LockedAmount = loanLock.AmountOverride;
            }
        }

        if (account is CreditCardAccount creditCard)
        {
            // Start with previous row's ending balances
            decimal newCurrentDebt = previousRow.CurrentDebt ?? 0;
            decimal newStatementBalance = previousRow.StatementBalance ?? 0;

            // Handle statement close events differently
            if (transaction.TransactionType == "StatementClose")
            {
                // Statement close: snapshot current debt as statement balance
                // Current debt doesn't change (no transaction amount)
                newStatementBalance = newCurrentDebt;
                newRow.IsStatementClosingDay = true;
            }
            else
            {
                // Apply transaction to current debt
                // Charges are negative (increase debt), payments are positive (decrease debt)
                newCurrentDebt -= transaction.Amount;

                // Update statement balance based on transaction type
                if (transaction.Amount > 0)  // Payment reduces statement balance
                {
                    newStatementBalance -= transaction.Amount;
                    newStatementBalance = Math.Max(0, newStatementBalance);
                }
                else if (transaction.TransactionType == InterestTransactionType
                         && IsStatementDay(transaction.TransactionDate, creditCard.StatementDay))
                {
                    // Interest charged on the closing date is part of that statement.
                    newStatementBalance -= transaction.Amount;
                }
                // Note: New charges don't affect statement balance until statement closes
            }

            // Calculate ending balances for this row
            newRow.CurrentDebt = newCurrentDebt;
            newRow.StatementBalance = newStatementBalance;
            newRow.AvailableCredit = creditCard.CreditLimit.HasValue
                ? creditCard.CreditLimit.Value - newCurrentDebt
                : null;
            newRow.RunningBalance = newRow.AvailableCredit ?? 0;
        }
        else
        {
            // Regular account: simple running balance calculation
            newRow.RunningBalance = previousRow.RunningBalance + transaction.Amount;
        }

        return newRow;
    }

    public async Task<decimal> GetProjectedBalanceAsync(int accountId, DateTime targetDate)
    {
        var account = await LoadMergedAccountByIdAsync(accountId);
        if (account == null)
            return 0;

        var rows = await BuildAccountLedgerAsync(account, targetDate);
        return rows[^1].RunningBalance;
    }

    public async Task<IEnumerable<ProjectionItem>> GetUpcomingBillsAsync(int daysAhead = 30)
    {
        var today = DateTime.UtcNow.Date;
        var endDate = today.AddDays(daysAhead);

        var allProjectedTransactions = await GenerateProjectedTransactionsInMemory(today.AddDays(-StatementLookbackDays), endDate);

        // Loan payments stay off this list. They are type Loan and already debit PaymentAccountId.
        var upcomingBills = allProjectedTransactions
            .Where(t => t.TransactionDate >= today &&
                       t.TransactionDate <= endDate &&
                       t.TransactionType.ToLower() == "expense")
            .OrderBy(t => t.TransactionDate)
            .Select(t => new ProjectionItem
            {
                Date = t.TransactionDate,
                OriginalDate = t.ScheduledDate,
                EffectiveDate = t.TransactionDate,
                Description = t.Description,
                Amount = t.Amount,
                RunningBalance = 0, // Not relevant for this view
                Type = t.TransactionType,
                AccountName = null
            })
            .ToList();

        return upcomingBills;
    }

    public async Task<bool> WillAccountOverdraftAsync(int accountId, int daysAhead = 30)
        => (await GetAccountSummaryAsync(accountId, daysAhead))?.WillOverdraft ?? false;

    public async Task<DateTime?> GetNextOverdraftDateAsync(int accountId, int daysAhead = 365)
        => (await GetAccountSummaryAsync(accountId, daysAhead))?.FirstOverdraftDate;

    private async Task<AccountProjectionSummary?> GetAccountSummaryAsync(int accountId, int daysAhead)
    {
        var account = await LoadMergedAccountByIdAsync(accountId);
        if (account == null)
            return null;

        var rows = await BuildAccountLedgerAsync(account, DateTime.UtcNow.Date.AddDays(daysAhead));
        return Summarize(account, rows);
    }

    /// <summary>
    /// Generates all projected transactions in-memory from recurring items (Expenses, Incomes, Transfers, Loans)
    /// Does NOT write to the database - purely a calculation
    /// </summary>
    private async Task<List<Transaction>> GenerateProjectedTransactionsInMemory(DateTime startDate, DateTime endDate)
    {
        var projectedTransactions = new List<Transaction>();

        // Load all recurring items, merged with plan overrides when in plan context.
        var expenses = (await LoadMergedExpensesAsync()).Where(e => e.IsActive).ToList();
        var incomes = (await LoadMergedIncomesAsync()).Where(i => i.IsActive).ToList();
        var transfers = (await LoadMergedTransfersAsync()).Where(t => t.IsActive).ToList();
        var mergedAccounts = (await LoadMergedAccountsAsync()).Where(a => a.IsActive).ToList();
        var loans = mergedAccounts.OfType<LoanAccount>().ToList();
        var creditCards = mergedAccounts.OfType<CreditCardAccount>().ToList();

        // Load all active recurring item exceptions for filtering (real-budget exceptions inherited in plan context)
        var exceptions = (await LoadMergedExceptionsAsync()).ToList();

        // An applied or proposed bank match means the charge has posted and is in the stored
        // balance. An applied match also leaves a skip; a proposed one (amount differs, awaiting
        // review) does not, so it is excluded here. Rejecting or undoing it brings the occurrence back.
        var matchedExpenseOccurrences = expenses.Count == 0
            ? new HashSet<(int, DateOnly)>()
            : (await _unitOfWork.TransactionMatches.GetAllNoTrackingAsync())
                .Where(m => m.ItemType == "Expense" && MatchStatuses.IsActive(m.Status))
                .Select(m => (m.ItemId, m.OccurrenceDate))
                .ToHashSet();

        // Generate expense transactions
        foreach (var expense in expenses)
        {
            if (!expense.PaymentAccountId.HasValue)
                continue;

            // A lock keeps the occurrence at AmountOverride and/or on DateOverride. The look-back
            // window and the horizon are judged by that payment day; the scheduled day stays the key.
            var occurrences = OccurrenceOverrides.Resolve(
                "Expense", expense.Id, expense.StartDate, expense.EndDate, expense.Frequency, expense.FrequencyInterval,
                startDate, endDate, exceptions);
            foreach (var occurrence in occurrences)
            {
                if (occurrence.IsSkipped)
                    continue;

                if (matchedExpenseOccurrences.Contains((expense.Id, DateOnly.FromDateTime(occurrence.ScheduledDate))))
                    continue;

                projectedTransactions.Add(new Transaction
                {
                    AccountId = expense.PaymentAccountId.Value,
                    ExpenseId = expense.Id,
                    Amount = -occurrence.AmountOr(expense.Amount), // Negative for expenses
                    Description = expense.Name,
                    CategoryId = expense.CategoryId,
                    TransactionType = "Expense",
                    TransactionDate = occurrence.PaymentDate,
                    ScheduledDate = occurrence.IsMoved ? occurrence.ScheduledDate : null,
                    CreatedDate = DateTime.UtcNow
                });
            }
        }

        // Generate income transactions
        foreach (var income in incomes)
        {
            if (!income.DepositAccountId.HasValue)
                continue;

            var occurrences = OccurrenceOverrides.Resolve(
                "Income", income.Id, income.StartDate, income.EndDate, income.Frequency, income.FrequencyInterval,
                startDate, endDate, exceptions);
            foreach (var occurrence in occurrences)
            {
                if (occurrence.IsSkipped)
                    continue;

                projectedTransactions.Add(new Transaction
                {
                    AccountId = income.DepositAccountId.Value,
                    IncomeId = income.Id,
                    Amount = occurrence.AmountOr(income.Amount), // Positive for income
                    Description = income.Name,
                    CategoryId = income.CategoryId,
                    TransactionType = "Income",
                    TransactionDate = occurrence.PaymentDate,
                    ScheduledDate = occurrence.IsMoved ? occurrence.ScheduledDate : null,
                    CreatedDate = DateTime.UtcNow
                });
            }
        }

        // Fixed-amount transfers into a credit card stop at the card's remaining debt (applied in
        // the walk below). Only sides without an AmountOverride lock are capped; a locked side is
        // honored as entered, exactly like a loan lock.
        var cappedCardPaydownSides = new HashSet<Transaction>(ReferenceEqualityComparer.Instance);
        var creditCardIds = creditCards.Select(c => c.Id).ToHashSet();

        // Generate transfer transactions (creates TWO transactions per transfer)
        foreach (var transfer in transfers)
        {
            if (!transfer.FromAccountId.HasValue || !transfer.ToAccountId.HasValue)
                continue;

            var cappedPaydown = !transfer.UseDynamicAmount && creditCardIds.Contains(transfer.ToAccountId.Value);
            var dates = CalculateOccurrenceDates(transfer.StartDate, transfer.EndDate, transfer.Frequency, transfer.FrequencyInterval, startDate, endDate);
            foreach (var date in dates)
            {
                // Look up exceptions for each side and the both-sides slot.
                // IsSkip → skip; AmountOverride → lock at that amount. DateOverride is expense/income only.
                var bothEx = exceptions.FirstOrDefault(e =>
                    e.ItemType == "Transfer" && e.ItemId == transfer.Id &&
                    e.SkipDate.Date == date.Date && e.AccountId == null);
                var fromEx = exceptions.FirstOrDefault(e =>
                    e.ItemType == "Transfer" && e.ItemId == transfer.Id &&
                    e.SkipDate.Date == date.Date && e.AccountId == transfer.FromAccountId);
                var toEx = exceptions.FirstOrDefault(e =>
                    e.ItemType == "Transfer" && e.ItemId == transfer.Id &&
                    e.SkipDate.Date == date.Date && e.AccountId == transfer.ToAccountId);

                // Whole-transfer skip (both sides exception with no amount override)
                if (bothEx != null && bothEx.IsSkip)
                    continue;

                bool fromAccountSkipped = fromEx != null && fromEx.IsSkip;
                bool toAccountSkipped = toEx != null && toEx.IsSkip;

                // Resolve per-side override (a both-sides override applies to whichever side has no specific exception)
                decimal? fromOverride = fromEx?.AmountOverride ?? bothEx?.AmountOverride;
                decimal? toOverride = toEx?.AmountOverride ?? bothEx?.AmountOverride;

                // Create debit transaction (from account) - only if not skipped
                if (!fromAccountSkipped)
                {
                    decimal fromAmount;
                    if (fromOverride.HasValue)
                        fromAmount = -fromOverride.Value; // Locked amount, signed for debit
                    else if (transfer.UseDynamicAmount)
                        fromAmount = 0; // Placeholder for dynamic transfers
                    else
                        fromAmount = -transfer.Amount;

                    var debit = new Transaction
                    {
                        AccountId = transfer.FromAccountId.Value,
                        TransferId = transfer.Id,
                        Amount = fromAmount,
                        Description = transfer.Name,
                        CategoryId = transfer.CategoryId,
                        TransactionType = "Transfer",
                        TransactionDate = date,
                        CreatedDate = DateTime.UtcNow
                    };
                    projectedTransactions.Add(debit);
                    if (cappedPaydown && !fromOverride.HasValue)
                        cappedCardPaydownSides.Add(debit);
                }

                // Create credit transaction (to account) - only if not skipped
                if (!toAccountSkipped)
                {
                    decimal toAmount;
                    if (toOverride.HasValue)
                        toAmount = toOverride.Value; // Locked amount, signed for credit
                    else if (transfer.UseDynamicAmount)
                        toAmount = 0; // Placeholder for dynamic transfers
                    else
                        toAmount = transfer.Amount;

                    var credit = new Transaction
                    {
                        AccountId = transfer.ToAccountId.Value,
                        TransferId = transfer.Id,
                        Amount = toAmount,
                        Description = transfer.Name,
                        CategoryId = transfer.CategoryId,
                        TransactionType = "Transfer",
                        TransactionDate = date,
                        CreatedDate = DateTime.UtcNow
                    };
                    projectedTransactions.Add(credit);
                    if (cappedPaydown && !toOverride.HasValue)
                        cappedCardPaydownSides.Add(credit);
                }
            }
        }

        // Loan payments. Only queried when a loan exists, so a workspace with no loans
        // still builds the same expense, income, and transfer rows as before.
        // Loan-side amount is +principal. The account balance starts at -LoanBalance,
        // so the running balance after each payment equals -remaining balance.
        // The paying account, when active, is debited the scheduled payment. The final
        // payment is remaining principal plus that period's interest, so it can be
        // smaller than the regular payment or larger on a maturity date. A credit-card paying account is a
        // normal negative charge: debt increases because debt -= amount.
        // Skip (any Loan exception for that date with no amount) drops both sides.
        // Lock replaces both magnitudes with the locked amount and does not
        // re-amortize later payments or recompute the interest split.
        var loanCategoryId = 0;
        if (loans.Count > 0)
        {
            var categories = await _unitOfWork.Categories.GetAllAsync();
            loanCategoryId = LoanAmortizationCalculator.ResolveCategoryId(categories);
        }

        var loanAsOf = DateTime.UtcNow.Date;
        foreach (var loan in loans)
        {
            var first = LoanAmortizationCalculator.EffectiveFirstPayment(
                loan.StartDate, loan.FirstPaymentDate, loan.PaymentDay).Date;
            DateTime? futureFirst = first is DateTime due
                && LoanAmortizationCalculator.PaymentIsAhead(due, loanAsOf, loan.InterestMethod)
                ? due
                : null;
            var schedule = LoanAmortizationCalculator.Calculate(
                loan.LoanBalance,
                loan.MonthlyPayment,
                loan.InterestRate,
                loan.PaymentDay,
                loanAsOf,
                interestMethod: loan.InterestMethod,
                accruedInterest: loan.AccruedInterest,
                balanceAsOfDate: loan.BalanceAsOfDate,
                maturityDate: loan.MaturityDate,
                firstPaymentDate: futureFirst,
                accrualStart: futureFirst is not null ? loan.StartDate : null);

            Account? paying = null;
            if (loan.PaymentAccountId is int payId && payId != loan.Id)
                paying = mergedAccounts.FirstOrDefault(a => a.Id == payId);

            foreach (var payment in schedule.Payments)
            {
                if (payment.PaymentDate.Date < startDate.Date || payment.PaymentDate.Date > endDate.Date)
                    continue;

                var hits = exceptions.Where(e =>
                    e.ItemType == "Loan" &&
                    e.ItemId == loan.Id &&
                    e.SkipDate.Date == payment.PaymentDate.Date).ToList();
                if (hits.Any(e => e.IsSkip))
                    continue;

                var locked = hits.FirstOrDefault(e => e.AccountId == null && e.AmountOverride != null)?.AmountOverride
                    ?? hits.FirstOrDefault(e => e.AmountOverride != null)?.AmountOverride;
                var fullPayment = locked ?? payment.PaymentAmount;
                var loanSide = locked ?? payment.PrincipalPortion;
                var description = $"{loan.Name} payment";

                projectedTransactions.Add(new Transaction
                {
                    AccountId = loan.Id,
                    LoanAccountId = loan.Id,
                    Amount = loanSide,
                    Description = description,
                    CategoryId = loanCategoryId,
                    TransactionType = "Loan",
                    TransactionDate = payment.PaymentDate,
                    CreatedDate = DateTime.UtcNow
                });

                if (paying != null)
                {
                    projectedTransactions.Add(new Transaction
                    {
                        AccountId = paying.Id,
                        LoanAccountId = loan.Id,
                        Amount = -fullPayment,
                        Description = description,
                        CategoryId = loanCategoryId,
                        TransactionType = "Loan",
                        TransactionDate = payment.PaymentDate,
                        CreatedDate = DateTime.UtcNow
                    });
                }
            }
        }

        // Add explicit statement close events for all credit cards
        // These are critical for dynamic transfer calculations - without them,
        // the statement balance never gets snapshotted between months
        foreach (var card in creditCards)
        {
            var statementCloseDates = CalculateStatementClosingDates(card.StatementDay, startDate, endDate);
            foreach (var closeDate in statementCloseDates)
            {
                projectedTransactions.Add(new Transaction
                {
                    AccountId = card.Id,
                    Amount = 0,
                    Description = "End of Statement",
                    TransactionType = "StatementClose",
                    TransactionDate = closeDate,
                    CreatedDate = DateTime.UtcNow
                });
            }
        }

        // NOW calculate dynamic transfer amounts using running balances, walking in the same
        // order as the ledger: a still-expected look-back occurrence is applied on today.
        // Statement closes sort BEFORE other transactions on the same day
        var today = DateTime.UtcNow.Date;
        var sortedTransactions = OrderForWalk(projectedTransactions, today);

        // Track running balances for each credit card
        var resolvedTransferSides = new HashSet<Transaction>(ReferenceEqualityComparer.Instance);
        var creditCardStates = new Dictionary<int, (decimal debt, decimal statement)>();
        foreach (var card in creditCards)
        {
            creditCardStates[card.Id] = (card.CurrentBalance, card.StatementBalance);
        }

        // Stored balances are as of today. Card state and interest move only from today on
        // (past-due occurrences arrive on today); interest accrues through endDate. Each day closes after every transaction dated that day has been applied, so
        // accrual uses the ending daily balance and sees dynamic card payments. A posting
        // lands at the end of its day and feeds the card state before later dynamic payments.
        var balancesAsOf = DateTime.UtcNow.Date > startDate.Date ? DateTime.UtcNow.Date : startDate.Date;
        var interest = BuildInterestAccumulators(mergedAccounts);
        var cardsById = creditCards.ToDictionary(c => c.Id);
        var nextInterestDay = balancesAsOf;

        void CloseInterestDaysBefore(DateTime exclusiveEnd)
        {
            for (; nextInterestDay < exclusiveEnd && nextInterestDay <= endDate.Date; nextInterestDay = nextInterestDay.AddDays(1))
            {
                foreach (var (accountId, accumulator) in interest)
                {
                    if (accumulator.CloseDay(nextInterestDay) is not decimal posted)
                        continue;

                    var isCard = accumulator.Kind == InterestAccrualKind.CreditCardApr;
                    projectedTransactions.Add(new Transaction
                    {
                        AccountId = accountId,
                        Amount = isCard ? -posted : posted,
                        Description = isCard ? InterestChargeDescription : InterestEarnedDescription,
                        TransactionType = InterestTransactionType,
                        TransactionDate = nextInterestDay,
                        CreatedDate = DateTime.UtcNow
                    });

                    if (isCard && creditCardStates.TryGetValue(accountId, out var state))
                    {
                        var statement = IsStatementDay(nextInterestDay, cardsById[accountId].StatementDay)
                            ? state.statement + posted
                            : state.statement;
                        creditCardStates[accountId] = (state.debt + posted, statement);
                    }
                }
            }
        }

        // Process transactions chronologically to calculate dynamic amounts
        foreach (var transaction in sortedTransactions)
        {
            if (interest.Count > 0)
                CloseInterestDaysBefore(EffectiveDate(transaction, today).Date);

            // Handle statement close events - snapshot current debt as statement balance
            if (transaction.TransactionType == "StatementClose" &&
                transaction.AccountId.HasValue &&
                creditCardStates.ContainsKey(transaction.AccountId.Value))
            {
                var (debt, _) = creditCardStates[transaction.AccountId.Value];
                creditCardStates[transaction.AccountId.Value] = (debt, debt);
                continue; // Statement closes don't need further processing
            }

            // Fixed paydown into a credit card: pay the scheduled amount, but never more than the
            // debt left at this point in the walk. Both sides take the same capped amount, so the
            // bank debit and the card credit stay in sync. Once the debt is gone the payment is $0.
            if (cappedCardPaydownSides.Contains(transaction) && resolvedTransferSides.Add(transaction)
                && transaction.TransferId is int cappedTransferId)
            {
                var cappedTransfer = transfers.First(t => t.Id == cappedTransferId);
                var remainingDebt = Math.Max(0m, creditCardStates[cappedTransfer.ToAccountId!.Value].debt);
                var cappedAmount = Math.Min(cappedTransfer.Amount, remainingDebt);

                var cappedPair = sortedTransactions.FirstOrDefault(t =>
                    t != transaction &&
                    t.TransferId == cappedTransfer.Id &&
                    t.TransactionDate == transaction.TransactionDate &&
                    cappedCardPaydownSides.Contains(t));

                var isDebitSide = transaction.AccountId == cappedTransfer.FromAccountId;
                transaction.Amount = isDebitSide ? -cappedAmount : cappedAmount;
                if (cappedPair != null && resolvedTransferSides.Add(cappedPair))
                    cappedPair.Amount = isDebitSide ? cappedAmount : -cappedAmount;
            }

            // Check if this is a dynamic transfer that needs calculation
            if (transaction.TransferId.HasValue && transaction.Amount == 0 && resolvedTransferSides.Add(transaction))
            {
                // Find the transfer definition
                var transfer = transfers.FirstOrDefault(t => t.Id == transaction.TransferId.Value);
                if (transfer != null && transfer.UseDynamicAmount && transfer.ToAccountId.HasValue)
                {
                    // Get the credit card this transfer is paying
                    var creditCard = creditCards.FirstOrDefault(cc => cc.Id == transfer.ToAccountId.Value);
                    if (creditCard != null && creditCardStates.ContainsKey(creditCard.Id))
                    {
                        var (currentDebt, currentStatement) = creditCardStates[creditCard.Id];

                        // Calculate amount based on type
                        // Floored at $0: a card in credit (overpayment or refund) must not turn the
                        // payment around and pull money back out of the card into the bank account.
                        decimal calculatedAmount = Math.Max(0m, transfer.DynamicAmountType?.ToLower() switch
                        {
                            "currentbalance" => currentDebt,
                            "statementbalance" => currentStatement,
                            _ => transfer.Amount
                        });

                        // Update the transaction amount for both sides of the transfer.
                        // Only mirror to the paired side if it's still a placeholder ($0) — a locked
                        // paired side already has its own amount and must not be overwritten.
                        var pairedTransaction = sortedTransactions.FirstOrDefault(t =>
                            t != transaction &&
                            t.TransferId == transfer.Id &&
                            t.TransactionDate == transaction.TransactionDate);

                        // A $0 result leaves both sides at $0, so mark the pair resolved or the
                        // paired side would be recalculated later in the walk.
                        if (pairedTransaction != null)
                            resolvedTransferSides.Add(pairedTransaction);

                        if (transaction.AccountId == transfer.FromAccountId)
                        {
                            transaction.Amount = -calculatedAmount; // Debit from bank account
                            if (pairedTransaction != null && pairedTransaction.Amount == 0)
                                pairedTransaction.Amount = calculatedAmount; // Credit to credit card
                        }
                        else if (transaction.AccountId == transfer.ToAccountId)
                        {
                            transaction.Amount = calculatedAmount; // Credit to credit card
                            if (pairedTransaction != null && pairedTransaction.Amount == 0)
                                pairedTransaction.Amount = -calculatedAmount; // Debit from bank account
                        }

                        // Tag this side's description with the dynamic-amount type
                        string dynamicDescription = transfer.DynamicAmountType?.ToLower() switch
                        {
                            "currentbalance" => " (Current Balance)",
                            "statementbalance" => " (Statement Balance)",
                            _ => ""
                        };
                        transaction.Description = $"{transfer.Name}{dynamicDescription}";
                        // Only tag the paired side if it's also dynamically calculated in this pass
                        // (i.e., we just filled in its amount). A locked side keeps its base name.
                        if (pairedTransaction != null && pairedTransaction.Description == transfer.Name &&
                            (pairedTransaction.Amount == calculatedAmount || pairedTransaction.Amount == -calculatedAmount))
                        {
                            pairedTransaction.Description = $"{transfer.Name}{dynamicDescription}";
                        }
                    }
                }
            }

            // Update credit card running balances for next transaction. Skipped and bank-matched
            // look-back occurrences were never generated, so nothing here is already in CurrentBalance.
            if (transaction.AccountId.HasValue && creditCardStates.ContainsKey(transaction.AccountId.Value))
            {
                var (debt, statement) = creditCardStates[transaction.AccountId.Value];

                // Apply transaction
                debt -= transaction.Amount; // Negative amounts increase debt, positive decrease it

                // Payments reduce statement balance
                if (transaction.Amount > 0)
                {
                    statement -= transaction.Amount;
                    statement = Math.Max(0, statement);
                }

                creditCardStates[transaction.AccountId.Value] = (debt, statement);
            }

            if (transaction.AccountId is int interestAccountId
                && transaction.TransactionType != "StatementClose"
                && EffectiveDate(transaction, today).Date >= balancesAsOf
                && interest.TryGetValue(interestAccountId, out var accrual))
            {
                // Deposit: cash moves with the amount. Card: debt moves opposite the amount.
                accrual.Apply(accrual.Kind == InterestAccrualKind.CreditCardApr ? -transaction.Amount : transaction.Amount);
            }
        }

        if (interest.Count > 0)
            CloseInterestDaysBefore(endDate.Date.AddDays(1));

        return projectedTransactions;
    }

    public const string InterestTransactionType = "Interest";
    public const string InterestEarnedDescription = "Interest earned";
    public const string InterestChargeDescription = "Interest charge";

    // Statement close is the start of its day; interest posts at the end of its day.
    private static int SameDayOrder(string? transactionType) => transactionType switch
    {
        "StatementClose" => 0,
        InterestTransactionType => 2,
        _ => 1
    };

    private static Dictionary<int, InterestAccumulator> BuildInterestAccumulators(IEnumerable<Account> accounts)
    {
        var result = new Dictionary<int, InterestAccumulator>();
        foreach (var account in accounts)
        {
            var accumulator = account switch
            {
                CreditCardAccount card => InterestAccrualCalculator.ForCreditCard(
                    card.AccruesInterest, card.Apr, card.InterestPostingDay, card.StatementDay, card.PromoAprEndDate, card.CurrentBalance),
                IInterestBearingDeposit deposit => InterestAccrualCalculator.ForDeposit(
                    deposit.Apy, deposit.InterestPostingDay, account.Balance),
                _ => null
            };
            if (accumulator != null)
                result[account.Id] = accumulator;
        }
        return result;
    }

    /// <summary>
    /// Occurrence dates for a recurring item. Delegates to <see cref="RecurrenceCalculator.OccurrenceDates"/>
    /// so bank-transaction matching cannot drift from the projection.
    /// </summary>
    private static List<DateTime> CalculateOccurrenceDates(DateTime startDate, DateTime? endDate, string frequency, int? interval, DateTime rangeStart, DateTime rangeEnd)
        => RecurrenceCalculator.OccurrenceDates(startDate, endDate, frequency, interval, rangeStart, rangeEnd);

    /// <summary>
    /// Calculates the projected debt (CurrentBalance) for a credit card at a specific date
    /// </summary>
    private Task<decimal> CalculateProjectedDebtAtDate(CreditCardAccount creditCard, DateTime targetDate, List<Transaction> existingProjectedTransactions)
    {
        var projectedDebt = creditCard.CurrentBalance;

        // Apply all transactions up to (but not including) the target date
        var relevantTransactions = existingProjectedTransactions
            .Where(t => t.AccountId == creditCard.Id && t.TransactionDate < targetDate)
            .OrderBy(t => t.TransactionDate);

        foreach (var transaction in relevantTransactions)
        {
            // Negative amounts (charges) increase debt, positive amounts (payments) decrease debt
            projectedDebt -= transaction.Amount;
        }

        return Task.FromResult(projectedDebt);
    }

    /// <summary>
    /// Calculates the projected statement balance for a credit card at a specific date
    /// </summary>
    private Task<decimal> CalculateProjectedStatementBalanceAtDate(CreditCardAccount creditCard, DateTime targetDate, List<Transaction> existingProjectedTransactions)
    {
        var projectedDebt = creditCard.CurrentBalance;
        var projectedStatementBalance = creditCard.StatementBalance;
        DateTime? lastTransactionDate = null;

        // Apply all transactions up to (but not including) the target date
        var relevantTransactions = existingProjectedTransactions
            .Where(t => t.AccountId == creditCard.Id && t.TransactionDate < targetDate)
            .OrderBy(t => t.TransactionDate);

        foreach (var transaction in relevantTransactions)
        {
            // Check if we crossed a statement day since last transaction
            if (lastTransactionDate.HasValue)
            {
                var checkDate = lastTransactionDate.Value.AddDays(1);
                while (checkDate <= transaction.TransactionDate)
                {
                    if (IsStatementDay(checkDate, creditCard.StatementDay))
                    {
                        projectedStatementBalance = projectedDebt;
                    }
                    checkDate = checkDate.AddDays(1);
                }
            }

            // Apply transaction to debt
            projectedDebt -= transaction.Amount;

            // Payments reduce statement balance (but never below 0)
            if (transaction.Amount > 0)
            {
                projectedStatementBalance -= transaction.Amount;
                projectedStatementBalance = Math.Max(0, projectedStatementBalance);
            }

            lastTransactionDate = transaction.TransactionDate;
        }

        // Check if there's a statement close between last transaction and target date
        if (lastTransactionDate.HasValue)
        {
            var checkDate = lastTransactionDate.Value.AddDays(1);
            while (checkDate < targetDate)
            {
                if (IsStatementDay(checkDate, creditCard.StatementDay))
                {
                    projectedStatementBalance = projectedDebt;
                }
                checkDate = checkDate.AddDays(1);
            }
        }

        return Task.FromResult(projectedStatementBalance);
    }

    public async Task SkipProjectedItemAsync(string itemType, int itemId, DateTime skipDate, int? accountId = null, string? reason = null)
    {
        skipDate = NormalizeOccurrenceDate(skipDate);
        accountId = OccurrenceAccountId(itemType, accountId);

        // Check if an exception already exists for this (item, date, side)
        var existing = await FindExceptionAsync(itemType, itemId, skipDate, accountId);
        if (existing != null)
        {
            // Already an exception. If it carried a lock, convert it to a skip.
            if (existing.IsLock)
            {
                existing.AmountOverride = null;
                existing.DateOverride = null;
                existing.AccountId = accountId;
                if (reason != null) existing.Reason = reason;
                await _unitOfWork.SaveChangesAsync();
            }
            return;
        }

        // Create new exception — assigned to current plan context so skips are plan-specific
        var exception = new RecurringItemException
        {
            ItemType = itemType,
            ItemId = itemId,
            SkipDate = skipDate,
            AccountId = accountId,
            Reason = reason,
            CreatedDate = DateTime.UtcNow,
            IsActive = true,
            BudgetPlanId = _planContext.ActivePlanId
        };

        await _unitOfWork.RecurringItemExceptions.AddAsync(exception);
        await _unitOfWork.SaveChangesAsync();
    }

    public async Task UnskipProjectedItemAsync(string itemType, int itemId, DateTime skipDate, int? accountId = null)
    {
        skipDate = NormalizeOccurrenceDate(skipDate);
        accountId = OccurrenceAccountId(itemType, accountId);
        await DeactivateAsync(itemType, itemId, skipDate, accountId);
    }

    public async Task LockProjectedAmountAsync(string itemType, int itemId, DateTime occurrenceDate, int? accountId, decimal? amount, string? reason = null, DateTime? dateOverride = null)
    {
        var singleAccount = OccurrenceOverrides.IsSingleAccountItem(itemType);
        if (amount == null && dateOverride == null)
            throw new ArgumentException("A lock needs an amount, a date override, or both.");
        if (!singleAccount)
        {
            if (dateOverride != null)
                throw new ArgumentException("A date override applies only to Expense and Income occurrences.");
            if (accountId == null)
                throw new ArgumentException("accountId is required to lock one side of a transfer or loan occurrence.");
        }

        occurrenceDate = NormalizeOccurrenceDate(occurrenceDate);
        DateTime? normalizedOverride = dateOverride is DateTime moved ? NormalizeOccurrenceDate(moved) : null;
        accountId = OccurrenceAccountId(itemType, accountId);

        var existing = await FindExceptionAsync(itemType, itemId, occurrenceDate, accountId);
        if (existing != null)
        {
            // Update existing exception: convert skip → lock, or replace the lock values
            existing.AmountOverride = amount;
            existing.DateOverride = normalizedOverride;
            existing.AccountId = accountId;
            if (reason != null) existing.Reason = reason;
            await _unitOfWork.SaveChangesAsync();
            return;
        }

        var exception = new RecurringItemException
        {
            ItemType = itemType,
            ItemId = itemId,
            SkipDate = occurrenceDate,
            AccountId = accountId,
            AmountOverride = amount,
            DateOverride = normalizedOverride,
            Reason = reason,
            CreatedDate = DateTime.UtcNow,
            IsActive = true,
            BudgetPlanId = _planContext.ActivePlanId
        };

        await _unitOfWork.RecurringItemExceptions.AddAsync(exception);
        await _unitOfWork.SaveChangesAsync();
    }

    public async Task UnlockProjectedAmountAsync(string itemType, int itemId, DateTime occurrenceDate, int? accountId)
    {
        occurrenceDate = NormalizeOccurrenceDate(occurrenceDate);
        accountId = OccurrenceAccountId(itemType, accountId);
        await DeactivateAsync(itemType, itemId, occurrenceDate, accountId);
    }

    // An expense or income has one account, so its exceptions are stored with AccountId null.
    private static int? OccurrenceAccountId(string itemType, int? accountId) =>
        OccurrenceOverrides.IsSingleAccountItem(itemType) ? null : accountId;

    // Expense and income rows written before AccountId was normalized may carry an account id;
    // they still belong to the same occurrence.
    private async Task<RecurringItemException?> FindExceptionAsync(string itemType, int itemId, DateTime date, int? accountId)
    {
        if (!OccurrenceOverrides.IsSingleAccountItem(itemType))
            return await _unitOfWork.RecurringItemExceptions.GetExceptionAsync(itemType, itemId, date, accountId);

        return (await _unitOfWork.RecurringItemExceptions.GetExceptionsByItemAsync(itemType, itemId))
            .Where(e => e.SkipDate.Date == date.Date)
            .OrderBy(e => e.AccountId == null ? 0 : 1)
            .FirstOrDefault();
    }

    private async Task DeactivateAsync(string itemType, int itemId, DateTime date, int? accountId)
    {
        var rows = OccurrenceOverrides.IsSingleAccountItem(itemType)
            ? (await _unitOfWork.RecurringItemExceptions.GetExceptionsByItemAsync(itemType, itemId))
                .Where(e => e.SkipDate.Date == date.Date)
                .ToList()
            : new[] { await _unitOfWork.RecurringItemExceptions.GetExceptionAsync(itemType, itemId, date, accountId) }
                .OfType<RecurringItemException>()
                .ToList();
        if (rows.Count == 0)
            return;

        foreach (var row in rows)
            row.IsActive = false;
        await _unitOfWork.SaveChangesAsync();
    }

    // ---- Overlay-aware entity loaders ----

    // All projection reads use NoTracking variants. Projection results are computed read-only
    // (the overlay merge clones every entity), so tracking is wasted. More importantly, projections
    // must not see stale values cached in this UnitOfWork's DbContext identity map when another
    // UnitOfWork (e.g. AccountService.UpdateAccountAsync) has just persisted a change.

    private async Task<IReadOnlyList<Expense>> LoadMergedExpensesAsync()
    {
        var planId = _planContext.ActivePlanId;
        var all = (await _unitOfWork.Expenses.GetAllNoTrackingAsync()).ToList();
        if (planId == null) return all;
        var reals = all.Where(e => e.BudgetPlanId == null).ToList();
        var planOnly = all.Where(e => e.BudgetPlanId == planId.Value).ToList();
        var overrides = (await _unitOfWork.ExpenseOverrides.GetAllNoTrackingAsync()).ToList();
        return _overlay.MergeExpenses(reals, planOnly, overrides);
    }

    private async Task<IReadOnlyList<Income>> LoadMergedIncomesAsync()
    {
        var planId = _planContext.ActivePlanId;
        var all = (await _unitOfWork.Incomes.GetAllNoTrackingAsync()).ToList();
        if (planId == null) return all;
        var reals = all.Where(e => e.BudgetPlanId == null).ToList();
        var planOnly = all.Where(e => e.BudgetPlanId == planId.Value).ToList();
        var overrides = (await _unitOfWork.IncomeOverrides.GetAllNoTrackingAsync()).ToList();
        return _overlay.MergeIncomes(reals, planOnly, overrides);
    }

    private async Task<IReadOnlyList<Transfer>> LoadMergedTransfersAsync()
    {
        var planId = _planContext.ActivePlanId;
        var all = (await _unitOfWork.Transfers.GetAllNoTrackingAsync()).ToList();
        if (planId == null) return all;
        var reals = all.Where(e => e.BudgetPlanId == null).ToList();
        var planOnly = all.Where(e => e.BudgetPlanId == planId.Value).ToList();
        var overrides = (await _unitOfWork.TransferOverrides.GetAllNoTrackingAsync()).ToList();
        return _overlay.MergeTransfers(reals, planOnly, overrides);
    }

    private async Task<IReadOnlyList<Account>> LoadMergedAccountsAsync()
    {
        var planId = _planContext.ActivePlanId;
        var all = (await _unitOfWork.Accounts.GetAllNoTrackingAsync()).ToList();
        if (planId == null) return all;
        var reals = all.Where(e => e.BudgetPlanId == null).ToList();
        var planOnly = all.Where(e => e.BudgetPlanId == planId.Value).ToList();
        var overrides = (await _unitOfWork.AccountOverrides.GetAllNoTrackingAsync()).ToList();
        return _overlay.MergeAccounts(reals, planOnly, overrides);
    }

    private async Task<Account?> LoadMergedAccountByIdAsync(int accountId)
    {
        var planId = _planContext.ActivePlanId;
        var entity = await _unitOfWork.Accounts.GetByIdNoTrackingAsync(accountId);
        if (entity == null) return null;
        if (planId == null) return entity;
        var overrides = (await _unitOfWork.AccountOverrides.GetAllNoTrackingAsync()).ToList();
        return _overlay.MergeAccounts(new[] { entity }, Array.Empty<Account>(), overrides).FirstOrDefault();
    }

    // Skips/locks (RecurringItemException) stay plan-scoped at write time, but real-budget exceptions
    // are inherited into every plan at read time. In plan context we union real + plan exceptions
    // (real authoritative); in real-budget context the strict query filter already returns only reals.
    private async Task<IReadOnlyList<RecurringItemException>> LoadMergedExceptionsAsync()
    {
        var planId = _planContext.ActivePlanId;
        if (planId == null)
            return (await _unitOfWork.RecurringItemExceptions.GetActiveExceptionsAsync()).ToList();

        var all = (await _unitOfWork.RecurringItemExceptions
            .FindUnfilteredAsync(e => e.IsActive &&
                (e.BudgetPlanId == null || e.BudgetPlanId == planId.Value))).ToList();
        var reals = all.Where(e => e.BudgetPlanId == null);
        var planOnly = all.Where(e => e.BudgetPlanId == planId.Value);
        return _overlay.MergeExceptions(reals, planOnly);
    }

    // timestamptz accepts Kind=Utc only. A date-only value arrives Unspecified: tag that
    // calendar day as UTC so it does not shift. An offset arrives as Local and is converted.
    // A Z timestamp is already UTC. Callers then share that UTC day at 00:00.
    private static DateTime NormalizeOccurrenceDate(DateTime value)
    {
        var utc = value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };
        return utc.Date;
    }
}
