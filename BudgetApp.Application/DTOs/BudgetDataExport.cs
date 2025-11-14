using BudgetApp.Core.Entities;

namespace BudgetApp.Application.DTOs;

public class BudgetDataExport
{
    public DateTime ExportDate { get; set; }
    public string Version { get; set; } = "1.0";

    public List<Category> Categories { get; set; } = new();
    public List<Account> Accounts { get; set; } = new();
    public List<Expense> Expenses { get; set; } = new();
    public List<Income> Incomes { get; set; } = new();
    public List<Transfer> Transfers { get; set; } = new();

    public ExportSummary Summary { get; set; } = new();
}

public class ExportSummary
{
    public int CategoryCount { get; set; }
    public int AccountCount { get; set; }
    public int ExpenseCount { get; set; }
    public int IncomeCount { get; set; }
    public int TransferCount { get; set; }
    public int TotalRecords { get; set; }
}
