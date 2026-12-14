using BudgetApp.Application.Interfaces;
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
        }
        else if (account is LoanAccount loan)
        {
            response.LoanBalance = loan.LoanBalance;
            response.MonthlyPayment = loan.MonthlyPayment;
            response.InterestRate = loan.InterestRate;
            response.LoanPaymentDay = loan.PaymentDay;
            response.PaymentAccountId = loan.PaymentAccountId;
        }

        return response;
    }

    public static Account BuildAccount(AccountWriteRequest request, int id = 0)
    {
        var type = CanonicalAccountType(request.Type)
            ?? throw new InvalidOperationException("Type must be Checking, Savings, CreditCard, or Loan.");

        Account account = type switch
        {
            "Savings" => new SavingsAccount(),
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
                PaymentsPending = request.PaymentsPending
            },
            "Loan" => new LoanAccount
            {
                LoanBalance = request.LoanBalance,
                MonthlyPayment = request.MonthlyPayment,
                InterestRate = request.InterestRate,
                PaymentDay = request.LoanPaymentDay,
                PaymentAccountId = request.PaymentAccountId
            },
            _ => new CheckingAccount()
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

    public static Expense BuildExpense(ExpenseWriteRequest request, int id = 0) => new()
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
        IsActive = request.IsActive
    };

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

    public static RecurringItemResponse Transfer(Transfer transfer) => new()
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
        DynamicAmountType = transfer.DynamicAmountType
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
            Tracked = card is null || card.CreditLimit.HasValue,
            RiskKind = RiskKindFor(account, summary.WillOverdraft)
        };
    }

    private static ForecastRiskKind? RiskKindFor(Account account, bool willOverdraft)
    {
        if (!willOverdraft)
            return null;
        return account is CreditCardAccount ? ForecastRiskKind.OverLimit : ForecastRiskKind.Overdraft;
    }

    private static DateTime? NextDue(DateTime value) =>
        value == DateTime.MaxValue ? null : value;

    private static DateTime? ToUtc(DateTime? value) =>
        value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : null;
}
