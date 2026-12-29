using BudgetApp.Web.Models;
using Microsoft.AspNetCore.Components;

namespace BudgetApp.Web.Components.Shared;

public partial class DataTable<TItem>
{
    protected override void OnParametersSet()
    {
        base.OnParametersSet();

        // Apply grouping if GroupByColumnName parameter is set
        if (!string.IsNullOrEmpty(GroupByColumnName))
        {
            var column = Columns.FirstOrDefault(c => c.Name == GroupByColumnName);
            if (column != null)
            {
                GroupByColumn = column;
            }
        }
        else
        {
            GroupByColumn = null;
        }
    }

    // State management
    private void ToggleColumnMenu(string columnName)
    {
        if (columnMenuOpen.ContainsKey(columnName))
        {
            columnMenuOpen[columnName] = !columnMenuOpen[columnName];
        }
        else
        {
            columnMenuOpen[columnName] = true;
        }

        // Close other menus
        foreach (var key in columnMenuOpen.Keys.Where(k => k != columnName).ToList())
        {
            columnMenuOpen[key] = false;
        }

        StateHasChanged();
    }

    private bool IsColumnMenuOpen(string columnName)
    {
        return columnMenuOpen.TryGetValue(columnName, out var isOpen) && isOpen;
    }

    // Sorting
    private async Task ApplySort(string columnName, SortDirection direction)
    {
        sortColumnName = columnName;
        sortDirection = direction;

        await OnTableAction.InvokeAsync(new DataTableEventArgs
        {
            EventType = DataTableEventType.Sort,
            ColumnName = columnName,
            Data = direction
        });

        CloseAllMenus();
    }

    // Filtering
    private bool HasActiveFilter(string columnName)
    {
        return activeFilters.ContainsKey(columnName);
    }

    private string? GetFilterValue(string columnName)
    {
        if (activeFilters.TryGetValue(columnName, out var filter))
        {
            return filter.Value?.ToString();
        }
        return null;
    }

    private void UpdateTextFilter(string columnName, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            activeFilters.Remove(columnName);
        }
        else
        {
            activeFilters[columnName] = new ColumnFilter
            {
                ColumnName = columnName,
                Operator = FilterOperator.Contains,
                Value = value
            };
        }

        EmitFilterEvent();
    }

    private HashSet<string> selectedCategoricalOptions = new();

    private bool IsOptionSelected(string columnName, string option)
    {
        if (activeFilters.TryGetValue(columnName, out var filter) && filter.Value is List<string> selected)
        {
            return selected.Contains(option);
        }
        return false;
    }

    private void ToggleCategoricalOption(string columnName, string option, bool isChecked)
    {
        if (!activeFilters.TryGetValue(columnName, out var filter))
        {
            filter = new ColumnFilter
            {
                ColumnName = columnName,
                Operator = FilterOperator.In,
                Value = new List<string>()
            };
            activeFilters[columnName] = filter;
        }

        var selected = (filter.Value as List<string>) ?? new List<string>();

        if (isChecked && !selected.Contains(option))
        {
            selected.Add(option);
        }
        else if (!isChecked && selected.Contains(option))
        {
            selected.Remove(option);
        }

        filter.Value = selected;

        if (!selected.Any())
        {
            activeFilters.Remove(columnName);
        }

        EmitFilterEvent();
    }

    private string? GetRangeMin(string columnName)
    {
        if (activeFilters.TryGetValue(columnName, out var filter))
        {
            return filter.Value?.ToString();
        }
        return null;
    }

    private string? GetRangeMax(string columnName)
    {
        if (activeFilters.TryGetValue(columnName, out var filter))
        {
            return filter.Value2?.ToString();
        }
        return null;
    }

    private void UpdateRangeFilter(string columnName, string? min, string? max)
    {
        if (!activeFilters.TryGetValue(columnName, out var filter))
        {
            filter = new ColumnFilter
            {
                ColumnName = columnName,
                Operator = FilterOperator.Between
            };
            activeFilters[columnName] = filter;
        }

        if (min != null && decimal.TryParse(min, out var minValue))
        {
            filter.Value = minValue;
        }

        if (max != null && decimal.TryParse(max, out var maxValue))
        {
            filter.Value2 = maxValue;
        }

        if (filter.Value == null && filter.Value2 == null)
        {
            activeFilters.Remove(columnName);
        }

        EmitFilterEvent();
    }

    private string? GetDateRangeMin(string columnName)
    {
        if (activeFilters.TryGetValue(columnName, out var filter) && filter.Value is DateTime minDate)
        {
            return minDate.ToString("yyyy-MM-dd");
        }
        return null;
    }

    private string? GetDateRangeMax(string columnName)
    {
        if (activeFilters.TryGetValue(columnName, out var filter) && filter.Value2 is DateTime maxDate)
        {
            return maxDate.ToString("yyyy-MM-dd");
        }
        return null;
    }

    private void UpdateDateRangeFilter(string columnName, string? min, string? max)
    {
        if (!activeFilters.TryGetValue(columnName, out var filter))
        {
            filter = new ColumnFilter
            {
                ColumnName = columnName,
                Operator = FilterOperator.Between
            };
            activeFilters[columnName] = filter;
        }

        if (min != null && DateTime.TryParse(min, out var minDate))
        {
            filter.Value = minDate;
        }

        if (max != null && DateTime.TryParse(max, out var maxDate))
        {
            filter.Value2 = maxDate;
        }

        if (filter.Value == null && filter.Value2 == null)
        {
            activeFilters.Remove(columnName);
        }

        EmitFilterEvent();
    }

    private void ClearColumnFilter(string columnName)
    {
        activeFilters.Remove(columnName);
        EmitFilterEvent();
        CloseAllMenus();
    }

    private async void EmitFilterEvent()
    {
        await OnTableAction.InvokeAsync(new DataTableEventArgs
        {
            EventType = DataTableEventType.Filter,
            Data = activeFilters.Values.ToList()
        });

        StateHasChanged();
    }

    // Grouping
    private async Task ApplyGrouping(ColumnDefinition<TItem> column)
    {
        GroupByColumn = column;
        expandedGroups.Clear();

        await OnTableAction.InvokeAsync(new DataTableEventArgs
        {
            EventType = DataTableEventType.Group,
            ColumnName = column.Name,
            Data = column.Name
        });

        CloseAllMenus();
    }

    private async Task ClearGrouping()
    {
        GroupByColumn = null;
        expandedGroups.Clear();

        await OnTableAction.InvokeAsync(new DataTableEventArgs
        {
            EventType = DataTableEventType.Group,
            ColumnName = null,
            Data = null
        });

        StateHasChanged();
    }

    private IEnumerable<IGrouping<string, TItem>> GetGroupedItems()
    {
        if (GroupByColumn == null) return Enumerable.Empty<IGrouping<string, TItem>>();

        return Items.GroupBy(item =>
        {
            var value = GroupByColumn.ValueSelector(item);
            return value?.ToString() ?? "(None)";
        });
    }

    private void ToggleGroup(string groupKey)
    {
        if (expandedGroups.Contains(groupKey))
        {
            expandedGroups.Remove(groupKey);
        }
        else
        {
            expandedGroups.Add(groupKey);
        }
    }

    private bool IsGroupExpanded(string groupKey)
    {
        return expandedGroups.Contains(groupKey);
    }

    private IEnumerable<(string DisplayName, decimal Sum, ColumnDefinition<TItem> Column)> GetGroupSummaries(IEnumerable<TItem> groupItems)
    {
        var items = groupItems.ToList();
        var numericColumns = Columns.Where(c => c.Type == ColumnType.Currency || c.Type == ColumnType.Numeric);

        foreach (var column in numericColumns)
        {
            var sum = items.Sum(item =>
            {
                var value = column.ValueSelector(item);
                return value is decimal d ? d : 0m;
            });

            yield return (column.DisplayName, sum, column);
        }
    }

    // Editing
    private async Task HandleValueChange(TItem item, ColumnDefinition<TItem> column, string? newValue)
    {
        if (column.OnValueChanged.HasDelegate)
        {
            await column.OnValueChanged.InvokeAsync((item, newValue));
        }
    }

    private static bool IsAmountColumn(ColumnDefinition<TItem> column) =>
        column.Type is ColumnType.Currency or ColumnType.Numeric;

    private string HeaderClass(ColumnDefinition<TItem> column)
    {
        var classes = new List<string>();
        if (column.HideOnMobile) classes.Add("hide-mobile");
        if (IsAmountColumn(column)) classes.Add("sr-amount");
        if (column.Type == ColumnType.Action) classes.Add("sr-col-actions");
        return string.Join(" ", classes);
    }

    private string CellClass(ColumnDefinition<TItem> column)
    {
        var classes = new List<string>();
        if (!string.IsNullOrWhiteSpace(column.CssClass)) classes.Add(column.CssClass);
        if (column.Type == ColumnType.Action) classes.Add("sr-col-actions");
        if (column.HideOnMobile) classes.Add("hide-mobile");
        if (column.Type == ColumnType.Currency) classes.Add("sr-amount sr-currency");
        else if (column.Type == ColumnType.Numeric) classes.Add("sr-amount sr-num");
        return string.Join(" ", classes);
    }

    // Formatting
    private string FormatValue(object? value, ColumnDefinition<TItem> column)
    {
        if (value == null) return string.Empty;

        if (!string.IsNullOrEmpty(column.FormatString))
        {
            if (value is IFormattable formattable)
            {
                return formattable.ToString(column.FormatString, null);
            }
        }

        return column.Type switch
        {
            ColumnType.Currency => value is decimal d ? d.ToString("C") : value.ToString() ?? "",
            ColumnType.Date => value is DateTime dt ? dt.ToString("MM/dd/yyyy") : value.ToString() ?? "",
            _ => value.ToString() ?? ""
        };
    }

    // Utility
    private void CloseAllMenus()
    {
        foreach (var key in columnMenuOpen.Keys.ToList())
        {
            columnMenuOpen[key] = false;
        }
        StateHasChanged();
    }
}
