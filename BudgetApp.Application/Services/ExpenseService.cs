using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

public class ExpenseService : IExpenseService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IPlanContextService _planContext;
    private readonly IPlanOverlayService _overlay;

    public ExpenseService(IUnitOfWork unitOfWork, IPlanContextService planContext, IPlanOverlayService overlay)
    {
        _unitOfWork = unitOfWork;
        _planContext = planContext;
        _overlay = overlay;
    }

    public async Task<IEnumerable<Expense>> GetAllExpensesAsync()
    {
        var all = (await _unitOfWork.Expenses.GetAllAsync()).ToList();
        return await MergeWithOverridesAsync(all);
    }

    public async Task<IEnumerable<Expense>> GetActiveExpensesAsync()
    {
        var all = (await _unitOfWork.Expenses.GetAllAsync()).ToList();
        var merged = await MergeWithOverridesAsync(all);
        return merged.Where(e => e.IsActive);
    }

    public async Task<Expense?> GetExpenseByIdAsync(int id)
    {
        var entity = await _unitOfWork.Expenses.GetByIdAsync(id);
        if (entity == null) return null;
        var merged = (await MergeWithOverridesAsync(new[] { entity })).FirstOrDefault();
        return merged;
    }

    public async Task<Expense?> GetExpenseWithTransactionsAsync(int id)
    {
        // Transactions belong to the real entity; we return the real entity (not merged) so
        // navigation is consistent. UI generally doesn't need overlay on this path.
        return await _unitOfWork.Expenses.GetExpenseWithTransactionsAsync(id);
    }

    public async Task<Expense> CreateExpenseAsync(Expense expense)
    {
        expense.CreatedDate = DateTime.UtcNow;
        expense.IsActive = true;
        expense.BudgetPlanId = _planContext.ActivePlanId;
        expense.AmountPolicy = AmountPolicies.Normalize(expense.AmountPolicy);
        expense.MatchAlias = string.IsNullOrWhiteSpace(expense.MatchAlias) ? null : expense.MatchAlias.Trim();

        expense.StartDate = DateTime.SpecifyKind(expense.StartDate, DateTimeKind.Utc);
        if (expense.EndDate.HasValue)
        {
            expense.EndDate = DateTime.SpecifyKind(expense.EndDate.Value, DateTimeKind.Utc);
        }

        var created = await _unitOfWork.Expenses.AddAsync(expense);
        await _unitOfWork.SaveChangesAsync();

        return created;
    }

    /// <summary>
    /// Callers must pass the current <see cref="Expense.AmountPolicy"/> and
    /// <see cref="Expense.MatchAlias"/>. Both are copied onto the real row even during a plan edit.
    /// </summary>
    public async Task<Expense> UpdateExpenseAsync(Expense expense)
    {
        var existing = await _unitOfWork.Expenses.GetByIdAsync(expense.Id);
        if (existing == null)
            throw new InvalidOperationException($"Expense with ID {expense.Id} not found.");

        var planId = _planContext.ActivePlanId;

        // Direct write paths: real budget (no plan) OR plan-only entity in plan context
        if (planId == null || existing.BudgetPlanId == planId)
        {
            ApplyFieldsToEntity(existing, expense);
            await _unitOfWork.Expenses.UpdateAsync(existing);
            await _unitOfWork.SaveChangesAsync();
            return existing;
        }

        // Amount policy and match alias stay on the real row. They are not overlay fields.
        ApplyMatchFields(existing, expense);
        return await UpsertOverrideAsync(planId.Value, existing, expense);
    }

    public async Task DeleteExpenseAsync(int id)
    {
        var existing = await _unitOfWork.Expenses.GetByIdAsync(id);
        if (existing == null) return;

        var planId = _planContext.ActivePlanId;

        // Direct delete: real budget OR plan-only entity
        if (planId == null || existing.BudgetPlanId == planId)
        {
            await _unitOfWork.Expenses.DeleteAsync(id);
            await _unitOfWork.SaveChangesAsync();
            return;
        }

        // Plan context + real target → tombstone
        var existingOverride = (await _unitOfWork.ExpenseOverrides.FindAsync(
            o => o.BudgetPlanId == planId.Value && o.ExpenseId == id)).FirstOrDefault();

        if (existingOverride == null)
        {
            await _unitOfWork.ExpenseOverrides.AddAsync(new ExpenseOverride
            {
                BudgetPlanId = planId.Value,
                ExpenseId = id,
                IsTombstone = true,
                OverriddenFields = string.Empty,
                CreatedDate = DateTime.UtcNow
            });
        }
        else
        {
            existingOverride.IsTombstone = true;
            existingOverride.UpdatedDate = DateTime.UtcNow;
            await _unitOfWork.ExpenseOverrides.UpdateAsync(existingOverride);
        }

        await _unitOfWork.SaveChangesAsync();
    }

    public async Task<IEnumerable<Expense>> GetUpcomingExpensesAsync(int daysAhead = 30)
    {
        var all = (await _unitOfWork.Expenses.GetAllAsync()).ToList();
        var merged = await MergeWithOverridesAsync(all);
        var cutoff = DateTime.UtcNow.Date.AddDays(daysAhead);
        return merged.Where(e => e.IsActive && e.NextDueDate <= cutoff);
    }

    public async Task<IEnumerable<Expense>> GetExpensesByCategoryAsync(string category)
    {
        // Delegated to repo (joins to Category); rare path, leave un-merged for now.
        return await _unitOfWork.Expenses.GetExpensesByCategoryAsync(category);
    }

    public async Task<IEnumerable<Expense>> GetRecurringExpensesAsync()
    {
        var all = (await _unitOfWork.Expenses.GetAllAsync()).ToList();
        var merged = await MergeWithOverridesAsync(all);
        return merged.Where(e => !string.IsNullOrWhiteSpace(e.Frequency));
    }

    public async Task<decimal> GetTotalMonthlyExpensesAsync()
    {
        return await _unitOfWork.Expenses.GetTotalMonthlyExpensesAsync();
    }

    public async Task<bool> PayExpenseAsync(int expenseId, int accountId)
    {
        try
        {
            await _unitOfWork.BeginTransactionAsync();

            var expense = await _unitOfWork.Expenses.GetByIdAsync(expenseId);
            if (expense == null)
                return false;

            var account = await _unitOfWork.Accounts.GetByIdAsync(accountId);
            if (account == null)
            {
                await _unitOfWork.RollbackTransactionAsync();
                return false;
            }

            if (account is CreditCardAccount creditCard)
            {
                if (creditCard.AvailableCredit < expense.Amount)
                {
                    await _unitOfWork.RollbackTransactionAsync();
                    return false;
                }

                creditCard.CurrentBalance += expense.Amount;
                creditCard.Balance -= expense.Amount;
                creditCard.UpdatedDate = DateTime.UtcNow;
                await _unitOfWork.Accounts.UpdateAsync(creditCard);
            }
            else
            {
                if (account.Balance < expense.Amount)
                {
                    await _unitOfWork.RollbackTransactionAsync();
                    return false;
                }

                account.Balance -= expense.Amount;
                account.UpdatedDate = DateTime.UtcNow;
                await _unitOfWork.Accounts.UpdateAsync(account);
            }

            await _unitOfWork.SaveChangesAsync();
            await _unitOfWork.CommitTransactionAsync();

            return true;
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync();
            return false;
        }
    }

    public async Task<List<Expense>> BulkImportExpensesAsync(string tabSeparatedData)
    {
        var expenses = new List<Expense>();
        var lines = tabSeparatedData.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var allAccounts = (await _unitOfWork.Accounts.GetAllAsync()).ToList();
        var dataLines = lines.Skip(1);
        var planId = _planContext.ActivePlanId;

        foreach (var line in dataLines)
        {
            var columns = line.Split('\t');
            if (columns.Length < 15) continue;

            try
            {
                var expense = new Expense
                {
                    Name = string.IsNullOrWhiteSpace(columns[0]) ? columns[1] : columns[0],
                    Description = columns[1],
                    CategoryId = 1,
                    Amount = ParseDecimal(columns[3]),
                    ExpenseType = columns[11],
                    AutoPay = ParseBoolean(columns[13]),
                    Frequency = string.IsNullOrWhiteSpace(columns[5]) ? "Monthly" : columns[5],
                    IsActive = true,
                    CreatedDate = DateTime.UtcNow,
                    BudgetPlanId = planId
                };

                if (int.TryParse(columns[4], out int dueDay) && dueDay > 0)
                {
                    var today = DateTime.Today;
                    var startDate = new DateTime(today.Year, today.Month, Math.Min(dueDay, DateTime.DaysInMonth(today.Year, today.Month)));
                    if (startDate < today)
                    {
                        startDate = startDate.AddMonths(1);
                    }
                    expense.StartDate = startDate;
                }
                else
                {
                    expense.StartDate = DateTime.Today;
                }

                if (!string.IsNullOrWhiteSpace(columns[12]))
                {
                    var paymentMethodName = columns[12].Trim();
                    var matchedAccount = allAccounts.FirstOrDefault(a =>
                        a.Name.Equals(paymentMethodName, StringComparison.OrdinalIgnoreCase));

                    if (matchedAccount != null)
                    {
                        expense.PaymentAccountId = matchedAccount.Id;
                    }
                }

                if (!string.IsNullOrWhiteSpace(expense.Name) && expense.Amount > 0)
                {
                    expenses.Add(expense);
                }
            }
            catch (Exception)
            {
                continue;
            }
        }

        foreach (var expense in expenses)
        {
            await _unitOfWork.Expenses.AddAsync(expense);
        }

        await _unitOfWork.SaveChangesAsync();
        return expenses;
    }

    private static decimal ParseDecimal(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return 0;

        var cleanValue = value.Replace("$", "").Replace(",", "").Trim();
        if (decimal.TryParse(cleanValue, out decimal result))
            return result;
        return 0;
    }

    private static bool ParseBoolean(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var cleanValue = value.Trim().ToUpper();
        return cleanValue == "TRUE" || cleanValue == "YES" || cleanValue == "1";
    }

    public async Task<int> DeleteAllExpensesAsync()
    {
        var allExpenses = await _unitOfWork.Expenses.GetAllAsync();
        var expenseList = allExpenses.ToList();

        foreach (var expense in expenseList)
        {
            await _unitOfWork.Expenses.DeleteAsync(expense);
        }

        await _unitOfWork.SaveChangesAsync();
        return expenseList.Count;
    }

    // ---- Overlay helpers ----

    /// <summary>
    /// Splits the loaded entities into real and plan-only, loads overrides if a plan is active,
    /// and returns the merged list.
    /// </summary>
    private async Task<IReadOnlyList<Expense>> MergeWithOverridesAsync(IList<Expense> entities)
    {
        var planId = _planContext.ActivePlanId;
        if (planId == null)
        {
            // No plan active — entities are already filtered to real-only by the query filter.
            return (IReadOnlyList<Expense>)entities;
        }

        var reals = entities.Where(e => e.BudgetPlanId == null).ToList();
        var planOnly = entities.Where(e => e.BudgetPlanId == planId.Value).ToList();
        var overrides = (await _unitOfWork.ExpenseOverrides.GetAllAsync()).ToList();

        // Explicit nav-property hydration: load Categories/Accounts and pass lookups so the
        // returned clones have .Category and .PaymentAccount populated for UI display.
        var categoriesById = (await _unitOfWork.Categories.GetAllAsync()).ToDictionary(c => c.Id);
        var accountsById = (await _unitOfWork.Accounts.GetAllAsync()).ToDictionary(a => a.Id);

        return _overlay.MergeExpenses(reals, planOnly, overrides, categoriesById, accountsById);
    }

    private static void ApplyFieldsToEntity(Expense target, Expense incoming)
    {
        target.Name = incoming.Name;
        target.Description = incoming.Description;
        target.CategoryId = incoming.CategoryId;
        target.Amount = incoming.Amount;
        target.StartDate = DateTime.SpecifyKind(incoming.StartDate, DateTimeKind.Utc);
        target.EndDate = incoming.EndDate.HasValue
            ? DateTime.SpecifyKind(incoming.EndDate.Value, DateTimeKind.Utc)
            : null;
        target.Frequency = incoming.Frequency;
        target.FrequencyInterval = incoming.FrequencyInterval;
        target.ExpenseType = incoming.ExpenseType;
        target.AutoPay = incoming.AutoPay;
        target.PaymentAccountId = incoming.PaymentAccountId;
        target.IsActive = incoming.IsActive;
        ApplyMatchFields(target, incoming);
        target.UpdatedDate = DateTime.UtcNow;
    }

    /// <summary>
    /// Amount policy and match alias are real-budget columns. A plan edit still writes
    /// them onto the real row; they are intentionally absent from ExpenseOverride.
    /// Incoming values replace the stored ones, including a default of Unset and a null alias.
    /// </summary>
    private static void ApplyMatchFields(Expense target, Expense incoming)
    {
        var policy = AmountPolicies.Normalize(incoming.AmountPolicy);
        var alias = string.IsNullOrWhiteSpace(incoming.MatchAlias) ? null : incoming.MatchAlias.Trim();
        if (target.AmountPolicy == policy && target.MatchAlias == alias)
            return;

        target.AmountPolicy = policy;
        target.MatchAlias = alias;
        target.UpdatedDate = DateTime.UtcNow;
    }

    /// <summary>
    /// Diffs the incoming entity against the real entity and persists the result as an
    /// ExpenseOverride row. Returns the merged view (what the plan sees after the write).
    /// </summary>
    private async Task<Expense> UpsertOverrideAsync(int planId, Expense real, Expense incoming)
    {
        var existing = (await _unitOfWork.ExpenseOverrides.FindAsync(
            o => o.BudgetPlanId == planId && o.ExpenseId == real.Id)).FirstOrDefault();

        var ov = existing ?? new ExpenseOverride
        {
            BudgetPlanId = planId,
            ExpenseId = real.Id,
            CreatedDate = DateTime.UtcNow,
            OverriddenFields = string.Empty
        };

        // Tombstoned overrides become un-tombstoned when re-edited
        ov.IsTombstone = false;

        var incomingStart = DateTime.SpecifyKind(incoming.StartDate, DateTimeKind.Utc);
        var incomingEnd = incoming.EndDate.HasValue
            ? DateTime.SpecifyKind(incoming.EndDate.Value, DateTimeKind.Utc)
            : (DateTime?)null;

        var fields = PlanOverlayService.ParseOverriddenFields(ov.OverriddenFields);

        PlanOverlayService.DiffField(real.Name, incoming.Name, nameof(Expense.Name), fields, v => ov.Name = v);
        PlanOverlayService.DiffField(real.Description, incoming.Description, nameof(Expense.Description), fields, v => ov.Description = v);
        PlanOverlayService.DiffField(real.Amount, incoming.Amount, nameof(Expense.Amount), fields, v => ov.Amount = v);
        PlanOverlayService.DiffField(real.StartDate, incomingStart, nameof(Expense.StartDate), fields, v => ov.StartDate = v);
        PlanOverlayService.DiffField(real.EndDate, incomingEnd, nameof(Expense.EndDate), fields, v => ov.EndDate = v);
        PlanOverlayService.DiffField(real.Frequency, incoming.Frequency, nameof(Expense.Frequency), fields, v => ov.Frequency = v);
        PlanOverlayService.DiffField(real.FrequencyInterval, incoming.FrequencyInterval, nameof(Expense.FrequencyInterval), fields, v => ov.FrequencyInterval = v);
        PlanOverlayService.DiffField(real.ExpenseType, incoming.ExpenseType, nameof(Expense.ExpenseType), fields, v => ov.ExpenseType = v);
        PlanOverlayService.DiffField(real.AutoPay, incoming.AutoPay, nameof(Expense.AutoPay), fields, v => ov.AutoPay = v);
        PlanOverlayService.DiffField(real.IsActive, incoming.IsActive, nameof(Expense.IsActive), fields, v => ov.IsActive = v);
        PlanOverlayService.DiffField(real.CategoryId, incoming.CategoryId, nameof(Expense.CategoryId), fields, v => ov.CategoryId = v);
        PlanOverlayService.DiffField(real.PaymentAccountId, incoming.PaymentAccountId, nameof(Expense.PaymentAccountId), fields, v => ov.PaymentAccountId = v);

        ov.OverriddenFields = PlanOverlayService.SerializeOverriddenFields(fields);
        ov.UpdatedDate = DateTime.UtcNow;

        if (existing == null)
            await _unitOfWork.ExpenseOverrides.AddAsync(ov);
        else
            await _unitOfWork.ExpenseOverrides.UpdateAsync(ov);

        await _unitOfWork.SaveChangesAsync();

        return (_overlay.MergeExpenses(new[] { real }, Array.Empty<Expense>(), new[] { ov })).First();
    }

}
