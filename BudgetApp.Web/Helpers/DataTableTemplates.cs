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
            builder.AddAttribute(1, "class", "sr-row-actions");
            builder.AddAttribute(2, "role", "group");

            builder.OpenElement(3, "button");
            builder.AddAttribute(4, "type", "button");
            builder.AddAttribute(5, "class", "btn sr-btn-icon");
            builder.AddAttribute(6, "title", editText);
            builder.AddAttribute(7, "aria-label", editText);
            builder.AddAttribute(8, "onclick", () => onEdit(item));
            builder.OpenElement(9, "i");
            builder.AddAttribute(10, "class", "bi bi-pencil");
            builder.AddAttribute(11, "aria-hidden", "true");
            builder.CloseElement();
            builder.CloseElement();

            if (onDuplicate != null)
            {
                builder.OpenElement(12, "button");
                builder.AddAttribute(13, "type", "button");
                builder.AddAttribute(14, "class", "btn sr-btn-icon");
                builder.AddAttribute(15, "title", duplicateText);
                builder.AddAttribute(16, "aria-label", duplicateText);
                builder.AddAttribute(17, "onclick", () => onDuplicate(item));
                builder.OpenElement(18, "i");
                builder.AddAttribute(19, "class", "bi bi-copy");
                builder.AddAttribute(20, "aria-hidden", "true");
                builder.CloseElement();
                builder.CloseElement();
            }

            builder.OpenElement(21, "button");
            builder.AddAttribute(22, "type", "button");
            builder.AddAttribute(23, "class", "btn sr-btn-icon is-danger");
            builder.AddAttribute(24, "title", deleteText);
            builder.AddAttribute(25, "aria-label", deleteText);
            builder.AddAttribute(26, "onclick", () => onDelete(item));
            builder.OpenElement(27, "i");
            builder.AddAttribute(28, "class", "bi bi-trash");
            builder.AddAttribute(29, "aria-hidden", "true");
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
                        builder.AddAttribute(6, "class", "sr-badge sr-pill sr-pill-pastdue ms-1");
                        builder.AddContent(7, "Due Today");
                        builder.CloseElement();
                    }
                    else if (date.Value > DateTime.Today && date.Value <= DateTime.Today.AddDays(7))
                    {
                        builder.AddContent(8, " ");
                        builder.OpenElement(9, "span");
                        builder.AddAttribute(10, "class", "sr-badge sr-pill sr-pill-upcoming ms-1");
                        builder.AddContent(11, "Due Soon");
                        builder.CloseElement();
                    }
                }
            }
        };
    }
}
