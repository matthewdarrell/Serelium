using System.Linq.Expressions;
using Microsoft.AspNetCore.Components;

namespace BudgetApp.Web.Models;

/// <summary>
/// Defines the configuration for a single column in the DataTable component
/// </summary>
/// <typeparam name="TItem">The type of data being displayed in the table</typeparam>
public class ColumnDefinition<TItem>
{
    /// <summary>Property name (used as identifier)</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Display name shown in column header</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>Function to extract the value from the item</summary>
    public Func<TItem, object?> ValueSelector { get; set; } = item => null;

    /// <summary>Type of data in this column</summary>
    public ColumnType Type { get; set; } = ColumnType.Text;

    /// <summary>Whether this column can be sorted</summary>
    public bool IsSortable { get; set; } = true;

    /// <summary>Whether this column can be filtered</summary>
    public bool IsFilterable { get; set; } = true;

    /// <summary>Whether this column can be used for grouping</summary>
    public bool IsGroupable { get; set; } = false;

    /// <summary>Whether this column supports inline editing</summary>
    public bool IsEditable { get; set; } = false;

    /// <summary>Available options for categorical columns</summary>
    public List<string> AvailableOptions { get; set; } = new();

    /// <summary>Optional custom render function for the cell</summary>
    public RenderFragment<TItem>? CellTemplate { get; set; }

    /// <summary>Optional custom render function for the header</summary>
    public RenderFragment? HeaderTemplate { get; set; }

    /// <summary>Optional CSS class for the column</summary>
    public string? CssClass { get; set; }

    /// <summary>Optional width for the column</summary>
    public string? Width { get; set; }

    /// <summary>Hide this column under the 641px shell breakpoint.</summary>
    public bool HideOnMobile { get; set; }

    /// <summary>Callback when editable value changes</summary>
    public EventCallback<(TItem Item, object? NewValue)> OnValueChanged { get; set; }

    /// <summary>Format string for displaying values (for dates, numbers, currency)</summary>
    public string? FormatString { get; set; }
}
