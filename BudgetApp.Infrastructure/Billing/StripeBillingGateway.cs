using BudgetApp.Core.Billing;
using BudgetApp.Core.Configuration;
using BudgetApp.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Stripe;

namespace BudgetApp.Infrastructure.Billing;

public sealed class StripeBillingGateway : IBillingGateway
{
    public const string SubscriptionMode = "subscription";
    public const string WorkspaceMetadataKey = "workspace_id";

    /// <summary>Stripe rejects <c>trial_end</c> when it is less than 48 hours ahead.</summary>
    public static readonly TimeSpan MinimumCheckoutTrial = TimeSpan.FromHours(48);

    private readonly IOptions<SaasOptions> _options;
    private readonly ILogger<StripeBillingGateway> _logger;

    public StripeBillingGateway(IOptions<SaasOptions> options, ILogger<StripeBillingGateway> logger)
    {
        _options = options;
        _logger = logger;
    }

    public static CheckoutDescription DescribeCheckout(CheckoutRequest request, DateTime utcNow)
    {
        var hasCustomer = !string.IsNullOrWhiteSpace(request.ExistingCustomerId);
        DateTime? trial = null;
        if (request.TrialEndsAt is DateTime ends && ends - utcNow >= MinimumCheckoutTrial)
            trial = ends;

        return new CheckoutDescription
        {
            Mode = SubscriptionMode,
            PriceId = request.PriceId,
            TrialEndsAt = trial,
            ClientReferenceId = request.WorkspaceId.ToString(),
            WorkspaceId = request.WorkspaceId,
            CustomerId = hasCustomer ? request.ExistingCustomerId : null,
            CustomerEmail = hasCustomer ? null : request.OwnerEmail
        };
    }

    public async Task<BillingSession> CreateCheckoutAsync(CheckoutRequest request, CancellationToken cancellationToken = default)
    {
        var plan = DescribeCheckout(request, DateTime.UtcNow);
        var options = new Stripe.Checkout.SessionCreateOptions
        {
            Mode = plan.Mode,
            SuccessUrl = request.SuccessUrl,
            CancelUrl = request.CancelUrl,
            ClientReferenceId = plan.ClientReferenceId,
            Customer = plan.CustomerId,
            CustomerEmail = plan.CustomerEmail,
            LineItems = new List<Stripe.Checkout.SessionLineItemOptions>
            {
                new() { Price = plan.PriceId, Quantity = 1 }
            },
            Metadata = WorkspaceMetadata(plan.WorkspaceId),
            SubscriptionData = new Stripe.Checkout.SessionSubscriptionDataOptions
            {
                Metadata = WorkspaceMetadata(plan.WorkspaceId)
            }
        };
        // A remaining trial under 48 hours is omitted so Checkout bills immediately.
        // Stripe rejects trial_end in that window. A longer local trial is sent as-is.
        if (plan.TrialEndsAt is DateTime trialEnd)
            options.SubscriptionData.TrialEnd = trialEnd;

        try
        {
            var session = await new Stripe.Checkout.SessionService(Client()).CreateAsync(options, cancellationToken: cancellationToken);
            return new BillingSession { Id = session.Id, Url = session.Url };
        }
        catch (StripeException ex)
        {
            _logger.LogWarning("Stripe checkout failed ({StripeError}).", ex.StripeError?.Type ?? "unknown");
            throw new InvalidOperationException("Stripe could not start the checkout session.");
        }
    }

    public async Task<BillingSession> CreatePortalAsync(PortalRequest request, CancellationToken cancellationToken = default)
    {
        var options = new Stripe.BillingPortal.SessionCreateOptions
        {
            Customer = request.CustomerId,
            ReturnUrl = request.ReturnUrl
        };

        try
        {
            var session = await new Stripe.BillingPortal.SessionService(Client()).CreateAsync(options, cancellationToken: cancellationToken);
            return new BillingSession { Id = session.Id, Url = session.Url };
        }
        catch (StripeException ex)
        {
            _logger.LogWarning("Stripe portal failed ({StripeError}).", ex.StripeError?.Type ?? "unknown");
            throw new InvalidOperationException("Stripe could not open the billing portal.");
        }
    }

    internal static Dictionary<string, string> WorkspaceMetadata(int workspaceId) =>
        new() { [WorkspaceMetadataKey] = workspaceId.ToString() };

    private StripeClient Client()
    {
        var stripe = _options.Value.Stripe ?? new SaasStripeOptions();
        var key = stripe.SecretKey?.Trim() ?? "";
        if (key.Length == 0)
            throw new InvalidOperationException("Stripe secret key is not configured.");

        var apiBase = string.IsNullOrWhiteSpace(stripe.ApiBase) ? null : stripe.ApiBase.Trim();
        return new StripeClient(key, clientId: null, httpClient: null, apiBase: apiBase);
    }
}
