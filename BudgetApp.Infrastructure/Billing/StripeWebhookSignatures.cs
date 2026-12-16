using Stripe;

namespace BudgetApp.Infrastructure.Billing;

/// <summary>
/// Signs a webhook body the same way Stripe.net verifies it.
/// The secret is the raw <c>whsec_</c> string as UTF-8, not a base64 decode of the suffix.
/// </summary>
public static class StripeWebhookSignatures
{
    public static string Header(string payload, string secret, long? unixTimestamp = null) =>
        EventUtility.GenerateSignatureHeader(payload, secret, unixTimestamp);
}
