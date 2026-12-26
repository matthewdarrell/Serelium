using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

/// <summary>
/// Manages BudgetPlan CRUD and the apply-plan workflow under the diff/overlay model.
///
/// Plans store only:
///   - per-field overrides on real entities (XxxOverride rows)
///   - tombstone overrides that hide a real entity in the plan
///   - plan-only entities (Account/Expense/Income/Transfer/Category with BudgetPlanId == planId)
///   - plan-scoped RecurringItemExceptions
///
/// Creating a plan does NOT copy real-budget data — plans inherit real data automatically.
/// Cloning a plan copies only the plan's overrides and plan-only entities (not the real budget).
/// Applying a plan writes its overrides into real entities, promotes plan-only entities to real,
/// applies tombstones (hard-deletes real entities), then deletes the plan.
/// </summary>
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
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidOperationException("Plan name cannot be empty.");

        if (await _unitOfWork.BudgetPlans.PlanNameExistsAsync(name))
            throw new InvalidOperationException($"A plan with the name '{name}' already exists.");

        var plan = new BudgetPlan
        {
            Name = name,
            Description = description,
            IsActive = true,
            CreatedDate = DateTime.UtcNow
        };

        var createdPlan = await _unitOfWork.BudgetPlans.AddAsync(plan);
        await _unitOfWork.SaveChangesAsync();
        return createdPlan;
    }

    public async Task DeletePlanAsync(int planId)
    {
        var plan = await _unitOfWork.BudgetPlans.GetByIdAsync(planId);
        if (plan == null)
            throw new InvalidOperationException($"Plan with ID {planId} not found.");

        // Cascade deletes plan-only entities, override rows, and RecurringItemExceptions
        // via FK rules in BudgetDbContext.
        await _unitOfWork.BudgetPlans.DeleteAsync(plan);
        await _unitOfWork.SaveChangesAsync();
    }

    public async Task<BudgetPlan> RenamePlanAsync(int planId, string newName)
    {
        var plan = await _unitOfWork.BudgetPlans.GetByIdAsync(planId);
        if (plan == null)
            throw new InvalidOperationException($"Plan with ID {planId} not found.");

        if (await _unitOfWork.BudgetPlans.PlanNameExistsAsync(newName, planId))
            throw new InvalidOperationException($"A plan with the name '{newName}' already exists.");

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
            throw new InvalidOperationException($"Plan with ID {planId} not found.");

        await _unitOfWork.BeginTransactionAsync();
        try
        {
            // 1. Apply Expense overrides
            var expenseOverrides = (await _unitOfWork.ExpenseOverrides
                .FindUnfilteredAsync(o => o.BudgetPlanId == planId)).ToList();
            foreach (var ov in expenseOverrides)
            {
                if (ov.IsTombstone)
                {
                    await _unitOfWork.Expenses.DeleteAsync(ov.ExpenseId);
                }
                else
                {
                    var real = (await _unitOfWork.Expenses
                        .FindUnfilteredAsync(e => e.Id == ov.ExpenseId)).FirstOrDefault();
                    if (real != null) ApplyExpenseOverrideToReal(real, ov);
                }
            }

            // 2. Apply Income overrides
            var incomeOverrides = (await _unitOfWork.IncomeOverrides
                .FindUnfilteredAsync(o => o.BudgetPlanId == planId)).ToList();
            foreach (var ov in incomeOverrides)
            {
                if (ov.IsTombstone)
                {
                    await _unitOfWork.Incomes.DeleteAsync(ov.IncomeId);
                }
                else
                {
                    var real = (await _unitOfWork.Incomes
                        .FindUnfilteredAsync(i => i.Id == ov.IncomeId)).FirstOrDefault();
                    if (real != null) ApplyIncomeOverrideToReal(real, ov);
                }
            }

            // 3. Apply Transfer overrides
            var transferOverrides = (await _unitOfWork.TransferOverrides
                .FindUnfilteredAsync(o => o.BudgetPlanId == planId)).ToList();
            foreach (var ov in transferOverrides)
            {
                if (ov.IsTombstone)
                {
                    await _unitOfWork.Transfers.DeleteAsync(ov.TransferId);
                }
                else
                {
                    var real = (await _unitOfWork.Transfers
                        .FindUnfilteredAsync(t => t.Id == ov.TransferId)).FirstOrDefault();
                    if (real != null) ApplyTransferOverrideToReal(real, ov);
                }
            }

            // 4. Apply Account overrides
            var accountOverrides = (await _unitOfWork.AccountOverrides
                .FindUnfilteredAsync(o => o.BudgetPlanId == planId)).ToList();
            foreach (var ov in accountOverrides)
            {
                if (ov.IsTombstone)
                {
                    var realAccount = await _unitOfWork.Accounts.GetByIdAsync(ov.AccountId);
                    if (realAccount != null) await _unitOfWork.Accounts.DeleteAsync(realAccount);
                }
                else
                {
                    var real = (await _unitOfWork.Accounts
                        .FindUnfilteredAsync(a => a.Id == ov.AccountId)).FirstOrDefault();
                    if (real != null) ApplyAccountOverrideToReal(real, ov);
                }
            }

            await _unitOfWork.SaveChangesAsync();

            // 5. Promote plan-only entities (set BudgetPlanId = null)
            await PromotePlanOnlyEntitiesAsync(planId);

            // 6. Delete the plan (cascades remaining overrides, plan-scoped RecurringItemExceptions)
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

    public async Task<BudgetPlan> ClonePlanAsync(int sourcePlanId, string name, string? description = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidOperationException("Plan name cannot be empty.");

        if (await _unitOfWork.BudgetPlans.PlanNameExistsAsync(name))
            throw new InvalidOperationException($"A plan with the name '{name}' already exists.");

        var sourcePlan = await _unitOfWork.BudgetPlans.GetByIdAsync(sourcePlanId);
        if (sourcePlan == null)
            throw new InvalidOperationException($"Plan with ID {sourcePlanId} not found.");

        await _unitOfWork.BeginTransactionAsync();
        try
        {
            var plan = new BudgetPlan
            {
                Name = name,
                Description = description,
                IsActive = true,
                CreatedDate = DateTime.UtcNow
            };
            var createdPlan = await _unitOfWork.BudgetPlans.AddAsync(plan);
            await _unitOfWork.SaveChangesAsync();

            await CopyPlanOverlayAsync(sourcePlanId, createdPlan.Id);

            await _unitOfWork.CommitTransactionAsync();
            return createdPlan;
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync();
            throw;
        }
    }

    // ---- Internal helpers ----

    private async Task PromotePlanOnlyEntitiesAsync(int planId)
    {
        // Categories are not plan-scopable — they live only in real budget. Skip them here.
        foreach (var a in await _unitOfWork.Accounts.FindUnfilteredAsync(e => e.BudgetPlanId == planId))
            a.BudgetPlanId = null;

        foreach (var e in await _unitOfWork.Expenses.FindUnfilteredAsync(x => x.BudgetPlanId == planId))
            e.BudgetPlanId = null;

        foreach (var i in await _unitOfWork.Incomes.FindUnfilteredAsync(x => x.BudgetPlanId == planId))
            i.BudgetPlanId = null;

        foreach (var t in await _unitOfWork.Transfers.FindUnfilteredAsync(x => x.BudgetPlanId == planId))
            t.BudgetPlanId = null;
    }

    /// <summary>
    /// Copies override rows and plan-only entities from one plan to another (used by ClonePlanAsync).
    /// Plan-only entities are deep-copied with new IDs; overrides reference real entities so their
    /// target IDs are unchanged.
    /// </summary>
    private async Task CopyPlanOverlayAsync(int sourcePlanId, int targetPlanId)
    {
        // Plan-only entities → deep-copy. Build ID maps for FKs between plan-only items.
        // Categories are not plan-scopable — they're shared reference data; nothing to copy.
        var accountIdMap = new Dictionary<int, int>();
        var expenseIdMap = new Dictionary<int, int>();
        var incomeIdMap = new Dictionary<int, int>();
        var transferIdMap = new Dictionary<int, int>();

        foreach (var src in await _unitOfWork.Accounts.FindUnfilteredAsync(a => a.BudgetPlanId == sourcePlanId))
        {
            Account copy = src switch
            {
                CreditCardAccount cc => new CreditCardAccount
                {
                    Name = cc.Name, Balance = cc.Balance, Description = cc.Description, IsActive = cc.IsActive,
                    CreatedDate = DateTime.UtcNow, BudgetPlanId = targetPlanId,
                    CreditLimit = cc.CreditLimit, CurrentBalance = cc.CurrentBalance,
                    StatementBalance = cc.StatementBalance, LastStatementDate = cc.LastStatementDate,
                    FixedRemaining = cc.FixedRemaining, FlexibleRemaining = cc.FlexibleRemaining,
                    PaymentsPending = cc.PaymentsPending, PaymentDate = cc.PaymentDate,
                    StatementDay = cc.StatementDay, AutoPay = cc.AutoPay, ProjectedBalance = cc.ProjectedBalance,
                    AccruesInterest = cc.AccruesInterest, Apr = cc.Apr,
                    InterestPostingDay = cc.InterestPostingDay, PromoAprEndDate = cc.PromoAprEndDate
                },
                LoanAccount loan => new LoanAccount
                {
                    Name = loan.Name, Balance = loan.Balance, Description = loan.Description, IsActive = loan.IsActive,
                    CreatedDate = DateTime.UtcNow, BudgetPlanId = targetPlanId,
                    LoanBalance = loan.LoanBalance, MonthlyPayment = loan.MonthlyPayment,
                    InterestRate = loan.InterestRate, PaymentDay = loan.PaymentDay,
                    OriginalAmount = loan.OriginalAmount, StartDate = loan.StartDate,
                    FirstPaymentDate = loan.FirstPaymentDate, MaturityDate = loan.MaturityDate,
                    AccruedInterest = loan.AccruedInterest, BalanceAsOfDate = loan.BalanceAsOfDate,
                    InterestMethod = loan.InterestMethod
                    // PaymentAccountId remapped in a second pass below
                },
                SavingsAccount sa => new SavingsAccount
                {
                    Name = sa.Name, Balance = sa.Balance, Description = sa.Description, IsActive = sa.IsActive,
                    CreatedDate = DateTime.UtcNow, BudgetPlanId = targetPlanId,
                    Apy = sa.Apy, InterestPostingDay = sa.InterestPostingDay
                },
                CheckingAccount ca => new CheckingAccount
                {
                    Name = ca.Name, Balance = ca.Balance, Description = ca.Description, IsActive = ca.IsActive,
                    CreatedDate = DateTime.UtcNow, BudgetPlanId = targetPlanId,
                    Apy = ca.Apy, InterestPostingDay = ca.InterestPostingDay
                },
                _ => throw new NotSupportedException($"Unknown account type {src.GetType().Name}")
            };
            var created = await _unitOfWork.Accounts.AddAsync(copy);
            await _unitOfWork.SaveChangesAsync();
            accountIdMap[src.Id] = created.Id;
        }

        // Second pass for LoanAccount.PaymentAccountId after all accounts have IDs.
        foreach (var src in await _unitOfWork.Accounts.FindUnfilteredAsync(a => a.BudgetPlanId == sourcePlanId))
        {
            if (src is LoanAccount srcLoan && srcLoan.PaymentAccountId.HasValue)
            {
                var copyId = accountIdMap[src.Id];
                var copy = (LoanAccount)(await _unitOfWork.Accounts.GetByIdAsync(copyId))!;
                copy.PaymentAccountId = accountIdMap.TryGetValue(srcLoan.PaymentAccountId.Value, out var mapped)
                    ? mapped
                    : srcLoan.PaymentAccountId; // FK to real account passes through
                await _unitOfWork.Accounts.UpdateAsync(copy);
            }
        }

        foreach (var src in await _unitOfWork.Expenses.FindUnfilteredAsync(e => e.BudgetPlanId == sourcePlanId))
        {
            var copy = new Expense
            {
                Name = src.Name, Description = src.Description, Amount = src.Amount,
                StartDate = src.StartDate, EndDate = src.EndDate,
                Frequency = src.Frequency, FrequencyInterval = src.FrequencyInterval, ExpenseType = src.ExpenseType,
                AmountPolicy = src.AmountPolicy, MatchAlias = src.MatchAlias,
                AutoPay = src.AutoPay, IsActive = src.IsActive,
                CreatedDate = DateTime.UtcNow,
                CategoryId = src.CategoryId,
                PaymentAccountId = src.PaymentAccountId.HasValue && accountIdMap.TryGetValue(src.PaymentAccountId.Value, out var aId)
                    ? aId : src.PaymentAccountId,
                BudgetPlanId = targetPlanId
            };
            var created = await _unitOfWork.Expenses.AddAsync(copy);
            await _unitOfWork.SaveChangesAsync();
            expenseIdMap[src.Id] = created.Id;
        }

        foreach (var src in await _unitOfWork.Incomes.FindUnfilteredAsync(i => i.BudgetPlanId == sourcePlanId))
        {
            var copy = new Income
            {
                Name = src.Name, Description = src.Description, Amount = src.Amount,
                StartDate = src.StartDate, EndDate = src.EndDate,
                Frequency = src.Frequency, FrequencyInterval = src.FrequencyInterval, IsAutoPay = src.IsAutoPay, IsActive = src.IsActive,
                CreatedDate = DateTime.UtcNow,
                CategoryId = src.CategoryId,
                DepositAccountId = src.DepositAccountId.HasValue && accountIdMap.TryGetValue(src.DepositAccountId.Value, out var aId)
                    ? aId : src.DepositAccountId,
                BudgetPlanId = targetPlanId
            };
            var created = await _unitOfWork.Incomes.AddAsync(copy);
            await _unitOfWork.SaveChangesAsync();
            incomeIdMap[src.Id] = created.Id;
        }

        foreach (var src in await _unitOfWork.Transfers.FindUnfilteredAsync(t => t.BudgetPlanId == sourcePlanId))
        {
            var copy = new Transfer
            {
                Name = src.Name, Description = src.Description, Amount = src.Amount,
                StartDate = src.StartDate, EndDate = src.EndDate,
                Frequency = src.Frequency, FrequencyInterval = src.FrequencyInterval, Notes = src.Notes,
                IsAutoPay = src.IsAutoPay, UseDynamicAmount = src.UseDynamicAmount, DynamicAmountType = src.DynamicAmountType,
                IsActive = src.IsActive, CreatedDate = DateTime.UtcNow,
                CategoryId = src.CategoryId,
                FromAccountId = src.FromAccountId.HasValue && accountIdMap.TryGetValue(src.FromAccountId.Value, out var fId)
                    ? fId : src.FromAccountId,
                ToAccountId = src.ToAccountId.HasValue && accountIdMap.TryGetValue(src.ToAccountId.Value, out var tId)
                    ? tId : src.ToAccountId,
                BudgetPlanId = targetPlanId
            };
            var created = await _unitOfWork.Transfers.AddAsync(copy);
            await _unitOfWork.SaveChangesAsync();
            transferIdMap[src.Id] = created.Id;
        }

        // Override rows → copy by value, target IDs unchanged (overrides reference real entities)
        foreach (var src in await _unitOfWork.ExpenseOverrides.FindUnfilteredAsync(o => o.BudgetPlanId == sourcePlanId))
        {
            await _unitOfWork.ExpenseOverrides.AddAsync(new ExpenseOverride
            {
                BudgetPlanId = targetPlanId, ExpenseId = src.ExpenseId, IsTombstone = src.IsTombstone,
                Name = src.Name, Description = src.Description, Amount = src.Amount,
                StartDate = src.StartDate, EndDate = src.EndDate, Frequency = src.Frequency, FrequencyInterval = src.FrequencyInterval,
                ExpenseType = src.ExpenseType, AutoPay = src.AutoPay, IsActive = src.IsActive,
                CategoryId = src.CategoryId, PaymentAccountId = src.PaymentAccountId,
                OverriddenFields = src.OverriddenFields,
                CreatedDate = DateTime.UtcNow
            });
        }
        foreach (var src in await _unitOfWork.IncomeOverrides.FindUnfilteredAsync(o => o.BudgetPlanId == sourcePlanId))
        {
            await _unitOfWork.IncomeOverrides.AddAsync(new IncomeOverride
            {
                BudgetPlanId = targetPlanId, IncomeId = src.IncomeId, IsTombstone = src.IsTombstone,
                Name = src.Name, Description = src.Description, Amount = src.Amount,
                StartDate = src.StartDate, EndDate = src.EndDate, Frequency = src.Frequency, FrequencyInterval = src.FrequencyInterval,
                IsAutoPay = src.IsAutoPay, IsActive = src.IsActive,
                CategoryId = src.CategoryId, DepositAccountId = src.DepositAccountId,
                OverriddenFields = src.OverriddenFields,
                CreatedDate = DateTime.UtcNow
            });
        }
        foreach (var src in await _unitOfWork.TransferOverrides.FindUnfilteredAsync(o => o.BudgetPlanId == sourcePlanId))
        {
            await _unitOfWork.TransferOverrides.AddAsync(new TransferOverride
            {
                BudgetPlanId = targetPlanId, TransferId = src.TransferId, IsTombstone = src.IsTombstone,
                Name = src.Name, Description = src.Description, Amount = src.Amount,
                StartDate = src.StartDate, EndDate = src.EndDate, Frequency = src.Frequency, FrequencyInterval = src.FrequencyInterval, Notes = src.Notes,
                IsAutoPay = src.IsAutoPay, UseDynamicAmount = src.UseDynamicAmount, DynamicAmountType = src.DynamicAmountType,
                IsActive = src.IsActive, CategoryId = src.CategoryId,
                FromAccountId = src.FromAccountId, ToAccountId = src.ToAccountId,
                OverriddenFields = src.OverriddenFields,
                CreatedDate = DateTime.UtcNow
            });
        }
        foreach (var src in await _unitOfWork.AccountOverrides.FindUnfilteredAsync(o => o.BudgetPlanId == sourcePlanId))
        {
            await _unitOfWork.AccountOverrides.AddAsync(new AccountOverride
            {
                BudgetPlanId = targetPlanId, AccountId = src.AccountId, IsTombstone = src.IsTombstone,
                Name = src.Name, Balance = src.Balance, Description = src.Description, IsActive = src.IsActive,
                CreditLimit = src.CreditLimit, CurrentBalance = src.CurrentBalance, StatementBalance = src.StatementBalance,
                LastStatementDate = src.LastStatementDate, FixedRemaining = src.FixedRemaining,
                FlexibleRemaining = src.FlexibleRemaining, PaymentsPending = src.PaymentsPending,
                PaymentDate = src.PaymentDate, StatementDay = src.StatementDay, AutoPay = src.AutoPay,
                ProjectedBalance = src.ProjectedBalance,
                AccruesInterest = src.AccruesInterest, Apr = src.Apr, PromoAprEndDate = src.PromoAprEndDate,
                Apy = src.Apy, InterestPostingDay = src.InterestPostingDay,
                LoanBalance = src.LoanBalance, MonthlyPayment = src.MonthlyPayment,
                InterestRate = src.InterestRate, PaymentDay = src.PaymentDay,
                LoanPaymentAccountId = src.LoanPaymentAccountId,
                OverriddenFields = src.OverriddenFields,
                CreatedDate = DateTime.UtcNow
            });
        }

        // Copy plan-scoped RecurringItemExceptions, remapping plan-only ItemIds where applicable.
        foreach (var src in await _unitOfWork.RecurringItemExceptions
            .FindUnfilteredAsync(r => r.BudgetPlanId == sourcePlanId))
        {
            var remappedItemId = src.ItemType switch
            {
                "Expense" => expenseIdMap.TryGetValue(src.ItemId, out var eId) ? eId : src.ItemId,
                "Income" => incomeIdMap.TryGetValue(src.ItemId, out var iId) ? iId : src.ItemId,
                "Transfer" => transferIdMap.TryGetValue(src.ItemId, out var tId) ? tId : src.ItemId,
                // A loan exception is keyed by the loan account id, so it follows the account copy.
                "Loan" => accountIdMap.TryGetValue(src.ItemId, out var lId) ? lId : src.ItemId,
                _ => src.ItemId
            };
            await _unitOfWork.RecurringItemExceptions.AddAsync(new RecurringItemException
            {
                ItemType = src.ItemType,
                ItemId = remappedItemId,
                SkipDate = src.SkipDate,
                AccountId = src.AccountId.HasValue && accountIdMap.TryGetValue(src.AccountId.Value, out var aId)
                    ? aId : src.AccountId,
                AmountOverride = src.AmountOverride,
                DateOverride = src.DateOverride,
                Reason = src.Reason,
                CreatedDate = DateTime.UtcNow,
                IsActive = src.IsActive,
                BudgetPlanId = targetPlanId
            });
        }

        await _unitOfWork.SaveChangesAsync();
    }

    // ---- Apply override field-by-field helpers ----

    private static void ApplyExpenseOverrideToReal(Expense real, ExpenseOverride ov)
    {
        // AmountPolicy and MatchAlias are not on ExpenseOverride. Leave the real row's values.
        var fields = PlanOverlayService.ParseOverriddenFields(ov.OverriddenFields);
        if (fields.Contains(nameof(Expense.Name)) && ov.Name != null) real.Name = ov.Name;
        if (fields.Contains(nameof(Expense.Description)) && ov.Description != null) real.Description = ov.Description;
        if (fields.Contains(nameof(Expense.Amount)) && ov.Amount.HasValue) real.Amount = ov.Amount.Value;
        if (fields.Contains(nameof(Expense.StartDate)) && ov.StartDate.HasValue) real.StartDate = ov.StartDate.Value;
        if (fields.Contains(nameof(Expense.EndDate))) real.EndDate = ov.EndDate;
        if (fields.Contains(nameof(Expense.Frequency)) && ov.Frequency != null) real.Frequency = ov.Frequency;
        if (fields.Contains(nameof(Expense.FrequencyInterval))) real.FrequencyInterval = ov.FrequencyInterval;
        if (fields.Contains(nameof(Expense.ExpenseType)) && ov.ExpenseType != null) real.ExpenseType = ov.ExpenseType;
        if (fields.Contains(nameof(Expense.AutoPay)) && ov.AutoPay.HasValue) real.AutoPay = ov.AutoPay.Value;
        if (fields.Contains(nameof(Expense.IsActive)) && ov.IsActive.HasValue) real.IsActive = ov.IsActive.Value;
        if (fields.Contains(nameof(Expense.CategoryId)) && ov.CategoryId.HasValue) real.CategoryId = ov.CategoryId.Value;
        if (fields.Contains(nameof(Expense.PaymentAccountId))) real.PaymentAccountId = ov.PaymentAccountId;
        real.UpdatedDate = DateTime.UtcNow;
    }

    private static void ApplyIncomeOverrideToReal(Income real, IncomeOverride ov)
    {
        var fields = PlanOverlayService.ParseOverriddenFields(ov.OverriddenFields);
        if (fields.Contains(nameof(Income.Name)) && ov.Name != null) real.Name = ov.Name;
        if (fields.Contains(nameof(Income.Description)) && ov.Description != null) real.Description = ov.Description;
        if (fields.Contains(nameof(Income.Amount)) && ov.Amount.HasValue) real.Amount = ov.Amount.Value;
        if (fields.Contains(nameof(Income.StartDate)) && ov.StartDate.HasValue) real.StartDate = ov.StartDate.Value;
        if (fields.Contains(nameof(Income.EndDate))) real.EndDate = ov.EndDate;
        if (fields.Contains(nameof(Income.Frequency)) && ov.Frequency != null) real.Frequency = ov.Frequency;
        if (fields.Contains(nameof(Income.FrequencyInterval))) real.FrequencyInterval = ov.FrequencyInterval;
        if (fields.Contains(nameof(Income.IsAutoPay)) && ov.IsAutoPay.HasValue) real.IsAutoPay = ov.IsAutoPay.Value;
        if (fields.Contains(nameof(Income.IsActive)) && ov.IsActive.HasValue) real.IsActive = ov.IsActive.Value;
        if (fields.Contains(nameof(Income.CategoryId)) && ov.CategoryId.HasValue) real.CategoryId = ov.CategoryId.Value;
        if (fields.Contains(nameof(Income.DepositAccountId))) real.DepositAccountId = ov.DepositAccountId;
        real.UpdatedDate = DateTime.UtcNow;
    }

    private static void ApplyTransferOverrideToReal(Transfer real, TransferOverride ov)
    {
        var fields = PlanOverlayService.ParseOverriddenFields(ov.OverriddenFields);
        if (fields.Contains(nameof(Transfer.Name)) && ov.Name != null) real.Name = ov.Name;
        if (fields.Contains(nameof(Transfer.Description)) && ov.Description != null) real.Description = ov.Description;
        if (fields.Contains(nameof(Transfer.Amount)) && ov.Amount.HasValue) real.Amount = ov.Amount.Value;
        if (fields.Contains(nameof(Transfer.StartDate)) && ov.StartDate.HasValue) real.StartDate = ov.StartDate.Value;
        if (fields.Contains(nameof(Transfer.EndDate))) real.EndDate = ov.EndDate;
        if (fields.Contains(nameof(Transfer.Frequency)) && ov.Frequency != null) real.Frequency = ov.Frequency;
        if (fields.Contains(nameof(Transfer.FrequencyInterval))) real.FrequencyInterval = ov.FrequencyInterval;
        if (fields.Contains(nameof(Transfer.Notes)) && ov.Notes != null) real.Notes = ov.Notes;
        if (fields.Contains(nameof(Transfer.IsAutoPay)) && ov.IsAutoPay.HasValue) real.IsAutoPay = ov.IsAutoPay.Value;
        if (fields.Contains(nameof(Transfer.UseDynamicAmount)) && ov.UseDynamicAmount.HasValue) real.UseDynamicAmount = ov.UseDynamicAmount.Value;
        if (fields.Contains(nameof(Transfer.DynamicAmountType))) real.DynamicAmountType = ov.DynamicAmountType;
        if (fields.Contains(nameof(Transfer.IsActive)) && ov.IsActive.HasValue) real.IsActive = ov.IsActive.Value;
        if (fields.Contains(nameof(Transfer.CategoryId)) && ov.CategoryId.HasValue) real.CategoryId = ov.CategoryId.Value;
        if (fields.Contains(nameof(Transfer.FromAccountId))) real.FromAccountId = ov.FromAccountId;
        if (fields.Contains(nameof(Transfer.ToAccountId))) real.ToAccountId = ov.ToAccountId;
        real.UpdatedDate = DateTime.UtcNow;
    }

    private static void ApplyAccountOverrideToReal(Account real, AccountOverride ov)
    {
        var fields = PlanOverlayService.ParseOverriddenFields(ov.OverriddenFields);
        if (fields.Contains(nameof(Account.Name)) && ov.Name != null) real.Name = ov.Name;
        if (fields.Contains(nameof(Account.Balance)) && ov.Balance.HasValue) real.Balance = ov.Balance.Value;
        if (fields.Contains(nameof(Account.Description))) real.Description = ov.Description;
        if (fields.Contains(nameof(Account.IsActive)) && ov.IsActive.HasValue) real.IsActive = ov.IsActive.Value;
        real.UpdatedDate = DateTime.UtcNow;

        if (real is CreditCardAccount cc)
        {
            if (fields.Contains(nameof(CreditCardAccount.CreditLimit))) cc.CreditLimit = ov.CreditLimit;
            if (fields.Contains(nameof(CreditCardAccount.CurrentBalance)) && ov.CurrentBalance.HasValue) cc.CurrentBalance = ov.CurrentBalance.Value;
            if (fields.Contains(nameof(CreditCardAccount.StatementBalance)) && ov.StatementBalance.HasValue) cc.StatementBalance = ov.StatementBalance.Value;
            if (fields.Contains(nameof(CreditCardAccount.LastStatementDate))) cc.LastStatementDate = ov.LastStatementDate;
            if (fields.Contains(nameof(CreditCardAccount.FixedRemaining)) && ov.FixedRemaining.HasValue) cc.FixedRemaining = ov.FixedRemaining.Value;
            if (fields.Contains(nameof(CreditCardAccount.FlexibleRemaining)) && ov.FlexibleRemaining.HasValue) cc.FlexibleRemaining = ov.FlexibleRemaining.Value;
            if (fields.Contains(nameof(CreditCardAccount.PaymentsPending)) && ov.PaymentsPending.HasValue) cc.PaymentsPending = ov.PaymentsPending.Value;
            if (fields.Contains(nameof(CreditCardAccount.PaymentDate)) && ov.PaymentDate.HasValue) cc.PaymentDate = ov.PaymentDate.Value;
            if (fields.Contains(nameof(CreditCardAccount.StatementDay)) && ov.StatementDay.HasValue) cc.StatementDay = ov.StatementDay.Value;
            if (fields.Contains(nameof(CreditCardAccount.AutoPay)) && ov.AutoPay.HasValue) cc.AutoPay = ov.AutoPay.Value;
            if (fields.Contains(nameof(CreditCardAccount.ProjectedBalance)) && ov.ProjectedBalance.HasValue) cc.ProjectedBalance = ov.ProjectedBalance.Value;
            if (fields.Contains(nameof(CreditCardAccount.AccruesInterest)) && ov.AccruesInterest.HasValue) cc.AccruesInterest = ov.AccruesInterest.Value;
            if (fields.Contains(nameof(CreditCardAccount.Apr))) cc.Apr = ov.Apr;
            if (fields.Contains(nameof(CreditCardAccount.InterestPostingDay))) cc.InterestPostingDay = ov.InterestPostingDay;
            if (fields.Contains(nameof(CreditCardAccount.PromoAprEndDate))) cc.PromoAprEndDate = ov.PromoAprEndDate;
        }
        else if (real is IInterestBearingDeposit deposit)
        {
            if (fields.Contains(nameof(IInterestBearingDeposit.Apy))) deposit.Apy = ov.Apy;
            if (fields.Contains(nameof(IInterestBearingDeposit.InterestPostingDay))) deposit.InterestPostingDay = ov.InterestPostingDay;
        }
        else if (real is LoanAccount loan)
        {
            if (fields.Contains(nameof(LoanAccount.LoanBalance)) && ov.LoanBalance.HasValue) loan.LoanBalance = ov.LoanBalance.Value;
            if (fields.Contains(nameof(LoanAccount.MonthlyPayment)) && ov.MonthlyPayment.HasValue) loan.MonthlyPayment = ov.MonthlyPayment.Value;
            if (fields.Contains(nameof(LoanAccount.InterestRate)) && ov.InterestRate.HasValue) loan.InterestRate = ov.InterestRate.Value;
            if (fields.Contains(nameof(LoanAccount.PaymentDay)) && ov.PaymentDay.HasValue) loan.PaymentDay = ov.PaymentDay.Value;
            if (fields.Contains(nameof(LoanAccount.PaymentAccountId))) loan.PaymentAccountId = ov.LoanPaymentAccountId;
        }
    }
}
