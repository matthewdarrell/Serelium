using System.Net;
using System.Text.RegularExpressions;
using System.Text;
using BudgetApp.Core.Billing;
using BudgetApp.Core.Configuration;
using BudgetApp.Core.Interfaces;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.HttpsPolicy;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BudgetApp.Tests.Api;

public sealed class CapturingEmail : ITransactionalEmail
{
    public List<SentEmail> Messages { get; } = new();

    public Task SendAsync(string to, string subject, string textBody, CancellationToken cancellationToken = default)
    {
        Messages.Add(new SentEmail(to, subject, textBody));
        return Task.CompletedTask;
    }
}

public sealed record SentEmail(string To, string Subject, string Body);

/// <summary>Stands in for Stripe so a test never opens a socket.</summary>
public sealed class RecordingGateway : IBillingGateway
{
    public List<CheckoutRequest> Checkouts { get; } = new();
    public List<PortalRequest> Portals { get; } = new();

    public Task<BillingSession> CreateCheckoutAsync(CheckoutRequest request, CancellationToken cancellationToken = default)
    {
        Checkouts.Add(request);
        return Task.FromResult(new BillingSession { Id = "cs_test_fake", Url = "https://billing.test/checkout" });
    }

    public Task<BillingSession> CreatePortalAsync(PortalRequest request, CancellationToken cancellationToken = default)
    {
        Portals.Add(request);
        return Task.FromResult(new BillingSession { Id = "bps_test_fake", Url = "https://billing.test/portal" });
    }
}

/// <summary>
/// SaaS-mode host. HTTPS so Secure cookies are stored. Limits are high unless a test lowers them.
/// </summary>
public sealed class SaasAppFactory : WebApplicationFactory<Program>
{
    private readonly string _databaseName = "Saas_" + Guid.NewGuid().ToString("N");

    public CapturingEmail Email { get; } = new();

    public bool Enabled { get; init; } = true;

    public int AuthPermitLimit { get; init; } = 1000;

    public int AuthEmailPermitLimit { get; init; } = 1000;

    public int ApiPermitLimit { get; init; } = 10000;

    public int DeviceStartPermitLimit { get; init; } = 1000;

    public int DeviceEmailPermitLimit { get; init; } = 1000;

    public int DevicePollIntervalSeconds { get; init; } = 1;

    public TimeSpan? TokenLifespan { get; init; }

    public string? PublicBaseUrl { get; init; }

    public bool AllowInsecureLocalhost { get; init; }

    public bool LocalSmoke { get; init; }

    public string EnvironmentName { get; init; } = "Testing";

    public string PriceId { get; init; } = "price_fake_budget_saas";

    public string SignupInviteCode { get; init; } = "";

    public bool SkipEmailVerification { get; init; }

    public string BillingMode { get; init; } = "";

    public string WebhookSecret { get; init; } = "whsec_test_fake_budget_saas";

    public RecordingGateway Gateway { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(EnvironmentName);
        builder.UseSetting("Testing:UseInMemory", "true");
        builder.UseSetting("Testing:DatabaseName", _databaseName);
        builder.UseSetting("Saas:Enabled", Enabled ? "true" : "false");
        builder.UseSetting("Saas:TrialDays", "14");
        builder.UseSetting("Saas:PublicBaseUrl", PublicBaseUrl ?? "");
        builder.UseSetting("Saas:SignupInviteCode", SignupInviteCode);
        builder.UseSetting("Saas:SkipEmailVerification", SkipEmailVerification ? "true" : "false");
        builder.UseSetting("Saas:Billing:Mode", BillingMode);
        builder.UseSetting("Saas:AllowInsecureLocalhost", AllowInsecureLocalhost ? "true" : "false");
        builder.UseSetting("Saas:LocalSmoke", LocalSmoke ? "true" : "false");
        builder.UseSetting("HTTPS_PORT", "443");
        builder.UseSetting("Saas:RateLimits:AuthPermitLimit", AuthPermitLimit.ToString());
        builder.UseSetting("Saas:RateLimits:AuthEmailPermitLimit", AuthEmailPermitLimit.ToString());
        builder.UseSetting("Saas:RateLimits:ApiPermitLimit", ApiPermitLimit.ToString());
        builder.UseSetting("Saas:RateLimits:DeviceStartPermitLimit", DeviceStartPermitLimit.ToString());
        builder.UseSetting("Saas:RateLimits:DeviceEmailPermitLimit", DeviceEmailPermitLimit.ToString());
        builder.UseSetting("Saas:RateLimits:DevicePollIntervalSeconds", DevicePollIntervalSeconds.ToString());
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ITransactionalEmail>();
            services.AddSingleton(Email);
            services.AddSingleton<ITransactionalEmail>(Email);
            // The framework does not send HSTS to localhost. Drop that exclusion here
            // so the test host can see the header the SaaS pipeline adds.
            services.PostConfigure<HstsOptions>(options => options.ExcludedHosts.Clear());
            services.RemoveAll<IBillingGateway>();
            services.AddSingleton<IBillingGateway>(Gateway);
            services.Configure<SaasOptions>(options =>
            {
                options.Enabled = Enabled;
                options.TrialDays = 14;
                options.GraceDays = 7;
                options.PublicBaseUrl = PublicBaseUrl ?? "";
                options.AllowInsecureLocalhost = AllowInsecureLocalhost;
                options.LocalSmoke = LocalSmoke;
                options.RateLimits.AuthPermitLimit = AuthPermitLimit;
                options.RateLimits.AuthEmailPermitLimit = AuthEmailPermitLimit;
                options.RateLimits.ApiPermitLimit = ApiPermitLimit;
                options.RateLimits.DeviceStartPermitLimit = DeviceStartPermitLimit;
                options.RateLimits.DeviceEmailPermitLimit = DeviceEmailPermitLimit;
                options.RateLimits.DevicePollIntervalSeconds = DevicePollIntervalSeconds;
                options.Stripe.SecretKey = "sk_test_fake_budget_saas";
                options.Stripe.WebhookSecret = WebhookSecret;
                options.Stripe.PriceId = PriceId;
                options.Stripe.ApiBase = "http://127.0.0.1:9";
                options.SignupInviteCode = SignupInviteCode;
                options.SkipEmailVerification = SkipEmailVerification;
                options.Billing.Mode = BillingMode;
            });
            if (TokenLifespan is TimeSpan life)
            {
                services.Configure<DataProtectionTokenProviderOptions>(options => options.TokenLifespan = life);
            }
        });
    }

    public HttpClient CreateBrowser()
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false,
            HandleCookies = true
        });
        client.Timeout = TimeSpan.FromSeconds(30);
        return client;
    }

    public HttpClient CreateApi(string? apiKey)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false,
            HandleCookies = false
        });
        client.Timeout = TimeSpan.FromSeconds(30);
        if (!string.IsNullOrEmpty(apiKey))
            client.DefaultRequestHeaders.Add("X-Api-Key", apiKey);
        return client;
    }

    public HttpClient CreatePlainHttp()
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("http://localhost"),
            AllowAutoRedirect = false,
            HandleCookies = true
        });
        client.Timeout = TimeSpan.FromSeconds(30);
        return client;
    }
}

public static class SaasForms
{
    public const string Password = "GoodPass1";

    public static async Task<HttpResponseMessage> PostPageAsync(
        HttpClient client,
        string path,
        IReadOnlyDictionary<string, string> fields)
    {
        var get = await client.GetAsync(path);
        var html = await get.Content.ReadAsStringAsync();
        Assert.True(get.IsSuccessStatusCode, $"{(int)get.StatusCode} GET {path}: {Trim(html)}");
        var body = new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Token(html)
        };
        foreach (var field in fields)
            body[field.Key] = field.Value;
        return await client.PostAsync(path, new FormUrlEncodedContent(body));
    }

    public static async Task<string> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        return text;
    }

    public static string Token(string html)
    {
        var match = Regex.Match(
            html,
            "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"",
            RegexOptions.IgnoreCase);
        if (!match.Success)
        {
            match = Regex.Match(
                html,
                "value=\"([^\"]+)\"[^>]*name=\"__RequestVerificationToken\"",
                RegexOptions.IgnoreCase);
        }

        Assert.True(match.Success, "Antiforgery token was missing.");
        return System.Net.WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    public static string SuccessAlert(string html)
    {
        var match = Regex.Match(html, "alert-success\">([^<]+)");
        return match.Success ? System.Net.WebUtility.HtmlDecode(match.Groups[1].Value).Trim() : "";
    }

    public static string LinkPath(CapturingEmail email, string recipient, string pagePath)
    {
        var message = email.Messages.Last(item =>
            item.To.Equals(recipient, StringComparison.OrdinalIgnoreCase)
            && item.Body.Contains(pagePath, StringComparison.Ordinal));
        var match = Regex.Match(message.Body, "https://[^\\s]+(" + Regex.Escape(pagePath) + "\\?\\S+)");
        if (!match.Success)
            match = Regex.Match(message.Body, "(" + Regex.Escape(pagePath) + "\\?\\S+)");
        Assert.True(match.Success, "Email did not contain " + pagePath);
        return match.Groups[1].Value;
    }

    public static (string UserId, string Token) ParseLink(string pathAndQuery)
    {
        var query = pathAndQuery.Contains('?') ? pathAndQuery[(pathAndQuery.IndexOf('?') + 1)..] : pathAndQuery;
        var parts = query.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=', 2))
            .ToDictionary(part => Uri.UnescapeDataString(part[0]), part => Uri.UnescapeDataString(part.Length > 1 ? part[1] : ""));
        Assert.True(parts.ContainsKey("userId") && parts.ContainsKey("token"));
        return (parts["userId"], parts["token"]);
    }

    public static async Task<HttpResponseMessage> SignupAsync(HttpClient client, string email, string? password = null, string? inviteCode = null)
    {
        var fields = new Dictionary<string, string>
        {
            ["Email"] = email,
            ["Password"] = password ?? Password
        };
        if (inviteCode != null)
            fields["InviteCode"] = inviteCode;
        return await PostPageAsync(client, "/signup", fields);
    }

    public static async Task<HttpResponseMessage> LoginAsync(HttpClient client, string userName, string password)
    {
        return await PostPageAsync(client, "/login", new Dictionary<string, string>
        {
            ["UserName"] = userName,
            ["Password"] = password,
            ["RememberMe"] = "true"
        });
    }

    public static async Task<string> ReadPageAsync(HttpClient client, string path)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var response = await client.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        await using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
        var buffer = new byte[512 * 1024];
        var read = 0;
        while (read < buffer.Length)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(read, Math.Min(8192, buffer.Length - read)), cts.Token);
            if (count == 0)
                break;
            read += count;
        }

        var html = Encoding.UTF8.GetString(buffer, 0, read);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path} {(int)response.StatusCode}: {Trim(html)}");
        return html;
    }

    public static void AssertHeaderAbsent(HttpResponseMessage response, string name)
    {
        var onResponse = response.Headers.TryGetValues(name, out var values);
        var onContent = response.Content.Headers.TryGetValues(name, out var contentValues);
        var text = onResponse ? string.Join(",", values!) : onContent ? string.Join(",", contentValues!) : "";
        Assert.False(onResponse || onContent, name + " was present: " + text);
    }

    public static string Trim(string html) =>
        html.Length <= 500 ? html : html[..500];

    public static string AuthCookie(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var values))
            return "";
        return values.FirstOrDefault(value => value.StartsWith("budget.auth", StringComparison.OrdinalIgnoreCase)) ?? "";
    }

    public static void AssertNoSecrets(string text, params string[] secrets)
    {
        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("bgt_", text, StringComparison.Ordinal);
    }
}
