namespace BudgetApp.Web.Models;

/// <summary>
/// Defines the type of data displayed in a table column
/// </summary>
public enum ColumnType
{
    /// <summary>Text/string data - supports text search filtering</summary>
    Text,

    /// <summary>Categorical data with finite options - supports dropdown filtering and grouping</summary>
    Categorical,

    /// <summary>Numeric data - supports range filtering</summary>
    Numeric,

    /// <summary>Currency/money data - supports range filtering, formatted as currency</summary>
    Currency,

    /// <summary>Date/DateTime data - supports date range filtering</summary>
    Date,

    /// <summary>Action buttons - not sortable or filterable</summary>
    Action,

    /// <summary>Boolean/checkbox data - supports true/false filtering</summary>
    Boolean
}
