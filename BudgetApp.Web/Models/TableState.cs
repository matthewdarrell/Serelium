namespace BudgetApp.Web.Models;

/// <summary>
/// Represents the persisted state of a DataTable including filters, sorting, and grouping.
/// Used for saving/loading table state from SessionStorage.
/// </summary>
public class TableState
{
    public List<ColumnFilterState> Filters { get; set; } = new();
    public ColumnSortState? Sort { get; set; }
    public string? GroupByColumnName { get; set; }
}

/// <summary>
/// Serializable representation of a column filter for state persistence.
/// Stores filter values as strings for JSON serialization compatibility.
/// </summary>
public class ColumnFilterState
{
    public string ColumnName { get; set; } = string.Empty;
    public string Operator { get; set; } = string.Empty; // FilterOperator enum value as string
    public string? ValueJson { get; set; } // Serialized value
    public string? Value2Json { get; set; } // Serialized value2 (for Between operator)

    /// <summary>
    /// Convert from ColumnFilter to ColumnFilterState
    /// </summary>
    public static ColumnFilterState FromColumnFilter(ColumnFilter filter)
    {
        return new ColumnFilterState
        {
            ColumnName = filter.ColumnName,
            Operator = filter.Operator.ToString(),
            ValueJson = filter.Value != null ? System.Text.Json.JsonSerializer.Serialize(filter.Value) : null,
            Value2Json = filter.Value2 != null ? System.Text.Json.JsonSerializer.Serialize(filter.Value2) : null
        };
    }

    /// <summary>
    /// Convert to ColumnFilter (Note: Values will be strings, pages must parse them)
    /// </summary>
    public ColumnFilter ToColumnFilter()
    {
        return new ColumnFilter
        {
            ColumnName = this.ColumnName,
            Operator = Enum.Parse<FilterOperator>(this.Operator),
            Value = this.ValueJson,
            Value2 = this.Value2Json
        };
    }
}

/// <summary>
/// Serializable representation of column sorting for state persistence.
/// </summary>
public class ColumnSortState
{
    public string ColumnName { get; set; } = string.Empty;
    public string Direction { get; set; } = "None"; // SortDirection enum value as string

    /// <summary>
    /// Convert from ColumnSort to ColumnSortState
    /// </summary>
    public static ColumnSortState FromColumnSort(ColumnSort sort)
    {
        return new ColumnSortState
        {
            ColumnName = sort.ColumnName,
            Direction = sort.Direction.ToString()
        };
    }

    /// <summary>
    /// Convert to ColumnSort
    /// </summary>
    public ColumnSort ToColumnSort()
    {
        return new ColumnSort
        {
            ColumnName = this.ColumnName,
            Direction = Enum.Parse<SortDirection>(this.Direction)
        };
    }
}
