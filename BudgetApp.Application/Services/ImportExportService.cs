using System.Text.Json;
using System.Text.Json.Serialization;
using BudgetApp.Application.DTOs;
using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

public class ImportExportService : IImportExportService
{
    private readonly IUnitOfWork _unitOfWork;

    public ImportExportService(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public async Task<string> ExportAllDataAsync()
    {
        var categories = (await _unitOfWork.Categories.GetAllAsync()).ToList();
        var accounts = (await _unitOfWork.Accounts.GetAllAsync()).ToList();
        var expenses = (await _unitOfWork.Expenses.GetAllAsync()).ToList();
        var incomes = (await _unitOfWork.Incomes.GetAllAsync()).ToList();
        var transfers = (await _unitOfWork.Transfers.GetAllAsync()).ToList();

        var exportData = new BudgetDataExport
        {
            ExportDate = DateTime.UtcNow,
            Version = "1.0",
            Categories = categories,
            Accounts = accounts,
            Expenses = expenses,
            Incomes = incomes,
            Transfers = transfers,
            Summary = new ExportSummary
            {
                CategoryCount = categories.Count,
                AccountCount = accounts.Count,
                ExpenseCount = expenses.Count,
                IncomeCount = incomes.Count,
                TransferCount = transfers.Count,
                TotalRecords = categories.Count + accounts.Count + expenses.Count + incomes.Count + transfers.Count
            }
        };

        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            ReferenceHandler = ReferenceHandler.IgnoreCycles,
            Converters =
            {
                new JsonStringEnumConverter(),
                new AccountPolymorphicConverter()
            }
        };

        return JsonSerializer.Serialize(exportData, options);
    }

    public async Task<int> ImportAllDataAsync(string jsonData)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            ReferenceHandler = ReferenceHandler.IgnoreCycles,
            Converters =
            {
                new JsonStringEnumConverter(),
                new AccountPolymorphicConverter()
            }
        };

        var importData = JsonSerializer.Deserialize<BudgetDataExport>(jsonData, options);
        if (importData == null)
            throw new InvalidOperationException("Failed to deserialize import data");

        try
        {
            await _unitOfWork.BeginTransactionAsync();

            // Clear all existing data
            await ClearAllDataAsync();

            // Import categories first (required for expense foreign keys)
            var categoryIdMap = new Dictionary<int, int>();

            foreach (var category in importData.Categories)
            {
                var oldId = category.Id;

                // Reset ID and audit dates (ensure UTC for PostgreSQL)
                category.Id = 0; // EF will assign new ID
                category.WorkspaceId = 0;
                category.CreatedDate = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Utc);
                category.UpdatedDate = null;

                await _unitOfWork.Categories.AddAsync(category);
                await _unitOfWork.SaveChangesAsync(); // Save to get new ID

                categoryIdMap[oldId] = category.Id;
            }

            // Import accounts (required for foreign keys)
            var accountIdMap = new Dictionary<int, int>();
            var loanPaymentAccounts = new List<(int LoanId, int OldPaymentAccountId)>();

            foreach (var account in importData.Accounts)
            {
                var oldId = account.Id;

                // Reset ID and audit dates (ensure UTC for PostgreSQL)
                account.Id = 0; // EF will assign new ID
                account.WorkspaceId = 0;
                account.CreatedDate = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Utc);
                account.UpdatedDate = null;

                // Handle CreditCardAccount specific DateTime fields
                if (account is CreditCardAccount creditCard && creditCard.LastStatementDate.HasValue)
                {
                    creditCard.LastStatementDate = DateTime.SpecifyKind(creditCard.LastStatementDate.Value, DateTimeKind.Utc);
                }
                if (account is CreditCardAccount importedCard)
                {
                    importedCard.PromoAprEndDate = ToUtc(importedCard.PromoAprEndDate);
                }
                if (account is LoanAccount importedLoan)
                {
                    importedLoan.StartDate = ToUtc(importedLoan.StartDate);
                    importedLoan.FirstPaymentDate = ToUtc(importedLoan.FirstPaymentDate);
                    importedLoan.MaturityDate = ToUtc(importedLoan.MaturityDate);
                    importedLoan.BalanceAsOfDate = ToUtc(importedLoan.BalanceAsOfDate);
                }

                // PaymentAccountId points at an account that may not be imported yet and at an
                // old ID that means nothing in this database. Hold it back and remap it below.
                int? oldPaymentAccountId = null;
                if (account is LoanAccount paidLoan)
                {
                    oldPaymentAccountId = paidLoan.PaymentAccountId;
                    paidLoan.PaymentAccountId = null;
                }

                await _unitOfWork.Accounts.AddAsync(account);
                await _unitOfWork.SaveChangesAsync(); // Save to get new ID

                accountIdMap[oldId] = account.Id;
                if (account is LoanAccount && oldPaymentAccountId.HasValue)
                    loanPaymentAccounts.Add((account.Id, oldPaymentAccountId.Value));
            }

            foreach (var (loanId, oldPaymentAccountId) in loanPaymentAccounts)
            {
                if (!accountIdMap.TryGetValue(oldPaymentAccountId, out var newPaymentAccountId))
                    continue;

                var loan = (LoanAccount)(await _unitOfWork.Accounts.GetByIdAsync(loanId))!;
                loan.PaymentAccountId = newPaymentAccountId;
                await _unitOfWork.Accounts.UpdateAsync(loan);
            }

            // Import expenses with remapped category and account IDs
            foreach (var expense in importData.Expenses)
            {
                expense.Id = 0; // Reset ID
                expense.WorkspaceId = 0;
                expense.CreatedDate = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Utc);
                expense.UpdatedDate = null;

                // Ensure date fields are UTC for PostgreSQL
                expense.StartDate = DateTime.SpecifyKind(expense.StartDate, DateTimeKind.Utc);
                if (expense.EndDate.HasValue)
                    expense.EndDate = DateTime.SpecifyKind(expense.EndDate.Value, DateTimeKind.Utc);

                // Remap category ID (required)
                if (categoryIdMap.ContainsKey(expense.CategoryId))
                {
                    expense.CategoryId = categoryIdMap[expense.CategoryId];
                }

                // Remap account ID if it exists
                if (expense.PaymentAccountId.HasValue && accountIdMap.ContainsKey(expense.PaymentAccountId.Value))
                {
                    expense.PaymentAccountId = accountIdMap[expense.PaymentAccountId.Value];
                }

                await _unitOfWork.Expenses.AddAsync(expense);
            }

            // Import incomes with remapped category and account IDs
            foreach (var income in importData.Incomes)
            {
                income.Id = 0; // Reset ID
                income.WorkspaceId = 0;
                income.CreatedDate = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Utc);
                income.UpdatedDate = null;

                // Ensure date fields are UTC for PostgreSQL
                income.StartDate = DateTime.SpecifyKind(income.StartDate, DateTimeKind.Utc);
                if (income.EndDate.HasValue)
                    income.EndDate = DateTime.SpecifyKind(income.EndDate.Value, DateTimeKind.Utc);

                // Remap category ID (required)
                if (categoryIdMap.ContainsKey(income.CategoryId))
                {
                    income.CategoryId = categoryIdMap[income.CategoryId];
                }

                // Remap account ID if it exists
                if (income.DepositAccountId.HasValue && accountIdMap.ContainsKey(income.DepositAccountId.Value))
                {
                    income.DepositAccountId = accountIdMap[income.DepositAccountId.Value];
                }

                await _unitOfWork.Incomes.AddAsync(income);
            }

            // Import transfers with remapped category and account IDs
            foreach (var transfer in importData.Transfers)
            {
                transfer.Id = 0; // Reset ID
                transfer.WorkspaceId = 0;
                transfer.CreatedDate = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Utc);
                transfer.UpdatedDate = null;

                // Ensure date fields are UTC for PostgreSQL
                transfer.StartDate = DateTime.SpecifyKind(transfer.StartDate, DateTimeKind.Utc);
                if (transfer.EndDate.HasValue)
                    transfer.EndDate = DateTime.SpecifyKind(transfer.EndDate.Value, DateTimeKind.Utc);

                // Remap category ID (required)
                if (categoryIdMap.ContainsKey(transfer.CategoryId))
                {
                    transfer.CategoryId = categoryIdMap[transfer.CategoryId];
                }

                // Remap account IDs if they exist
                if (transfer.FromAccountId.HasValue && accountIdMap.ContainsKey(transfer.FromAccountId.Value))
                {
                    transfer.FromAccountId = accountIdMap[transfer.FromAccountId.Value];
                }
                if (transfer.ToAccountId.HasValue && accountIdMap.ContainsKey(transfer.ToAccountId.Value))
                {
                    transfer.ToAccountId = accountIdMap[transfer.ToAccountId.Value];
                }

                await _unitOfWork.Transfers.AddAsync(transfer);
            }

            await _unitOfWork.SaveChangesAsync();
            await _unitOfWork.CommitTransactionAsync();

            return 0; // Projections are now calculated on-demand, no transactions created
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync();
            throw;
        }
    }

    private static DateTime? ToUtc(DateTime? value) =>
        value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : null;

    private async Task ClearAllDataAsync()
    {
        // Delete in reverse order of dependencies
        var allTransactions = await _unitOfWork.Transactions.GetAllAsync();
        foreach (var transaction in allTransactions)
        {
            await _unitOfWork.Transactions.DeleteAsync(transaction.Id);
        }

        var allTransfers = await _unitOfWork.Transfers.GetAllAsync();
        foreach (var transfer in allTransfers)
        {
            await _unitOfWork.Transfers.DeleteAsync(transfer);
        }

        var allIncomes = await _unitOfWork.Incomes.GetAllAsync();
        foreach (var income in allIncomes)
        {
            await _unitOfWork.Incomes.DeleteAsync(income);
        }

        var allExpenses = await _unitOfWork.Expenses.GetAllAsync();
        foreach (var expense in allExpenses)
        {
            await _unitOfWork.Expenses.DeleteAsync(expense);
        }

        var allAccounts = await _unitOfWork.Accounts.GetAllAsync();
        foreach (var account in allAccounts)
        {
            await _unitOfWork.Accounts.DeleteAsync(account.Id);
        }

        var allCategories = await _unitOfWork.Categories.GetAllAsync();
        foreach (var category in allCategories)
        {
            await _unitOfWork.Categories.DeleteAsync(category);
        }

        await _unitOfWork.SaveChangesAsync();
    }
}

/// <summary>
/// Custom JSON converter to handle polymorphic Account serialization (TPT inheritance)
/// </summary>
public class AccountPolymorphicConverter : JsonConverter<Account>
{
    public override Account? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;

        // Create new options without this converter to avoid infinite recursion
        var newOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = options.PropertyNamingPolicy,
            DefaultIgnoreCondition = options.DefaultIgnoreCondition,
            ReferenceHandler = options.ReferenceHandler
        };

        // Copy other converters except this one
        foreach (var converter in options.Converters)
        {
            if (converter is not AccountPolymorphicConverter)
            {
                newOptions.Converters.Add(converter);
            }
        }

        // Determine account type by checking for type-specific properties
        if (root.TryGetProperty("creditLimit", out _) ||
            root.TryGetProperty("currentBalance", out _) ||
            root.TryGetProperty("paymentDate", out _))
        {
            return JsonSerializer.Deserialize<CreditCardAccount>(root.GetRawText(), newOptions);
        }
        else if (root.TryGetProperty("loanBalance", out _) ||
                 root.TryGetProperty("monthlyPayment", out _))
        {
            return JsonSerializer.Deserialize<LoanAccount>(root.GetRawText(), newOptions);
        }
        else
        {
            // Try to determine by name or default to checking account
            if (root.TryGetProperty("name", out var nameElement))
            {
                var name = nameElement.GetString()?.ToLower() ?? "";
                if (name.Contains("saving"))
                    return JsonSerializer.Deserialize<SavingsAccount>(root.GetRawText(), newOptions);
            }

            // Default to CheckingAccount
            return JsonSerializer.Deserialize<CheckingAccount>(root.GetRawText(), newOptions);
        }
    }

    public override void Write(Utf8JsonWriter writer, Account value, JsonSerializerOptions options)
    {
        // Serialize based on actual runtime type
        JsonSerializer.Serialize(writer, value, value.GetType(), options);
    }
}
