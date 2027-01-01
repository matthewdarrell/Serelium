namespace BudgetApp.Core.Configuration;

/// <summary>
/// Hosted-product switches. <see cref="Enabled"/> defaults to false so Matthew's
/// personal instance keeps today's behaviour when the section is absent.
/// </summary>
public class SaasOptions
{
    public const string SectionName = "Saas";

    public bool Enabled { get; set; }

    /// <summary>Placeholder until Matthew sets the trial. Read when signup creates a workspace.</summary>
    public int TrialDays { get; set; } = 14;

    /// <summary>Days of write access after the first transition into past_due. Placeholder until Matthew sets it.</summary>
    public int GraceDays { get; set; } = 7;

    /// <summary>
    /// When SaaS mode is on, startup applies EF migrations only if this is true.
    /// Personal mode ignores it and always migrates on startup.
    /// </summary>
    public bool MigrateOnStartup { get; set; } = true;

    public string PublicBaseUrl { get; set; } = "";

    /// <summary>
    /// Plain HTTP on localhost only. Startup throws unless <see cref="PublicBaseUrl"/> is
    /// http://localhost, http://127.0.0.1, or http://[::1]. Hosted deploys leave this false.
    /// </summary>
    public bool AllowInsecureLocalhost { get; set; }

    /// <summary>
    /// Registers POST /api/local-smoke/api-key for the local smoke script. Same localhost
    /// rule as <see cref="AllowInsecureLocalhost"/>, and it also requires <see cref="Enabled"/>.
    /// </summary>
    public bool LocalSmoke { get; set; }

    public SaasEmailOptions Email { get; set; } = new();

    public SaasSmtpOptions Smtp { get; set; } = new();

    public SaasRateLimitOptions RateLimits { get; set; } = new();

    public SaasStripeOptions Stripe { get; set; } = new();

    public SaasBillingOptions Billing { get; set; } = new();

    /// <summary>
    /// When set, web signup requires this invite code. Empty leaves signup open
    /// to anyone who can reach the site.
    /// </summary>
    public string SignupInviteCode { get; set; } = "";

    /// <summary>
    /// When true, a new signup is marked verified immediately and can sign in
    /// without opening an email link. Use this when no mail sender is configured.
    /// </summary>
    public bool SkipEmailVerification { get; set; }

    public bool InviteRequired => !string.IsNullOrWhiteSpace(SignupInviteCode);

    public bool FreeBilling =>
        string.Equals(Billing?.Mode?.Trim(), SaasBillingOptions.FreeMode, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Invite-gated signup auto-verifies so a family invite works even when mail
    /// is not configured. The skip flag does the same for every signup.
    /// </summary>
    public bool AutoVerifySignup => SkipEmailVerification || InviteRequired;

    /// <summary>
    /// When true, device-flow approval waits until the account email is confirmed.
    /// Leave false while no mail sender is configured. Current invite-gated hosts
    /// already auto-verify, so this stays off unless an operator turns it on later.
    /// </summary>
    public bool DeviceEmailVerificationEnabled { get; set; }
}

/// <summary>
/// <see cref="Mode"/> <c>Free</c> comps every workspace: writes stay on and the
/// Billing page does not ask for a card. Any other value keeps the trial and Stripe path.
/// </summary>
public class SaasBillingOptions
{
    public const string FreeMode = "Free";

    public string Mode { get; set; } = "";
}

/// <summary>
/// Stripe settings. Committed config leaves these empty. Tests and the local compose file
/// use obvious fakes (<c>sk_test_fake_...</c>, <c>whsec_test_fake_...</c>). <see cref="ApiBase"/>
/// points at stripe-mock; empty uses Stripe's own API host.
/// </summary>
public class SaasStripeOptions
{
    public string SecretKey { get; set; } = "";
    public string WebhookSecret { get; set; } = "";
    public string PriceId { get; set; } = "";
    public string ApiBase { get; set; } = "";
}

/// <summary>
/// Which <see cref="BudgetApp.Core.Interfaces.ITransactionalEmail"/> implementation to use.
/// An empty <see cref="Provider"/> keeps the previous default: SMTP when <see cref="SaasSmtpOptions.Host"/>
/// is set, otherwise the log sender. Hosted tasks set <see cref="Provider"/> to <c>Ses</c>.
/// </summary>
public class SaasEmailOptions
{
    public string Provider { get; set; } = "";

    /// <summary>From address for SES. When set, SMTP uses it too; otherwise SMTP keeps <see cref="SaasSmtpOptions.From"/>.</summary>
    public string From { get; set; } = "";

    /// <summary>SES API region, for example <c>us-east-1</c>. The client uses the default AWS credential chain.</summary>
    public string SesRegion { get; set; } = "";

    /// <summary>Optional SES configuration set name. Empty means the request omits it.</summary>
    public string ConfigurationSet { get; set; } = "";
}

public class SaasSmtpOptions
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 1025;
    public string From { get; set; } = "";
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public bool UseSsl { get; set; }
}

public class SaasRateLimitOptions
{
    public int AuthPermitLimit { get; set; } = 10;
    public int AuthWindowMinutes { get; set; } = 10;
    public int AuthEmailPermitLimit { get; set; } = 5;
    public int AuthEmailWindowMinutes { get; set; } = 60;
    public int ApiPermitLimit { get; set; } = 600;
    public int ApiWindowMinutes { get; set; } = 1;
    public int DeviceStartPermitLimit { get; set; } = 10;
    public int DeviceStartWindowMinutes { get; set; } = 10;
    public int DeviceEmailPermitLimit { get; set; } = 5;
    public int DeviceEmailWindowMinutes { get; set; } = 60;
    public int DevicePollIntervalSeconds { get; set; } = 5;
    public int DeviceCodeLifetimeMinutes { get; set; } = 10;
}
