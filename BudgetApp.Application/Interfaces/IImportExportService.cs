namespace BudgetApp.Application.Interfaces;

public interface IImportExportService
{
    /// <summary>
    /// Exports all budget data (Accounts, Expenses, Incomes, Transfers) to a JSON string.
    /// Transactions are not exported as they are generated from recurring items.
    /// </summary>
    Task<string> ExportAllDataAsync();

    /// <summary>
    /// Imports budget data from a JSON string, replacing all existing data.
    /// After import, automatically regenerates all projected transactions.
    /// </summary>
    /// <param name="jsonData">JSON string containing budget data</param>
    /// <returns>Number of transactions generated after import</returns>
    Task<int> ImportAllDataAsync(string jsonData);
}
