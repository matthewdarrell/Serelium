namespace BudgetApp.Application.DTOs;

/// <summary>
/// Next projected occurrence of a dynamic credit-card payment.
/// <see cref="ResolvedNextAmount"/> is null when the projection walk cannot resolve it.
/// </summary>
public sealed class DynamicTransferResolution
{
    public int TransferId { get; init; }
    public bool IsDynamic { get; init; }
    public string ModeLabel { get; init; } = "";
    public decimal? ResolvedNextAmount { get; init; }
    public DateTime? ResolvedNextDate { get; init; }

    public bool IsResolved => ResolvedNextAmount.HasValue;

    public string DisplayText
    {
        get
        {
            if (!IsDynamic)
                return "";
            if (ResolvedNextAmount is decimal amount)
                return $"{ModeLabel} · {amount.ToString("C")}";
            return ModeLabel;
        }
    }
}
