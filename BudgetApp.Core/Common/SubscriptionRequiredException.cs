namespace BudgetApp.Core.Common;

/// <summary>
/// A gated workspace tried to change tenant data. The API turns this into 402
/// before the service runs. The UI backstop throws it if a button was not disabled.
/// </summary>
public sealed class SubscriptionRequiredException : InvalidOperationException
{
    public SubscriptionRequiredException()
        : base("This workspace is read-only until billing is active.")
    {
    }
}
