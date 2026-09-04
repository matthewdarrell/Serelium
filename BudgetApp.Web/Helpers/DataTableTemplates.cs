using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace BudgetApp.Web.Helpers;

/// <summary>
/// Helper methods for creating common DataTable cell templates
/// </summary>
public static class DataTableTemplates
{
    /// <summary>
    /// Creates a simple badge template
    /// </summary>
    public static RenderFragment Badge(string text, string badgeClass = "bg-secondary")
    {
        return builder =>
        {
            builder.OpenElement(0, "span");
            builder.AddAttribute(1, "class", $"badge {badgeClass}");
            builder.AddContent(2, text);
            builder.CloseElement();
        };
    }

    /// <summary>
    /// Creates multiple badges
    /// </summary>
    public static RenderFragment Badges(params (string text, string badgeClass)[] badges)
    {
        return builder =>
        {
            var sequence = 0;
            foreach (var (text, badgeClass) in badges)
            {
                builder.OpenElement(sequence++, "span");
                builder.AddAttribute(sequence++, "class", $"badge {badgeClass}");
                builder.AddContent(sequence++, text);
                builder.CloseElement();
                builder.AddContent(sequence++, " "); // Space between badges
            }
        };
    }

    /// <summary>
    /// Creates action buttons template
    /// </summary>
    public static RenderFragment<T> ActionButtons<T>(
        Action<T> onEdit,
        Action<T> onDelete,
        string editText = "Edit",
        string deleteText = "Delete",
        Action<T>? onDuplicate = null,
        string duplicateText = "Duplicate")
    {
        return item => builder =>
        {
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "class", "btn-group");
            builder.AddAttribute(2, "role", "group");

            // Edit button
            builder.OpenElement(3, "button");
            builder.AddAttribute(4, "class", "btn btn-sm btn-outline-primary");
            builder.AddAttribute(5, "onclick", () => onEdit(item));
            builder.OpenElement(6, "i");
            builder.AddAttribute(7, "class", "bi bi-pencil");
            builder.CloseElement();
            builder.OpenElement(8, "span");
            builder.AddAttribute(81, "class", "action-label");
            builder.AddContent(82, $" {editText}");
            builder.CloseElement();
            builder.CloseElement();

            // Duplicate button (optional)
            if (onDuplicate != null)
            {
                builder.OpenElement(9, "button");
                builder.AddAttribute(10, "class", "btn btn-sm btn-outline-secondary");
                builder.AddAttribute(11, "onclick", () => onDuplicate(item));
                builder.OpenElement(12, "i");
                builder.AddAttribute(13, "class", "bi bi-copy");
                builder.CloseElement();
                builder.OpenElement(14, "span");
                builder.AddAttribute(141, "class", "action-label");
                builder.AddContent(142, $" {duplicateText}");
                builder.CloseElement();
                builder.CloseElement();
            }

            // Delete button
            builder.OpenElement(15, "button");
            builder.AddAttribute(16, "class", "btn btn-sm btn-outline-danger");
            builder.AddAttribute(17, "onclick", () => onDelete(item));
            builder.OpenElement(18, "i");
            builder.AddAttribute(19, "class", "bi bi-trash");
            builder.CloseElement();
            builder.OpenElement(20, "span");
            builder.AddAttribute(201, "class", "action-label");
            builder.AddContent(202, $" {deleteText}");
            builder.CloseElement();
            builder.CloseElement();

            builder.CloseElement(); // Close btn-group
        };
    }

    /// <summary>
    /// Creates a conditional badge template
    /// </summary>
    public static RenderFragment ConditionalBadge(bool condition, string trueText, string falseText,
        string trueBadgeClass = "bg-success", string falseBadgeClass = "bg-secondary")
    {
        return Badge(condition ? trueText : falseText, condition ? trueBadgeClass : falseBadgeClass);
    }

    /// <summary>
    /// Creates a text with description template (bold text with muted small text below)
    /// </summary>
    public static RenderFragment TextWithDescription(string text, string? description)
    {
        return builder =>
        {
            builder.OpenElement(0, "strong");
            builder.AddContent(1, text);
            builder.CloseElement();

            if (!string.IsNullOrEmpty(description))
            {
                builder.OpenElement(2, "br");
                builder.CloseElement();
                builder.OpenElement(3, "small");
                builder.AddAttribute(4, "class", "text-muted");
                builder.AddContent(5, description);
                builder.CloseElement();
            }
        };
    }

    /// <summary>
    /// Creates a template that shows different text/badge for null values
    /// </summary>
    public static RenderFragment NullableDisplay(object? value, string nullText = "", string nullClass = "text-muted")
    {
        return builder =>
        {
            if (value == null || (value is DateTime dt && dt == DateTime.MaxValue))
            {
                builder.OpenElement(0, "span");
                builder.AddAttribute(1, "class", nullClass);
                builder.AddContent(2, nullText);
                builder.CloseElement();
            }
            else
            {
                // Format DateTime values as date only
                if (value is DateTime dateValue)
                {
                    builder.AddContent(3, dateValue.ToString("MM/dd/yyyy"));
                }
                else
                {
                    builder.AddContent(3, value.ToString());
                }
            }
        };
    }

    /// <summary>
    /// Creates a date display with optional badge for soon/today
    /// </summary>
    public static RenderFragment DateWithBadge(DateTime? date, DateTime? endDate = null, bool showDueBadges = false)
    {
        return builder =>
        {
            if (date == null || date == DateTime.MaxValue)
            {
                builder.OpenElement(0, "span");
                builder.AddAttribute(1, "class", "text-muted");
                builder.AddContent(2, endDate.HasValue ? "Ended" : "Ongoing");
                builder.CloseElement();
            }
            else
            {
                builder.AddContent(3, date.Value.ToString("MM/dd/yyyy"));

                if (showDueBadges)
                {
                    if (date.Value.Date == DateTime.Today)
                    {
                        builder.AddContent(4, " ");
                        builder.OpenElement(5, "span");
                        builder.AddAttribute(6, "class", "badge bg-warning ms-1");
                        builder.AddContent(7, "Due Today");
                        builder.CloseElement();
                    }
                    else if (date.Value > DateTime.Today && date.Value <= DateTime.Today.AddDays(7))
                    {
                        builder.AddContent(8, " ");
                        builder.OpenElement(9, "span");
                        builder.AddAttribute(10, "class", "badge bg-info ms-1");
                        builder.AddContent(11, "Due Soon");
                        builder.CloseElement();
                    }
                }
            }
        };
    }
}
