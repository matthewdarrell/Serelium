namespace BudgetApp.Application.Services;

/// <summary>
/// The same type, title, and description was already stored for this workspace inside the duplicate window.
/// The API maps this to 409. The existing row is left as it is.
/// </summary>
public sealed class FeedbackDuplicateException : Exception
{
    public FeedbackDuplicateException(int existingId, int windowHours)
        : base($"This workspace already submitted the same type, title, and description within the last {windowHours} hours (id {existingId}).")
    {
        ExistingId = existingId;
    }

    public int ExistingId { get; }
}

/// <summary>
/// The workspace is over the rolling hour or rolling 24-hour submission cap.
/// The API maps this to 429. Nothing is stored.
/// </summary>
public sealed class FeedbackRateLimitException : Exception
{
    public FeedbackRateLimitException(int perHour, int perDay)
        : base($"This workspace is limited to {perHour} feedback submissions per rolling hour and {perDay} per rolling 24 hours. Try again later.")
    {
    }
}
