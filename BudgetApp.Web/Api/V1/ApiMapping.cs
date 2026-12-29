using BudgetApp.Application.DTOs;
using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Enums;

namespace BudgetApp.Web.Api.V1;

internal static class ApiMapping
{
    public static string? CanonicalAccountType(string? type)
    {
        return type?.Trim().ToLowerInvariant() switch
        {
            "checking" => "Checking",
            "savings" => "Savings",
            "creditcard" or "credit-card" or "credit_card" => "CreditCard",
            "loan" => "Loan",
            _ => null
        };
    }

    public static string? CanonicalItemType(string? type)
    {
        return type?.Trim().ToLowerInvariant() switch
        {
            "expense" => "Expense",
            "income" => "Income",
            "transfer" => "Transfer",
            "loan" => "Loan",
            _ => null
        };
    }

    public static string AccountTypeName(Account account) => account switch
    {
        CreditCardAccount => "CreditCard",
        SavingsAccount => "Savings",
        LoanAccount => "Loan",
        _ => "Checking"
    };

    public static AccountResponse Account(Account account)
    {
        var response = new AccountResponse
        {
            Id = account.Id,
            Type = AccountTypeName(account),
            Name = account.Name,
            Balance = account.Balance,
            Description = account.Description,
            IsActive = account.IsActive,
            CreatedDate = account.CreatedDate,
            UpdatedDate = account.UpdatedDate,
            BudgetPlanId = account.BudgetPlanId
        };

        if (account is CreditCardAccount card)
        {
            response.CreditLimit = card.CreditLimit;
            response.CurrentBalance = card.CurrentBalance;
            response.StatementBalance = card.StatementBalance;
            response.LastStatementDate = card.LastStatementDate;
            response.PaymentDate = card.PaymentDate;
            response.StatementDay = card.StatementDay;
            response.AutoPay = card.AutoPay;
            response.FixedRemaining = card.FixedRemaining;
            response.FlexibleRemaining = card.FlexibleRemaining;
            response.PaymentsPending = card.PaymentsPending;
            response.AvailableCredit = card.AvailableCredit;
            response.AccruesInterest = card.AccruesInterest;
            response.Apr = card.Apr;
            response.InterestPostingDay = card.InterestPostingDay;
            response.PromoAprEndDate = card.PromoAprEndDate;
            response.EffectiveInterestPostingDay = InterestAccrualCalculator.EffectiveCardPostingDay(
                card.AccruesInterest, card.Apr, card.InterestPostingDay, card.StatementDay);
        }
        else if (account is IInterestBearingDeposit deposit)
        {
            response.Apy = deposit.Apy;
            response.InterestPostingDay = deposit.InterestPostingDay;
            response.EffectiveInterestPostingDay = InterestAccrualCalculator.EffectiveDepositPostingDay(
                deposit.Apy, deposit.InterestPostingDay);
        }
        else if (account is LoanAccount loan)
        {
            response.LoanBalance = loan.LoanBalance;
            response.MonthlyPayment = loan.MonthlyPayment;
            response.InterestRate = loan.InterestRate;
            response.LoanPaymentDay = loan.PaymentDay;
            response.PaymentAccountId = loan.PaymentAccountId;
            response.OriginalAmount = loan.OriginalAmount;
            response.StartDate = loan.StartDate;
            response.FirstPaymentDate = loan.FirstPaymentDate;
            response.MaturityDate = loan.MaturityDate;
            response.AccruedInterest = loan.AccruedInterest;
            response.BalanceAsOfDate = loan.BalanceAsOfDate;
            response.InterestMethod = loan.InterestMethod;
        }

        return response;
    }

    public static LoanSummaryResponse LoanSummary(LoanSummary summary) => new()
    {
        LoanId = summary.LoanId,
        Name = summary.Name,
        IsActive = summary.IsActive,
        LoanBalance = summary.LoanBalance,
        Principal = summary.Principal,
        AccruedInterest = summary.AccruedInterest,
        AccruedInterestEstimated = summary.AccruedInterestEstimated,
        BalanceAsOfDate = summary.BalanceAsOfDate,
        PayoffBalance = summary.PayoffBalance,
        InterestMethod = summary.InterestMethod,
        NextPayment = summary.NextPayment == null ? null : new LoanNextPaymentResponse
        {
            Date = summary.NextPayment.Date,
            Amount = summary.NextPayment.Amount,
            Interest = summary.NextPayment.Interest,
            Principal = summary.NextPayment.Principal
        },
        FinalPayment = summary.FinalPayment == null ? null : new LoanFinalPaymentResponse
        {
            Date = summary.FinalPayment.Date,
            Amount = summary.FinalPayment.Amount
        },
        FirstPaymentDate = summary.FirstPaymentDate,
        FirstPaymentDateStored = summary.FirstPaymentDateStored,
        MaturityDate = summary.MaturityDate,
        InterestRate = summary.InterestRate,
        MonthlyPayment = summary.MonthlyPayment,
        PaymentDay = summary.PaymentDay,
        PaymentAccountId = summary.PaymentAccountId,
        PaymentAccountName = summary.PaymentAccountName,
        NextPaymentDate = summary.NextPaymentDate,
        PayoffDate = summary.PayoffDate,
        PaymentsLeft = summary.PaymentsLeft,
        TotalInterestLeft = summary.TotalInterestLeft,
        TotalLifetimeInterest = summary.TotalLifetimeInterest,
        TotalLifetimeInterestNote = summary.TotalLifetimeInterestNote,
        TotalLeftToPay = summary.TotalLeftToPay,
        OriginalAmount = summary.OriginalAmount,
        StartDate = summary.StartDate,
        PrincipalPaid = summary.PrincipalPaid,
        PercentPaidOff = summary.PercentPaidOff,
        InterestPaidThisYearEstimate = summary.InterestPaidThisYearEstimate,
        InterestPaidThisYearNote = summary.InterestPaidThisYearNote,
        NeverPaysOff = summary.NeverPaysOff,
        HitSafetyCap = summary.HitSafetyCap,
        Warnings = summary.Warnings.Select(w => new LoanWarningResponse { Code = w.Code, Message = w.Message }).ToList(),
        AsOf = summary.AsOf
    };

    public static LoanScheduleResponse LoanSchedule(int loanId, DateTime asOf, LoanHistorySchedule history) => new()
    {
        LoanId = loanId,
        AsOf = asOf,
        NeverPaysOff = history.Remaining.NeverPaysOff,
        HitSafetyCap = history.Remaining.HitSafetyCap,
        PayoffDate = history.Remaining.PayoffDate,
        PaymentCount = history.Remaining.PaymentCount,
        TotalInterest = history.Remaining.TotalInterest,
        Payments = history.Remaining.Payments.Select(MapPayment).ToList(),
        PastPayments = history.PastPayments.Select(MapPayment).ToList(),
        History = new LoanScheduleHistoryResponse
        {
            OriginalScheduleExpectedPrincipal = history.OriginalScheduleExpectedPrincipal,
            ActualPrincipal = history.ActualPrincipal,
            Difference = history.Difference,
            AdjustmentApplied = history.AdjustmentApplied,
            Note = history.Note
        },
        LifetimeInterestPaidEstimate = history.LifetimeInterestPaidEstimate,
        LifetimeInterestPaidNote = history.LifetimeInterestPaidNote,
        TotalLifetimeInterest = history.TotalLifetimeInterest,
        TotalLifetimeInterestNote = history.TotalLifetimeInterestNote
    };

    private static LoanSchedulePaymentResponse MapPayment(LoanPayment payment) => new()
    {
        PaymentNumber = payment.PaymentNumber,
        PaymentDate = payment.PaymentDate,
        PaymentAmount = payment.PaymentAmount,
        InterestPortion = payment.InterestPortion,
        PrincipalPortion = payment.PrincipalPortion,
        RemainingBalance = payment.RemainingBalance,
        BalanceAdjustment = payment.BalanceAdjustment,
        IsPast = payment.IsPast,
        IsNext = payment.IsNext
    };

    public static LoanWhatIfResponse LoanWhatIf(DateTime asOf, decimal extraMonthly, decimal lumpSum, LoanWhatIfResult result) => new()
    {
        AsOf = asOf,
        ExtraMonthly = extraMonthly,
        LumpSum = lumpSum,
        LumpSumConvention = BudgetApp.Application.Services.LoanAmortizationCalculator.LumpSumConvention,
        Baseline = ToScenario(result.Baseline),
        Scenario = ToScenario(result.Scenario),
        InterestSaved = result.InterestSaved,
        PaymentsSaved = result.PaymentsSaved,
        MonthsSaved = result.PaymentsSaved
    };

    private static LoanScenarioResponse ToScenario(LoanScenarioTotals totals) => new()
    {
        PayoffDate = totals.PayoffDate,
        Payments = totals.Payments,
        TotalInterest = totals.TotalInterest,
        PaysOff = totals.PaysOff
    };

    /// <param name="existing">The stored account, for PUT. Interest fields the body omits keep their stored value.</param>
    /// <param name="keepInterestFieldsWhenNull">
    /// PUT passes true. PATCH passes false so an explicit null clears a nullable interest field.
    /// </param>
    public static Account BuildAccount(
        AccountWriteRequest request,
        int id = 0,
        Account? existing = null,
        bool keepInterestFieldsWhenNull = true)
    {
        var type = CanonicalAccountType(request.Type)
            ?? throw new InvalidOperationException("Type must be Checking, Savings, CreditCard, or Loan.");

        var storedCard = keepInterestFieldsWhenNull ? existing as CreditCardAccount : null;
        var storedDeposit = keepInterestFieldsWhenNull ? existing as IInterestBearingDeposit : null;

        Account account = type switch
        {
            "Savings" => new SavingsAccount
            {
                Apy = request.Apy ?? storedDeposit?.Apy,
                InterestPostingDay = request.InterestPostingDay ?? storedDeposit?.InterestPostingDay
            },
            "CreditCard" => new CreditCardAccount
            {
                CreditLimit = request.CreditLimit,
                CurrentBalance = request.CurrentBalance,
                StatementBalance = request.StatementBalance,
                LastStatementDate = ToUtc(request.LastStatementDate),
                PaymentDate = request.PaymentDate,
                StatementDay = request.StatementDay,
                AutoPay = request.AutoPay,
                FixedRemaining = request.FixedRemaining,
                FlexibleRemaining = request.FlexibleRemaining,
                PaymentsPending = request.PaymentsPending,
                AccruesInterest = request.AccruesInterest ?? storedCard?.AccruesInterest ?? false,
                Apr = request.Apr ?? storedCard?.Apr,
                InterestPostingDay = request.InterestPostingDay ?? storedCard?.InterestPostingDay,
                PromoAprEndDate = ToUtc(request.PromoAprEndDate?.Date) ?? storedCard?.PromoAprEndDate
            },
            "Loan" => new LoanAccount
            {
                LoanBalance = request.LoanBalance,
                MonthlyPayment = request.MonthlyPayment,
                InterestRate = request.InterestRate,
                PaymentDay = request.LoanPaymentDay,
                PaymentAccountId = request.PaymentAccountId,
                OriginalAmount = request.OriginalAmount,
                StartDate = ToUtc(request.StartDate),
                FirstPaymentDate = ToUtc(request.FirstPaymentDate),
                MaturityDate = ToUtc(request.MaturityDate),
                AccruedInterest = request.AccruedInterest,
                BalanceAsOfDate = ToUtc(request.BalanceAsOfDate),
                InterestMethod = BudgetApp.Application.Interfaces.LoanInterestMethods.Canonical(request.InterestMethod)
            },
            _ => new CheckingAccount
            {
                Apy = request.Apy ?? storedDeposit?.Apy,
                InterestPostingDay = request.InterestPostingDay ?? storedDeposit?.InterestPostingDay
            }
        };

        account.Id = id;
        account.Name = request.Name.Trim();
        account.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        account.Balance = request.Balance;
        account.IsActive = request.IsActive;

        if (account is CreditCardAccount card)
            BudgetApp.Application.Services.AccountBalanceRules.ApplyCreditCardBalanceSemantics(card);
        if (account is LoanAccount loan)
            BudgetApp.Application.Services.AccountBalanceRules.ApplyLoanBalanceSemantics(loan);

        return account;
    }

    public static CategoryResponse Category(Category category) => new()
    {
        Id = category.Id,
        Name = category.Name,
        Type = category.Type.ToString(),
        Description = category.Description,
        Color = category.Color,
        IsActive = category.IsActive,
        CreatedDate = category.CreatedDate,
        UpdatedDate = category.UpdatedDate
    };

    public static Category BuildCategory(CategoryWriteRequest request, int id = 0)
    {
        if (!Enum.TryParse<CategoryType>(request.Type, ignoreCase: true, out var type))
            throw new InvalidOperationException("Type must be Fixed, Flexible, Savings, Investing, Exempt, or Income.");

        return new Category
        {
            Id = id,
            Name = request.Name.Trim(),
            Type = type,
            Description = request.Description?.Trim() ?? string.Empty,
            Color = request.Color?.Trim() ?? string.Empty,
            IsActive = request.IsActive
        };
    }

    /// <param name="keepMatchFieldsWhenNull">
    /// PUT and POST: a null amount policy or match alias keeps the stored value
    /// (POST with neither defaults policy to Unset). PATCH passes false so an
    /// explicit null match alias clears it.
    /// </param>
    public static Expense BuildExpense(
        ExpenseWriteRequest request,
        int id = 0,
        Expense? existing = null,
        bool keepMatchFieldsWhenNull = true) => new()
    {
        Id = id,
        Name = request.Name.Trim(),
        Description = request.Description?.Trim() ?? string.Empty,
        Amount = request.Amount,
        StartDate = request.StartDate,
        EndDate = request.EndDate,
        Frequency = request.Frequency?.Trim() ?? string.Empty,
        FrequencyInterval = request.FrequencyInterval,
        ExpenseType = request.ExpenseType?.Trim() ?? string.Empty,
        AutoPay = request.AutoPay,
        CategoryId = request.CategoryId,
        PaymentAccountId = request.PaymentAccountId,
        IsActive = request.IsActive,
        AmountPolicy = ResolvePolicy(request.AmountPolicy, existing, keepMatchFieldsWhenNull),
        MatchAlias = ResolveAlias(request.MatchAlias, existing, keepMatchFieldsWhenNull)
    };

    public static ExpenseWriteRequest ToExpenseWrite(Expense expense) => new()
    {
        Name = expense.Name,
        Description = expense.Description,
        Amount = expense.Amount,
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
    };

    public static AccountWriteRequest ToAccountWrite(Account account)
    {
        var request = new AccountWriteRequest
        {
            Type = AccountTypeName(account),
            Name = account.Name,
            Description = account.Description,
            Balance = account.Balance,
            IsActive = account.IsActive
        };

        if (account is CreditCardAccount card)
        {
            request.CreditLimit = card.CreditLimit;
            request.CurrentBalance = card.CurrentBalance;
            request.StatementBalance = card.StatementBalance;
            request.LastStatementDate = card.LastStatementDate;
            request.PaymentDate = card.PaymentDate;
            request.StatementDay = card.StatementDay;
            request.AutoPay = card.AutoPay;
            request.FixedRemaining = card.FixedRemaining;
            request.FlexibleRemaining = card.FlexibleRemaining;
            request.PaymentsPending = card.PaymentsPending;
            request.AccruesInterest = card.AccruesInterest;
            request.Apr = card.Apr;
            request.InterestPostingDay = card.InterestPostingDay;
            request.PromoAprEndDate = card.PromoAprEndDate;
        }
        else if (account is IInterestBearingDeposit deposit)
        {
            request.Apy = deposit.Apy;
            request.InterestPostingDay = deposit.InterestPostingDay;
        }
        else if (account is LoanAccount loan)
        {
            request.LoanBalance = loan.LoanBalance;
            request.MonthlyPayment = loan.MonthlyPayment;
            request.InterestRate = loan.InterestRate;
            request.LoanPaymentDay = loan.PaymentDay;
            request.PaymentAccountId = loan.PaymentAccountId;
            request.OriginalAmount = loan.OriginalAmount;
            request.StartDate = loan.StartDate;
            request.FirstPaymentDate = loan.FirstPaymentDate;
            request.MaturityDate = loan.MaturityDate;
            request.AccruedInterest = loan.AccruedInterest;
            request.BalanceAsOfDate = loan.BalanceAsOfDate;
            request.InterestMethod = loan.InterestMethod;
        }

        return request;
    }

    private static string ResolvePolicy(string? requested, Expense? existing, bool keepWhenNull)
    {
        var canonical = AmountPolicies.Canonical(requested);
        if (canonical != null)
            return canonical;
        if (keepWhenNull)
            return string.IsNullOrWhiteSpace(existing?.AmountPolicy) ? AmountPolicies.Unset : existing!.AmountPolicy;
        return AmountPolicies.Unset;
    }

    private static string? ResolveAlias(string? requested, Expense? existing, bool keepWhenNull)
    {
        if (requested == null)
            return keepWhenNull ? existing?.MatchAlias : null;
        var trimmed = requested.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    public static Income BuildIncome(IncomeWriteRequest request, int id = 0) => new()
    {
        Id = id,
        Name = request.Name.Trim(),
        Description = request.Description?.Trim() ?? string.Empty,
        Amount = request.Amount,
        StartDate = request.StartDate,
        EndDate = request.EndDate,
        Frequency = request.Frequency?.Trim() ?? string.Empty,
        FrequencyInterval = request.FrequencyInterval,
        IsAutoPay = request.AutoPay,
        CategoryId = request.CategoryId,
        DepositAccountId = request.DepositAccountId,
        IsActive = request.IsActive
    };

    public static Transfer BuildTransfer(TransferWriteRequest request, int id = 0) => new()
    {
        Id = id,
        Name = request.Name.Trim(),
        Description = request.Description?.Trim() ?? string.Empty,
        Amount = request.Amount,
        StartDate = request.StartDate,
        EndDate = request.EndDate,
        Frequency = request.Frequency?.Trim() ?? string.Empty,
        FrequencyInterval = request.FrequencyInterval,
        Notes = request.Notes?.Trim() ?? string.Empty,
        IsAutoPay = request.AutoPay,
        UseDynamicAmount = request.UseDynamicAmount,
        DynamicAmountType = request.UseDynamicAmount ? request.DynamicAmountType : null,
        CategoryId = request.CategoryId,
        FromAccountId = request.FromAccountId,
        ToAccountId = request.ToAccountId,
        IsActive = request.IsActive
    };

    public static RecurringItemResponse Expense(Expense expense) => new()
    {
        Id = expense.Id,
        Name = expense.Name,
        Description = expense.Description,
        Amount = expense.Amount,
        StartDate = expense.StartDate,
        EndDate = expense.EndDate,
        Frequency = expense.Frequency,
        FrequencyInterval = expense.FrequencyInterval,
        NextDueDate = NextDue(expense.NextDueDate),
        AutoPay = expense.AutoPay,
        IsActive = expense.IsActive,
        CreatedDate = expense.CreatedDate,
        UpdatedDate = expense.UpdatedDate,
        CategoryId = expense.CategoryId,
        BudgetPlanId = expense.BudgetPlanId,
        ExpenseType = expense.ExpenseType,
        AmountPolicy = string.IsNullOrWhiteSpace(expense.AmountPolicy) ? AmountPolicies.Unset : expense.AmountPolicy,
        MatchAlias = expense.MatchAlias,
        PaymentAccountId = expense.PaymentAccountId
    };

    public static RecurringItemResponse Income(Income income) => new()
    {
        Id = income.Id,
        Name = income.Name,
        Description = income.Description,
        Amount = income.Amount,
        StartDate = income.StartDate,
        EndDate = income.EndDate,
        Frequency = income.Frequency,
        FrequencyInterval = income.FrequencyInterval,
        NextDueDate = NextDue(income.NextDueDate),
        AutoPay = income.IsAutoPay,
        IsActive = income.IsActive,
        CreatedDate = income.CreatedDate,
        UpdatedDate = income.UpdatedDate,
        CategoryId = income.CategoryId,
        BudgetPlanId = income.BudgetPlanId,
        DepositAccountId = income.DepositAccountId
    };

    public static RecurringItemResponse Transfer(Transfer transfer, DynamicTransferResolution? resolution = null) => new()
    {
        Id = transfer.Id,
        Name = transfer.Name,
        Description = transfer.Description,
        Amount = transfer.Amount,
        StartDate = transfer.StartDate,
        EndDate = transfer.EndDate,
        Frequency = transfer.Frequency,
        FrequencyInterval = transfer.FrequencyInterval,
        NextDueDate = NextDue(transfer.NextDueDate),
        AutoPay = transfer.IsAutoPay,
        IsActive = transfer.IsActive,
        CreatedDate = transfer.CreatedDate,
        UpdatedDate = transfer.UpdatedDate,
        CategoryId = transfer.CategoryId,
        BudgetPlanId = transfer.BudgetPlanId,
        FromAccountId = transfer.FromAccountId,
        ToAccountId = transfer.ToAccountId,
        Notes = transfer.Notes,
        UseDynamicAmount = transfer.UseDynamicAmount,
        DynamicAmountType = transfer.DynamicAmountType,
        ResolvedNextAmount = transfer.UseDynamicAmount ? resolution?.ResolvedNextAmount : null,
        ResolvedNextDate = transfer.UseDynamicAmount ? resolution?.ResolvedNextDate : null
    };

    public static PlanResponse Plan(BudgetPlan plan) => new()
    {
        Id = plan.Id,
        Name = plan.Name,
        Description = plan.Description,
        IsActive = plan.IsActive,
        CreatedDate = plan.CreatedDate,
        UpdatedDate = plan.UpdatedDate
    };

    public static OverdraftForecastResponse OverdraftForecast(
        IEnumerable<Account> accounts,
        IReadOnlyDictionary<int, AccountProjectionSummary> summaries,
        int daysAhead,
        bool atRiskOnly,
        DateTime asOf)
    {
        var activeById = accounts.Where(account => account.IsActive).ToDictionary(account => account.Id);
        var rows = new List<OverdraftForecastAccountResponse>();
        foreach (var (accountId, summary) in summaries)
        {
            if (!activeById.TryGetValue(accountId, out var account))
                continue;
            rows.Add(ForecastAccount(account, summary));
        }

        var atRiskCount = rows.Count(row => row.WillOverdraft);
        var visible = atRiskOnly ? rows.Where(row => row.WillOverdraft) : rows;

        return new OverdraftForecastResponse
        {
            AsOf = asOf,
            DaysAhead = daysAhead,
            AtRiskCount = atRiskCount,
            Accounts = visible
                .OrderByDescending(row => row.WillOverdraft)
                .ThenBy(row => row.FirstOverdraftDate ?? DateTime.MaxValue)
                .ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
                .ToList()
        };
    }

    private static OverdraftForecastAccountResponse ForecastAccount(Account account, AccountProjectionSummary summary)
    {
        var card = account as CreditCardAccount;
        return new OverdraftForecastAccountResponse
        {
            AccountId = account.Id,
            Name = account.Name,
            Type = AccountTypeName(account),
            CurrentBalance = card?.CurrentBalance ?? account.Balance,
            CreditLimit = card?.CreditLimit,
            // Same figure AccountBalanceRules copies onto Balance. Null when the card has no limit (Balance stores 0).
            AvailableCredit = card?.AvailableCredit,
            WillOverdraft = summary.WillOverdraft,
            FirstOverdraftDate = summary.FirstOverdraftDate,
            FirstOverdraftAmount = summary.FirstOverdraftAmount,
            WorstOverdraftDate = summary.WorstOverdraftDate,
            WorstOverdraftAmount = summary.WorstOverdraftAmount,
            ProjectedBalance = summary.ProjectedBalance,
            // Loans stay in the list so projectedBalance (principal negated) is visible.
            // They are never an overdraft: the stored balance is remaining principal.
            Tracked = account is not LoanAccount && (card is null || card.CreditLimit.HasValue),
            RiskKind = account is LoanAccount ? null : RiskKindFor(account, summary.WillOverdraft)
        };
    }

    private static ForecastRiskKind? RiskKindFor(Account account, bool willOverdraft)
    {
        if (!willOverdraft || account is LoanAccount)
            return null;
        return account is CreditCardAccount ? ForecastRiskKind.OverLimit : ForecastRiskKind.Overdraft;
    }

    private static DateTime? NextDue(DateTime value) =>
        value == DateTime.MaxValue ? null : value;

    private static DateTime? ToUtc(DateTime? value) =>
        value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : null;
}
