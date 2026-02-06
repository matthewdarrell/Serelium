using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

public class BudgetPlanService : IBudgetPlanService
{
    private readonly IUnitOfWork _unitOfWork;

    public BudgetPlanService(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public async Task<IEnumerable<BudgetPlan>> GetAllPlansAsync()
    {
        return await _unitOfWork.BudgetPlans.GetActivePlansAsync();
    }

    public async Task<BudgetPlan?> GetPlanAsync(int planId)
    {
        return await _unitOfWork.BudgetPlans.GetByIdAsync(planId);
    }

    public async Task<BudgetPlan> CreatePlanAsync(string name, string? description = null)
    {
        // Validate name uniqueness
        if (await _unitOfWork.BudgetPlans.PlanNameExistsAsync(name))
        {
            throw new InvalidOperationException($"A plan with the name '{name}' already exists.");
        }

        await _unitOfWork.BeginTransactionAsync();
        try
        {
            // Create the plan
            var plan = new BudgetPlan
            {
                Name = name,
                Description = description,
                IsActive = true,
                CreatedDate = DateTime.UtcNow
            };

            var createdPlan = await _unitOfWork.BudgetPlans.AddAsync(plan);
            await _unitOfWork.SaveChangesAsync();

            // Copy all real budget data to the plan
            await CopyRealBudgetToPlanAsync(createdPlan.Id);

            await _unitOfWork.CommitTransactionAsync();
            return createdPlan;
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync();
            throw;
        }
    }

    public async Task DeletePlanAsync(int planId)
    {
        var plan = await _unitOfWork.BudgetPlans.GetByIdAsync(planId);
        if (plan == null)
        {
            throw new InvalidOperationException($"Plan with ID {planId} not found.");
        }

        // Cascade delete will handle all related data (configured in DbContext)
        await _unitOfWork.BudgetPlans.DeleteAsync(plan);
        await _unitOfWork.SaveChangesAsync();
    }

    public async Task<BudgetPlan> RenamePlanAsync(int planId, string newName)
    {
        var plan = await _unitOfWork.BudgetPlans.GetByIdAsync(planId);
        if (plan == null)
        {
            throw new InvalidOperationException($"Plan with ID {planId} not found.");
        }

        // Validate name uniqueness
        if (await _unitOfWork.BudgetPlans.PlanNameExistsAsync(newName, planId))
        {
            throw new InvalidOperationException($"A plan with the name '{newName}' already exists.");
        }

        plan.Name = newName;
        plan.UpdatedDate = DateTime.UtcNow;
        await _unitOfWork.BudgetPlans.UpdateAsync(plan);
        await _unitOfWork.SaveChangesAsync();

        return plan;
    }

    public async Task ApplyPlanAsync(int planId)
    {
        var plan = await _unitOfWork.BudgetPlans.GetByIdAsync(planId);
        if (plan == null)
        {
            throw new InvalidOperationException($"Plan with ID {planId} not found.");
        }

        await _unitOfWork.BeginTransactionAsync();
        try
        {
            // Archive real budget as a new plan
            var archiveName = $"Archive {DateTime.Now:yyyy-MM-dd HH:mm:ss}";
            var archivePlan = new BudgetPlan
            {
                Name = archiveName,
                Description = "Auto-archived real budget before applying plan",
                IsActive = true,
                CreatedDate = DateTime.UtcNow
            };

            var createdArchive = await _unitOfWork.BudgetPlans.AddAsync(archivePlan);
            await _unitOfWork.SaveChangesAsync();

            // Move real budget data to archive (set BudgetPlanId to archive ID)
            await MoveRealBudgetToPlanAsync(createdArchive.Id);

            // Move plan data to real budget (set BudgetPlanId to null)
            await MovePlanToRealBudgetAsync(planId);

            // Delete the now-empty plan
            await _unitOfWork.BudgetPlans.DeleteAsync(plan);
            await _unitOfWork.SaveChangesAsync();

            await _unitOfWork.CommitTransactionAsync();
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync();
            throw;
        }
    }

    // Private helper methods for data copying

    private async Task CopyRealBudgetToPlanAsync(int targetPlanId)
    {
        // Get real budget data using IgnoreQueryFilters (bypasses the plan filter)
        var realCategories = await _unitOfWork.Categories
            .FindAsync(c => c.BudgetPlanId == null);

        var realAccounts = await _unitOfWork.Accounts
            .FindAsync(a => a.BudgetPlanId == null);

        var realExpenses = await _unitOfWork.Expenses
            .FindAsync(e => e.BudgetPlanId == null);

        var realIncomes = await _unitOfWork.Incomes
            .FindAsync(i => i.BudgetPlanId == null);

        var realTransfers = await _unitOfWork.Transfers
            .FindAsync(t => t.BudgetPlanId == null);

        var realExceptions = await _unitOfWork.RecurringItemExceptions
            .FindAsync(r => r.BudgetPlanId == null);

        // Copy categories first and build ID map
        var categoryIdMap = new Dictionary<int, int>();
        foreach (var category in realCategories)
        {
            var copy = new Category
            {
                Name = category.Name,
                Type = category.Type,
                Description = category.Description,
                Color = category.Color,
                IsActive = category.IsActive,
                CreatedDate = DateTime.UtcNow,
                BudgetPlanId = targetPlanId
            };

            var created = await _unitOfWork.Categories.AddAsync(copy);
            await _unitOfWork.SaveChangesAsync(); // Save to get new ID
            categoryIdMap[category.Id] = created.Id;
        }

        // Copy accounts and build ID map
        var accountIdMap = new Dictionary<int, int>();
        foreach (var account in realAccounts)
        {
            Account copy;

            // Handle TPT inheritance - check type and create appropriate subclass
            if (account is CreditCardAccount creditCard)
            {
                copy = new CreditCardAccount
                {
                    CreditLimit = creditCard.CreditLimit,
                    CurrentBalance = creditCard.CurrentBalance,
                    StatementBalance = creditCard.StatementBalance,
                    PaymentDate = creditCard.PaymentDate,
                    StatementDay = creditCard.StatementDay,
                    AutoPay = creditCard.AutoPay,
                    FixedRemaining = creditCard.FixedRemaining,
                    FlexibleRemaining = creditCard.FlexibleRemaining,
                    PaymentsPending = creditCard.PaymentsPending,
                    ProjectedBalance = creditCard.ProjectedBalance
                };
            }
            else if (account is LoanAccount loan)
            {
                copy = new LoanAccount
                {
                    LoanBalance = loan.LoanBalance,
                    MonthlyPayment = loan.MonthlyPayment,
                    InterestRate = loan.InterestRate,
                    PaymentAccountId = loan.PaymentAccountId // Will remap later if needed
                };
            }
            else if (account is SavingsAccount)
            {
                copy = new SavingsAccount();
            }
            else if (account is CheckingAccount)
            {
                copy = new CheckingAccount();
            }
            else
            {
                continue; // Unknown account type, skip
            }

            // Set base Account properties
            copy.Name = account.Name;
            copy.Balance = account.Balance;
            copy.Description = account.Description;
            copy.IsActive = account.IsActive;
            copy.CreatedDate = DateTime.UtcNow;
            copy.BudgetPlanId = targetPlanId;

            var created = await _unitOfWork.Accounts.AddAsync(copy);
            await _unitOfWork.SaveChangesAsync(); // Save to get new ID
            accountIdMap[account.Id] = created.Id;
        }

        // Copy expenses with remapped FKs and build ID map
        var expenseIdMap = new Dictionary<int, int>();
        foreach (var expense in realExpenses)
        {
            var copy = new Expense
            {
                Name = expense.Name,
                Description = expense.Description,
                Amount = expense.Amount,
                StartDate = expense.StartDate,
                EndDate = expense.EndDate,
                Frequency = expense.Frequency,
                ExpenseType = expense.ExpenseType,
                AutoPay = expense.AutoPay,
                IsActive = expense.IsActive,
                CreatedDate = DateTime.UtcNow,
                CategoryId = categoryIdMap[expense.CategoryId],
                PaymentAccountId = expense.PaymentAccountId.HasValue && accountIdMap.ContainsKey(expense.PaymentAccountId.Value)
                    ? accountIdMap[expense.PaymentAccountId.Value]
                    : null,
                BudgetPlanId = targetPlanId
            };

            var created = await _unitOfWork.Expenses.AddAsync(copy);
            await _unitOfWork.SaveChangesAsync();
            expenseIdMap[expense.Id] = created.Id;
        }

        // Copy incomes with remapped FKs and build ID map
        var incomeIdMap = new Dictionary<int, int>();
        foreach (var income in realIncomes)
        {
            var copy = new Income
            {
                Name = income.Name,
                Description = income.Description,
                Amount = income.Amount,
                StartDate = income.StartDate,
                EndDate = income.EndDate,
                Frequency = income.Frequency,
                IsAutoPay = income.IsAutoPay,
                IsActive = income.IsActive,
                CreatedDate = DateTime.UtcNow,
                CategoryId = categoryIdMap[income.CategoryId],
                DepositAccountId = income.DepositAccountId.HasValue && accountIdMap.ContainsKey(income.DepositAccountId.Value)
                    ? accountIdMap[income.DepositAccountId.Value]
                    : null,
                BudgetPlanId = targetPlanId
            };

            var created = await _unitOfWork.Incomes.AddAsync(copy);
            await _unitOfWork.SaveChangesAsync();
            incomeIdMap[income.Id] = created.Id;
        }

        // Copy transfers with remapped FKs and build ID map
        var transferIdMap = new Dictionary<int, int>();
        foreach (var transfer in realTransfers)
        {
            var copy = new Transfer
            {
                Name = transfer.Name,
                Description = transfer.Description,
                Amount = transfer.Amount,
                StartDate = transfer.StartDate,
                EndDate = transfer.EndDate,
                Frequency = transfer.Frequency,
                Notes = transfer.Notes,
                IsAutoPay = transfer.IsAutoPay,
                UseDynamicAmount = transfer.UseDynamicAmount,
                DynamicAmountType = transfer.DynamicAmountType,
                IsActive = transfer.IsActive,
                CreatedDate = DateTime.UtcNow,
                CategoryId = categoryIdMap[transfer.CategoryId],
                FromAccountId = transfer.FromAccountId.HasValue && accountIdMap.ContainsKey(transfer.FromAccountId.Value)
                    ? accountIdMap[transfer.FromAccountId.Value]
                    : null,
                ToAccountId = transfer.ToAccountId.HasValue && accountIdMap.ContainsKey(transfer.ToAccountId.Value)
                    ? accountIdMap[transfer.ToAccountId.Value]
                    : null,
                BudgetPlanId = targetPlanId
            };

            var created = await _unitOfWork.Transfers.AddAsync(copy);
            await _unitOfWork.SaveChangesAsync();
            transferIdMap[transfer.Id] = created.Id;
        }

        // Copy recurring item exceptions with remapped ItemId
        foreach (var exception in realExceptions)
        {
            var remappedItemId = exception.ItemType switch
            {
                "Expense" => expenseIdMap.TryGetValue(exception.ItemId, out var eid) ? eid : exception.ItemId,
                "Income" => incomeIdMap.TryGetValue(exception.ItemId, out var iid) ? iid : exception.ItemId,
                "Transfer" => transferIdMap.TryGetValue(exception.ItemId, out var tid) ? tid : exception.ItemId,
                _ => exception.ItemId
            };

            var copy = new RecurringItemException
            {
                ItemType = exception.ItemType,
                ItemId = remappedItemId,
                SkipDate = exception.SkipDate,
                AccountId = exception.AccountId.HasValue && accountIdMap.ContainsKey(exception.AccountId.Value)
                    ? accountIdMap[exception.AccountId.Value]
                    : null,
                Reason = exception.Reason,
                CreatedDate = DateTime.UtcNow,
                IsActive = exception.IsActive,
                BudgetPlanId = targetPlanId
            };

            await _unitOfWork.RecurringItemExceptions.AddAsync(copy);
        }

        await _unitOfWork.SaveChangesAsync();
    }

    private async Task MoveRealBudgetToPlanAsync(int targetPlanId)
    {
        // Move real budget data to a plan by setting BudgetPlanId
        var realCategories = await _unitOfWork.Categories.FindAsync(c => c.BudgetPlanId == null);
        var realAccounts = await _unitOfWork.Accounts.FindAsync(a => a.BudgetPlanId == null);
        var realExpenses = await _unitOfWork.Expenses.FindAsync(e => e.BudgetPlanId == null);
        var realIncomes = await _unitOfWork.Incomes.FindAsync(i => i.BudgetPlanId == null);
        var realTransfers = await _unitOfWork.Transfers.FindAsync(t => t.BudgetPlanId == null);
        var realExceptions = await _unitOfWork.RecurringItemExceptions.FindAsync(r => r.BudgetPlanId == null);

        foreach (var category in realCategories)
        {
            category.BudgetPlanId = targetPlanId;
            await _unitOfWork.Categories.UpdateAsync(category);
        }

        foreach (var account in realAccounts)
        {
            account.BudgetPlanId = targetPlanId;
            await _unitOfWork.Accounts.UpdateAsync(account);
        }

        foreach (var expense in realExpenses)
        {
            expense.BudgetPlanId = targetPlanId;
            await _unitOfWork.Expenses.UpdateAsync(expense);
        }

        foreach (var income in realIncomes)
        {
            income.BudgetPlanId = targetPlanId;
            await _unitOfWork.Incomes.UpdateAsync(income);
        }

        foreach (var transfer in realTransfers)
        {
            transfer.BudgetPlanId = targetPlanId;
            await _unitOfWork.Transfers.UpdateAsync(transfer);
        }

        foreach (var exception in realExceptions)
        {
            exception.BudgetPlanId = targetPlanId;
            await _unitOfWork.RecurringItemExceptions.UpdateAsync(exception);
        }

        await _unitOfWork.SaveChangesAsync();
    }

    private async Task MovePlanToRealBudgetAsync(int sourcePlanId)
    {
        // Move plan data to real budget by setting BudgetPlanId to null
        // Must use FindUnfilteredAsync to bypass global query filter (which scopes to current plan context)
        var planCategories = await _unitOfWork.Categories.FindUnfilteredAsync(c => c.BudgetPlanId == sourcePlanId);
        var planAccounts = await _unitOfWork.Accounts.FindUnfilteredAsync(a => a.BudgetPlanId == sourcePlanId);
        var planExpenses = await _unitOfWork.Expenses.FindUnfilteredAsync(e => e.BudgetPlanId == sourcePlanId);
        var planIncomes = await _unitOfWork.Incomes.FindUnfilteredAsync(i => i.BudgetPlanId == sourcePlanId);
        var planTransfers = await _unitOfWork.Transfers.FindUnfilteredAsync(t => t.BudgetPlanId == sourcePlanId);
        var planExceptions = await _unitOfWork.RecurringItemExceptions.FindUnfilteredAsync(r => r.BudgetPlanId == sourcePlanId);

        foreach (var category in planCategories)
        {
            category.BudgetPlanId = null;
            await _unitOfWork.Categories.UpdateAsync(category);
        }

        foreach (var account in planAccounts)
        {
            account.BudgetPlanId = null;
            await _unitOfWork.Accounts.UpdateAsync(account);
        }

        foreach (var expense in planExpenses)
        {
            expense.BudgetPlanId = null;
            await _unitOfWork.Expenses.UpdateAsync(expense);
        }

        foreach (var income in planIncomes)
        {
            income.BudgetPlanId = null;
            await _unitOfWork.Incomes.UpdateAsync(income);
        }

        foreach (var transfer in planTransfers)
        {
            transfer.BudgetPlanId = null;
            await _unitOfWork.Transfers.UpdateAsync(transfer);
        }

        foreach (var exception in planExceptions)
        {
            exception.BudgetPlanId = null;
            await _unitOfWork.RecurringItemExceptions.UpdateAsync(exception);
        }

        await _unitOfWork.SaveChangesAsync();
    }
}
