namespace BudgetApp.Web.Helpers;

/// <summary>
/// Maps labeled values onto distinct pill CSS classes. Color never replaces the text.
/// </summary>
public static class PillMap
{
    public const string Frequency = "frequency";
    public const string PaymentMode = "payment";
    public const string AccountType = "account";
    public const string Status = "status";
    public const string Flow = "flow";
    public const string Role = "role";
    public const string Feedback = "feedback";
    public const string Source = "source";
    public const string Category = "category";
    public const string Billing = "billing";

    public static string ClassFor(string? kind, string? text)
    {
        var value = (text ?? string.Empty).Trim();
        if (value.Length == 0)
            return "sr-badge sr-badge-neutral";

        return (kind ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            Frequency => FrequencyClass(value),
            PaymentMode => PaymentClass(value),
            AccountType => AccountClass(value),
            Status => StatusClass(value),
            Flow => FlowClass(value),
            Role => RoleClass(value),
            Feedback => FeedbackClass(value),
            Source => SourceClass(value),
            Category => CategoryClass(value),
            Billing => BillingClass(value),
            _ => Infer(value)
        };
    }

    public static string FrequencyClass(string text)
    {
        var key = text.Trim().ToLowerInvariant();
        if (key is "one-time" or "once" or "onetime")
            return Pill("once");
        if (key is "daily" || (key.StartsWith("every ") && (key.EndsWith(" days") || key.EndsWith(" day"))))
            return Pill("daily");
        if (key is "biweekly" || key.Contains("biweek") || key.Contains("2 weeks"))
            return Pill("biweekly");
        if (key is "weekly" || key.Contains(" week"))
            return Pill("weekly");
        if (key.Contains("semi-monthly") || key.Contains("semimonthly") || key.Contains("semi monthly"))
            return Pill("semimonthly");
        if (key is "monthly" || key.Contains(" month"))
            return Pill("monthly");
        if (key is "quarterly" || key.Contains(" quarter"))
            return Pill("quarterly");
        if (key is "semiannually" or "semiannual" || key.Contains("half-year") || key.Contains("semi-annual"))
            return Pill("semiannual");
        if (key is "yearly" or "annually" or "annual" || key.Contains(" year"))
            return Pill("annual");
        if (key.StartsWith("every "))
            return Pill("custom");
        return Pill("once");
    }

    public static string PaymentClass(string text)
    {
        var key = text.Trim().ToLowerInvariant();
        if (key.Contains("statement"))
            return "sr-badge sr-pill sr-pill-statement";
        if (key.Contains("current") || key.Contains("full balance"))
            return "sr-badge sr-pill sr-pill-current";
        if (key.Contains("minimum") || key.Contains("min pay"))
            return "sr-badge sr-pill sr-pill-minimum";
        if (key.Contains("fixed"))
            return "sr-badge sr-pill sr-pill-fixed";
        if (key.Contains("dynamic"))
            return "sr-badge sr-pill sr-pill-dynamic";
        return "sr-badge sr-badge-neutral";
    }

    public static string AccountClass(string text)
    {
        var key = text.Trim().ToLowerInvariant();
        if (key.Contains("hsa"))
            return "sr-badge sr-pill sr-pill-hsa";
        if (key.Contains("brokerage") || key.Contains("invest"))
            return "sr-badge sr-pill sr-pill-brokerage";
        if (key.Contains("saving"))
            return "sr-badge sr-pill sr-pill-savings";
        if (key.Contains("credit") || key.Contains("card"))
            return "sr-badge sr-pill sr-pill-card";
        if (key.Contains("loan"))
            return "sr-badge sr-pill sr-pill-loan";
        if (key.Contains("check"))
            return "sr-badge sr-pill sr-pill-checking";
        return "sr-badge sr-badge-neutral";
    }

    public static string StatusClass(string text)
    {
        var key = text.Trim().ToLowerInvariant();
        if (key.Contains("past due") || key.Contains("overdue") || key is "due today")
            return "sr-badge sr-pill sr-pill-pastdue";
        if (key.Contains("at risk") || key.Contains("at-risk") || key.Contains("overdraft") || key.Contains("over-limit") || key.Contains("over limit") || key.Contains("mismatch") || key.Contains("does not pay"))
            return "sr-badge sr-pill sr-pill-atrisk";
        if (key.Contains("skip"))
            return "sr-badge sr-pill sr-pill-skipped";
        if (key.Contains("paid") || key.Contains("matched") || key is "active" or "enabled" or "done" || key.Contains("active plan"))
            return "sr-badge sr-pill sr-pill-paid";
        if (key.Contains("upcoming") || key.Contains("due soon") || key.EndsWith(" days") || key is "next" or "due soon" or "planned" or "triaged" or "new")
            return "sr-badge sr-pill sr-pill-upcoming";
        if (key is "wontfix" or "wont fix")
            return Pill("once");
        if (key.Contains("lock"))
            return "sr-badge sr-pill sr-pill-locked";
        if (key is "paused" or "inactive" or "disabled" or "revoked")
            return "sr-badge sr-pill sr-pill-paused";
        return "sr-badge sr-badge-neutral";
    }

    public static string RoleClass(string text)
    {
        var key = text.Trim().ToLowerInvariant();
        if (key is "owner")
            return "sr-badge sr-pill sr-pill-monthly";
        if (key is "admin")
            return "sr-badge sr-pill sr-pill-quarterly";
        if (key is "member")
            return Pill("once");
        return "sr-badge sr-badge-neutral";
    }

    public static string FeedbackClass(string text)
    {
        var key = text.Trim().ToLowerInvariant();
        if (key is "bug")
            return "sr-badge sr-pill sr-pill-atrisk";
        if (key is "feature" or "feature request")
            return "sr-badge sr-pill sr-pill-monthly";
        if (key is "complaint")
            return "sr-badge sr-pill sr-pill-weekly";
        if (key is "other")
            return Pill("once");
        return "sr-badge sr-badge-neutral";
    }

    public static string SourceClass(string text)
    {
        var key = text.Trim().ToLowerInvariant();
        if (key is "agent")
            return "sr-badge sr-pill sr-pill-current";
        if (key is "user")
            return "sr-badge sr-pill sr-pill-checking";
        return "sr-badge sr-badge-neutral";
    }

    public static string CategoryClass(string text)
    {
        var key = text.Trim().ToLowerInvariant();
        if (key is "fixed")
            return "sr-badge sr-pill sr-pill-fixed";
        if (key is "flexible")
            return "sr-badge sr-pill sr-pill-weekly";
        if (key is "savings")
            return "sr-badge sr-pill sr-pill-savings";
        if (key is "investing")
            return "sr-badge sr-pill sr-pill-brokerage";
        if (key is "exempt")
            return Pill("once");
        if (key is "income")
            return "sr-badge sr-pill sr-pill-income";
        return "sr-badge sr-badge-neutral";
    }

    public static string BillingClass(string text)
    {
        var key = text.Trim().ToLowerInvariant();
        if (key.Contains("past due") || key.Contains("unpaid") || key.Contains("canceled") || key.Contains("incomplete"))
            return "sr-badge sr-pill sr-pill-atrisk";
        if (key.Contains("trial"))
            return "sr-badge sr-pill sr-pill-monthly";
        if (key.Contains("active"))
            return "sr-badge sr-pill sr-pill-paid";
        if (key.Contains("no subscription") || key is "none")
            return Pill("once");
        return StatusClass(text);
    }

    public static string FlowClass(string text)
    {
        var key = text.Trim().ToLowerInvariant();
        if (key is "income")
            return "sr-badge sr-pill sr-pill-income";
        if (key is "expense")
            return "sr-badge sr-pill sr-pill-expense";
        if (key is "transfer")
            return "sr-badge sr-pill sr-pill-transfer";
        if (key is "interest")
            return "sr-badge sr-pill sr-pill-interest";
        if (key is "loan")
            return "sr-badge sr-pill sr-pill-loan";
        if (key.Contains("statement"))
            return "sr-badge sr-pill sr-pill-statement";
        return "sr-badge sr-badge-neutral";
    }

    private static string Infer(string text)
    {
        var freq = FrequencyClass(text);
        if (!freq.EndsWith("sr-pill-once") || text.Equals("One-time", StringComparison.OrdinalIgnoreCase) || text.Equals("Once", StringComparison.OrdinalIgnoreCase))
        {
            if (LooksLikeFrequency(text))
                return freq;
        }

        var payment = PaymentClass(text);
        if (!payment.EndsWith("sr-badge-neutral"))
            return payment;

        var account = AccountClass(text);
        if (!account.EndsWith("sr-badge-neutral"))
            return account;

        var flow = FlowClass(text);
        if (!flow.EndsWith("sr-badge-neutral"))
            return flow;

        var status = StatusClass(text);
        if (!status.EndsWith("sr-badge-neutral"))
            return status;

        return "sr-badge sr-badge-neutral";
    }

    private static bool LooksLikeFrequency(string text)
    {
        var key = text.Trim().ToLowerInvariant();
        return key is "one-time" or "once" or "daily" or "weekly" or "biweekly" or "monthly"
            or "quarterly" or "semiannually" or "yearly" or "annually" or "annual"
            || key.StartsWith("every ")
            || key.Contains("semi-monthly");
    }

    private static string Pill(string name) => $"sr-badge sr-pill sr-pill-{name}";
}
