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
    private readonly ITransactionService _transactionService;

    public ImportExportService(IUnitOfWork unitOfWork, ITransactionService transactionService)
    {
        _unitOfWork = unitOfWork;
        _transactionService = transactionService;
    }

    public async Task<string> ExportAllDataAsync()
    {
        var accounts = (await _unitOfWork.Accounts.GetAllAsync()).ToList();
        var expenses = (await _unitOfWork.Expenses.GetAllAsync()).ToList();
        var incomes = (await _unitOfWork.Incomes.GetAllAsync()).ToList();
        var transfers = (await _unitOfWork.Transfers.GetAllAsync()).ToList();

        var exportData = new BudgetDataExport
        {
            ExportDate = DateTime.UtcNow,
            Version = "1.0",
            Accounts = accounts,
            Expenses = expenses,
            Incomes = incomes,
            Transfers = transfers,
            Summary = new ExportSummary
            {
                AccountCount = accounts.Count,
                ExpenseCount = expenses.Count,
                IncomeCount = incomes.Count,
                TransferCount = transfers.Count,
                TotalRecords = accounts.Count + expenses.Count + incomes.Count + transfers.Count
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

            // Import accounts first (required for foreign keys)
            foreach (var account in importData.Accounts)
            {
                // Reset audit dates
                account.CreatedDate = DateTime.UtcNow;
                account.UpdatedDate = null;
                await _unitOfWork.Accounts.AddAsync(account);
            }
            await _unitOfWork.SaveChangesAsync();

            // Import expenses
            foreach (var expense in importData.Expenses)
            {
                expense.CreatedDate = DateTime.UtcNow;
                expense.UpdatedDate = null;
                await _unitOfWork.Expenses.AddAsync(expense);
            }

            // Import incomes
            foreach (var income in importData.Incomes)
            {
                income.CreatedDate = DateTime.UtcNow;
                income.UpdatedDate = null;
                await _unitOfWork.Incomes.AddAsync(income);
            }

            // Import transfers
            foreach (var transfer in importData.Transfers)
            {
                transfer.CreatedDate = DateTime.UtcNow;
                transfer.UpdatedDate = null;
                await _unitOfWork.Transfers.AddAsync(transfer);
            }

            await _unitOfWork.SaveChangesAsync();
            await _unitOfWork.CommitTransactionAsync();

            // Generate projected transactions from imported recurring items
            var transactionsCreated = await _transactionService.GenerateProjectedTransactionsAsync();

            return transactionsCreated;
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync();
            throw;
        }
    }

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

        // Determine account type by checking for type-specific properties
        if (root.TryGetProperty("creditLimit", out _) ||
            root.TryGetProperty("currentBalance", out _) ||
            root.TryGetProperty("paymentDate", out _))
        {
            return JsonSerializer.Deserialize<CreditCardAccount>(root.GetRawText(), options);
        }
        else if (root.TryGetProperty("interestRate", out _) &&
                 root.TryGetProperty("loanAmount", out _))
        {
            return JsonSerializer.Deserialize<LoanAccount>(root.GetRawText(), options);
        }
        else
        {
            // Try to determine by name or default to checking account
            if (root.TryGetProperty("name", out var nameElement))
            {
                var name = nameElement.GetString()?.ToLower() ?? "";
                if (name.Contains("saving"))
                    return JsonSerializer.Deserialize<SavingsAccount>(root.GetRawText(), options);
            }

            // Default to CheckingAccount
            return JsonSerializer.Deserialize<CheckingAccount>(root.GetRawText(), options);
        }
    }

    public override void Write(Utf8JsonWriter writer, Account value, JsonSerializerOptions options)
    {
        // Serialize based on actual runtime type
        JsonSerializer.Serialize(writer, value, value.GetType(), options);
    }
}
