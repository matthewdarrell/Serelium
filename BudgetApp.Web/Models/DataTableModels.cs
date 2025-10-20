namespace BudgetApp.Web.Models;

/// <summary>
/// Sort direction for column sorting
/// </summary>
public enum SortDirection
{
    None,
    Ascending,
    Descending
}

/// <summary>
/// Filter operator types
/// </summary>
public enum FilterOperator
{
    Contains,       // Text search
    Equals,         // Exact match
    In,             // Multiple values (categorical)
    GreaterThan,    // Numeric/Date
    LessThan,       // Numeric/Date
    Between         // Range (Numeric/Date)
}

/// <summary>
/// Represents an active filter on a column
/// </summary>
public class ColumnFilter
{
    public string ColumnName { get; set; } = string.Empty;
    public FilterOperator Operator { get; set; }
    public object? Value { get; set; }
    public object? Value2 { get; set; } // For Between operator (max value)
}

/// <summary>
/// Represents the current sort state
/// </summary>
public class ColumnSort
{
    public string ColumnName { get; set; } = string.Empty;
    public SortDirection Direction { get; set; }
}

/// <summary>
/// Event data for DataTable actions
/// </summary>
public class DataTableEventArgs
{
    public DataTableEventType EventType { get; set; }
    public string? ColumnName { get; set; }
    public object? Data { get; set; }
}

/// <summary>
/// Types of events the DataTable can emit
/// </summary>
public enum DataTableEventType
{
    Sort,
    Filter,
    Group,
    Edit,
    ClearFilters
}
