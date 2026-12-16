using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BudgetApp.Core.Common;
using BudgetApp.Infrastructure.Billing;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BudgetApp.Tests.Billing;

public class StripeBillingTests
{
    private const string Secret = "whsec_test_fake_budget_saas";

    [Fact]
    public async Task Webhook_RejectsBadMissingAndExpiredSignatures_AndWritesNothing()
    {
        using var factory = new Api.SaasAppFactory();
        var user = await Api.ApiTestUsers.SeedAsync(factory, "sig-owner");
        using var client = factory.CreateApi(null);
        var payload = InvoiceFailed("evt_bad", "cus_sig", user.WorkspaceId, 1_700_000_000);

        var missing = await PostAsync(client, payload, null);
        var bad = await PostAsync(client, payload, "t=1,v1=deadbeef");
        var expired = await PostAsync(client, payload, StripeWebhookSignatures.Header(payload, Secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 3600));

        var missingBody = await missing.Content.ReadAsStringAsync();
        var badBody = await bad.Content.ReadAsStringAsync();
        var expiredBody = await expired.Content.ReadAsStringAsync();
        Assert.True(missing.StatusCode == HttpStatusCode.BadRequest, "missing " + (int)missing.StatusCode + " " + missingBody);
        Assert.True(bad.StatusCode == HttpStatusCode.BadRequest, "bad " + (int)bad.StatusCode + " " + badBody);
        Assert.True(expired.StatusCode == HttpStatusCode.BadRequest, "expired " + (int)expired.StatusCode + " " + expiredBody);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
        var stored = await db.ProcessedStripeEvents.AsNoTracking().ToListAsync();
        Assert.True(stored.Count == 0, string.Join("; ", stored.Select(item => item.EventId + " " + item.EventType + " " + item.Outcome)));
        Assert.Equal(0, await db.AuditEvents.CountAsync(item => item.EventType == AuditEventTypes.SubscriptionChanged));
        var workspace = await db.Workspaces.SingleAsync(item => item.Id == user.WorkspaceId);
        Assert.Null(workspace.StripeCustomerId);
        Assert.Equal(SubscriptionStatuses.None, workspace.SubscriptionStatus);
    }

    [Fact]
    public async Task PaymentFailed_SetsGraceOnce_AndReplayDoesNotMoveIt()
    {
        using var factory = new Api.SaasAppFactory();
        var user = await Api.ApiTestUsers.SeedAsync(factory, "grace-owner");
        await SetWorkspaceAsync(factory, user.WorkspaceId, workspace =>
        {
            workspace.StripeCustomerId = "cus_grace";
            workspace.SubscriptionStatus = SubscriptionStatuses.Active;
        });

        using var client = factory.CreateApi(null);
        var firstPayload = InvoiceFailed("evt_grace_1", "cus_grace", user.WorkspaceId, 1_700_000_100);
        var first = await PostAsync(client, firstPayload, StripeWebhookSignatures.Header(firstPayload, Secret));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        DateTime? grace;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
            var workspace = await db.Workspaces.SingleAsync(item => item.Id == user.WorkspaceId);
            Assert.Equal(SubscriptionStatuses.PastDue, workspace.SubscriptionStatus);
            Assert.NotNull(workspace.GraceUntil);
            Assert.True(workspace.GraceUntil > DateTime.UtcNow.AddDays(6));
            Assert.True(workspace.GraceUntil < DateTime.UtcNow.AddDays(8));
            grace = workspace.GraceUntil;
            Assert.Equal(1, await db.AuditEvents.CountAsync(item => item.EventType == AuditEventTypes.SubscriptionChanged));
        }

        var replay = await PostAsync(client, firstPayload, StripeWebhookSignatures.Header(firstPayload, Secret));
        Assert.True(replay.StatusCode == HttpStatusCode.OK, ((int)replay.StatusCode) + " " + await replay.Content.ReadAsStringAsync());
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
            Assert.Equal(1, await db.ProcessedStripeEvents.CountAsync());
            Assert.Equal(1, await db.AuditEvents.CountAsync(item => item.EventType == AuditEventTypes.SubscriptionChanged));
        }

        var secondPayload = InvoiceFailed("evt_grace_2", "cus_grace", user.WorkspaceId, 1_700_000_200);
        var second = await PostAsync(client, secondPayload, StripeWebhookSignatures.Header(secondPayload, Secret));
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
            var workspace = await db.Workspaces.SingleAsync(item => item.Id == user.WorkspaceId);
            Assert.Equal(grace, workspace.GraceUntil);
            Assert.Equal(SubscriptionStatuses.PastDue, workspace.SubscriptionStatus);
            Assert.Equal(2, await db.ProcessedStripeEvents.CountAsync());
            Assert.Equal(2, await db.AuditEvents.CountAsync(item => item.EventType == AuditEventTypes.SubscriptionChanged));
        }
    }

    [Fact]
    public async Task SubscriptionEvents_MapEveryStatus_AndIgnoreOlderOrUnknownOnes()
    {
        using var factory = new Api.SaasAppFactory();
        var user = await Api.ApiTestUsers.SeedAsync(factory, "state-owner");
        var trialEnd = DateTimeOffset.UtcNow.AddDays(12).ToUnixTimeSeconds();
        var periodEnd = DateTimeOffset.UtcNow.AddDays(20).ToUnixTimeSeconds();
        await SetWorkspaceAsync(factory, user.WorkspaceId, workspace => workspace.StripeCustomerId = "cus_state");
        using var client = factory.CreateApi(null);

        await SendAsync(client, Subscription("evt_trial", "cus_state", "sub_state", "trialing", 1_700_000_300, trialEnd, periodEnd, user.WorkspaceId));
        var trialing = await ReloadAsync(factory, user.WorkspaceId);
        Assert.Equal(SubscriptionStatuses.Trialing, trialing.SubscriptionStatus);
        Assert.NotNull(trialing.TrialEndsAt);
        Assert.Equal("sub_state", trialing.StripeSubscriptionId);

        await SendAsync(client, Subscription("evt_active", "cus_state", "sub_state", "active", 1_700_000_400, null, periodEnd, user.WorkspaceId));
        var active = await ReloadAsync(factory, user.WorkspaceId);
        Assert.Equal(SubscriptionStatuses.Active, active.SubscriptionStatus);
        Assert.Null(active.GraceUntil);
        Assert.NotNull(active.CurrentPeriodEnd);

        await SendAsync(client, Subscription("evt_unpaid", "cus_state", "sub_state", "unpaid", 1_700_000_500, null, periodEnd, user.WorkspaceId));
        Assert.Equal(SubscriptionStatuses.Unpaid, (await ReloadAsync(factory, user.WorkspaceId)).SubscriptionStatus);

        await SendAsync(client, Subscription("evt_incomplete", "cus_state", "sub_state", "incomplete_expired", 1_700_000_600, null, periodEnd, user.WorkspaceId));
        var incomplete = await ReloadAsync(factory, user.WorkspaceId);
        Assert.Equal(SubscriptionStatuses.Incomplete, incomplete.SubscriptionStatus);
        Assert.Equal(1, await CountWorkspacesAsync(factory));

        await SendAsync(client, Subscription("evt_paused", "cus_state", "sub_state", "paused", 1_700_000_700, null, periodEnd, user.WorkspaceId));
        Assert.Equal(SubscriptionStatuses.Incomplete, (await ReloadAsync(factory, user.WorkspaceId)).SubscriptionStatus);

        await SendAsync(client, Subscription("evt_cancel", "cus_state", "sub_state", "canceled", 1_700_000_800, null, periodEnd, user.WorkspaceId));
        var canceled = await ReloadAsync(factory, user.WorkspaceId);
        Assert.Equal(SubscriptionStatuses.Canceled, canceled.SubscriptionStatus);
        Assert.True(canceled.CurrentPeriodEnd > DateTime.UtcNow);

        var older = Subscription("evt_old_active", "cus_state", "sub_state", "active", 1_700_000_100, null, periodEnd, user.WorkspaceId);
        await SendAsync(client, older);
        Assert.Equal(SubscriptionStatuses.Canceled, (await ReloadAsync(factory, user.WorkspaceId)).SubscriptionStatus);

        var unknown = Event("evt_unknown", "customer.created", 1_700_000_900, """{"id":"cus_state","object":"customer"}""");
        await SendAsync(client, unknown);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
        var stored = await db.ProcessedStripeEvents.SingleAsync(item => item.EventId == "evt_unknown");
        Assert.Equal(ProcessedStripeOutcomes.Ignored, stored.Outcome);
        Assert.Equal(SubscriptionStatuses.Canceled, (await db.Workspaces.SingleAsync(item => item.Id == user.WorkspaceId)).SubscriptionStatus);
    }

    [Fact]
    public async Task InvoicePaid_PromotesSomeStatuses_AndLeavesTrialAndCanceledAlone()
    {
        using var factory = new Api.SaasAppFactory();
        var trial = await Api.ApiTestUsers.SeedAsync(factory, "paid-trial");
        var canceled = await Api.ApiTestUsers.SeedAsync(factory, "paid-canceled");
        var due = await Api.ApiTestUsers.SeedAsync(factory, "paid-due");
        await SetWorkspaceAsync(factory, trial.WorkspaceId, workspace =>
        {
            workspace.StripeCustomerId = "cus_trial_paid";
            workspace.SubscriptionStatus = SubscriptionStatuses.Trialing;
            workspace.TrialEndsAt = DateTime.UtcNow.AddDays(5);
        });
        await SetWorkspaceAsync(factory, canceled.WorkspaceId, workspace =>
        {
            workspace.StripeCustomerId = "cus_cancel_paid";
            workspace.SubscriptionStatus = SubscriptionStatuses.Canceled;
        });
        await SetWorkspaceAsync(factory, due.WorkspaceId, workspace =>
        {
            workspace.StripeCustomerId = "cus_due_paid";
            workspace.SubscriptionStatus = SubscriptionStatuses.PastDue;
            workspace.GraceUntil = DateTime.UtcNow.AddDays(2);
        });

        using var client = factory.CreateApi(null);
        await SendAsync(client, InvoicePaid("evt_paid_trial", "cus_trial_paid", 1_700_001_000));
        await SendAsync(client, InvoicePaid("evt_paid_cancel", "cus_cancel_paid", 1_700_001_100));
        await SendAsync(client, InvoicePaid("evt_paid_due", "cus_due_paid", 1_700_001_200));

        Assert.Equal(SubscriptionStatuses.Trialing, (await ReloadAsync(factory, trial.WorkspaceId)).SubscriptionStatus);
        Assert.Equal(SubscriptionStatuses.Canceled, (await ReloadAsync(factory, canceled.WorkspaceId)).SubscriptionStatus);
        var promoted = await ReloadAsync(factory, due.WorkspaceId);
        Assert.Equal(SubscriptionStatuses.Active, promoted.SubscriptionStatus);
        Assert.Null(promoted.GraceUntil);
    }

    [Fact]
    public async Task Checkout_LinksTheWorkspace_AndDoesNotRetargetOrSteal()
    {
        using var factory = new Api.SaasAppFactory();
        var owner = await Api.ApiTestUsers.SeedAsync(factory, "checkout-owner");
        var other = await Api.ApiTestUsers.SeedAsync(factory, "checkout-other");
        await SetWorkspaceAsync(factory, owner.WorkspaceId, workspace =>
        {
            workspace.SubscriptionStatus = SubscriptionStatuses.Trialing;
            workspace.TrialEndsAt = DateTime.UtcNow.AddDays(4);
        });
        await SetWorkspaceAsync(factory, other.WorkspaceId, workspace => workspace.StripeCustomerId = "cus_taken");

        using var client = factory.CreateApi(null);
        await SendAsync(client, Checkout("evt_checkout", "cus_new", "sub_new", owner.WorkspaceId, 1_700_002_000));
        var linked = await ReloadAsync(factory, owner.WorkspaceId);
        Assert.Equal("cus_new", linked.StripeCustomerId);
        Assert.Equal("sub_new", linked.StripeSubscriptionId);
        Assert.Equal(SubscriptionStatuses.Trialing, linked.SubscriptionStatus);

        await SendAsync(client, Checkout("evt_retarget", "cus_other", "sub_other", owner.WorkspaceId, 1_700_002_100));
        Assert.Equal("cus_new", (await ReloadAsync(factory, owner.WorkspaceId)).StripeCustomerId);

        await SendAsync(client, Checkout("evt_steal", "cus_taken", "sub_stolen", owner.WorkspaceId, 1_700_002_200));
        var ownerAfter = await ReloadAsync(factory, owner.WorkspaceId);
        Assert.Equal("cus_new", ownerAfter.StripeCustomerId);
        Assert.Equal("sub_new", ownerAfter.StripeSubscriptionId);
        Assert.Equal("cus_taken", (await ReloadAsync(factory, other.WorkspaceId)).StripeCustomerId);
    }

    [Fact]
    public async Task CustomerEvent_DoesNotChangeAnotherWorkspace()
    {
        using var factory = new Api.SaasAppFactory();
        var first = await Api.ApiTestUsers.SeedAsync(factory, "iso-a");
        var second = await Api.ApiTestUsers.SeedAsync(factory, "iso-b");
        await SetWorkspaceAsync(factory, first.WorkspaceId, workspace =>
        {
            workspace.StripeCustomerId = "cus_a";
            workspace.SubscriptionStatus = SubscriptionStatuses.Active;
        });
        await SetWorkspaceAsync(factory, second.WorkspaceId, workspace =>
        {
            workspace.StripeCustomerId = "cus_b";
            workspace.SubscriptionStatus = SubscriptionStatuses.Trialing;
            workspace.TrialEndsAt = DateTime.UtcNow.AddDays(3);
        });

        using var client = factory.CreateApi(null);
        await SendAsync(client, InvoiceFailed("evt_only_a", "cus_a", first.WorkspaceId, 1_700_003_000));

        Assert.Equal(SubscriptionStatuses.PastDue, (await ReloadAsync(factory, first.WorkspaceId)).SubscriptionStatus);
        var untouched = await ReloadAsync(factory, second.WorkspaceId);
        Assert.Equal(SubscriptionStatuses.Trialing, untouched.SubscriptionStatus);
        Assert.Equal("cus_b", untouched.StripeCustomerId);
    }

    [Fact]
    public async Task FailedApply_DeletesTheEventRow_SoARetryCanRun()
    {
        using var factory = new Api.SaasAppFactory();
        var user = await Api.ApiTestUsers.SeedAsync(factory, "retry-owner");
        await SetWorkspaceAsync(factory, user.WorkspaceId, workspace => workspace.StripeCustomerId = "cus_retry");
        var payload = InvoiceFailed("evt_retry", "cus_retry", user.WorkspaceId, 1_700_004_000);
        var header = StripeWebhookSignatures.Header(payload, Secret);

        using (var scope = factory.Services.CreateScope())
        {
            var handler = (StripeWebhookHandler)scope.ServiceProvider.GetRequiredService<BudgetApp.Core.Interfaces.IStripeWebhookHandler>();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                handler.HandleAsync(payload, header, _ => throw new InvalidOperationException("boom"), CancellationToken.None));
        }

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
            Assert.Equal(0, await db.ProcessedStripeEvents.CountAsync());
            Assert.Equal(SubscriptionStatuses.None, (await db.Workspaces.SingleAsync(item => item.Id == user.WorkspaceId)).SubscriptionStatus);
        }

        using var client = factory.CreateApi(null);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(client, payload, header)).StatusCode);
        Assert.Equal(SubscriptionStatuses.PastDue, (await ReloadAsync(factory, user.WorkspaceId)).SubscriptionStatus);
    }

    [Fact]
    public async Task IgnoredNewerEvent_DoesNotBlockAnOlderHandledEvent()
    {
        using var factory = new Api.SaasAppFactory();
        var user = await Api.ApiTestUsers.SeedAsync(factory, "order-owner");
        await SetWorkspaceAsync(factory, user.WorkspaceId, workspace => workspace.StripeCustomerId = "cus_order");
        using var client = factory.CreateApi(null);

        await SendAsync(client, Event("evt_noise", "customer.created", 1_900_000_000, """{"id":"cus_order","object":"customer"}"""));
        await SendAsync(client, Subscription("evt_real", "cus_order", "sub_order", "active", 1_800_000_000, null, 1_900_000_000, user.WorkspaceId));

        var workspace = await ReloadAsync(factory, user.WorkspaceId);
        Assert.Equal(SubscriptionStatuses.Active, workspace.SubscriptionStatus);
        Assert.Equal("sub_order", workspace.StripeSubscriptionId);
    }

    [Fact]
    public async Task ReturningToActive_ClearsGrace()
    {
        using var factory = new Api.SaasAppFactory();
        var user = await Api.ApiTestUsers.SeedAsync(factory, "clear-grace");
        await SetWorkspaceAsync(factory, user.WorkspaceId, workspace =>
        {
            workspace.StripeCustomerId = "cus_clear";
            workspace.StripeSubscriptionId = "sub_clear";
            workspace.SubscriptionStatus = SubscriptionStatuses.PastDue;
            workspace.GraceUntil = DateTime.UtcNow.AddDays(3);
        });
        using var client = factory.CreateApi(null);
        await SendAsync(client, Subscription("evt_back", "cus_clear", "sub_clear", "active", 1_700_005_000, null, 1_800_000_000, user.WorkspaceId));
        var workspace = await ReloadAsync(factory, user.WorkspaceId);
        Assert.Equal(SubscriptionStatuses.Active, workspace.SubscriptionStatus);
        Assert.Null(workspace.GraceUntil);
    }

    private static async Task SendAsync(HttpClient client, string payload)
    {
        var response = await PostAsync(client, payload, StripeWebhookSignatures.Header(payload, Secret));
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, ((int)response.StatusCode) + " " + body);
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string payload, string? signature)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/stripe/webhook")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        if (signature != null)
            request.Headers.TryAddWithoutValidation("Stripe-Signature", signature);
        return client.SendAsync(request);
    }

    private static async Task SetWorkspaceAsync(Api.SaasAppFactory factory, int workspaceId, Action<BudgetApp.Core.Entities.Workspace> change)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
        var workspace = await db.Workspaces.SingleAsync(item => item.Id == workspaceId);
        change(workspace);
        await db.SaveChangesAsync();
    }

    private static async Task<BudgetApp.Core.Entities.Workspace> ReloadAsync(Api.SaasAppFactory factory, int workspaceId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
        return await db.Workspaces.AsNoTracking().SingleAsync(item => item.Id == workspaceId);
    }

    private static async Task<int> CountWorkspacesAsync(Api.SaasAppFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
        return await db.Workspaces.CountAsync();
    }

    private static string InvoiceFailed(string eventId, string customerId, int workspaceId, long created) =>
        Event(eventId, "invoice.payment_failed", created, InvoiceObject(customerId, "sub_" + workspaceId));

    private static string InvoicePaid(string eventId, string customerId, long created) =>
        Event(eventId, "invoice.paid", created, InvoiceObject(customerId, "sub_" + customerId));

    private static string InvoiceObject(string customerId, string subscriptionId) =>
        "{\"id\":\"in_" + customerId + "\",\"object\":\"invoice\",\"customer\":\"" + customerId +
        "\",\"parent\":{\"type\":\"subscription_details\",\"subscription_details\":{\"subscription\":\"" + subscriptionId + "\"}}}";

    private static string Checkout(string eventId, string customerId, string subscriptionId, int workspaceId, long created)
    {
        var obj = "{\"id\":\"cs_" + eventId + "\",\"object\":\"checkout.session\",\"mode\":\"subscription\",\"customer\":\"" +
                  customerId + "\",\"subscription\":\"" + subscriptionId + "\",\"client_reference_id\":\"" + workspaceId +
                  "\",\"metadata\":{\"workspace_id\":\"" + workspaceId + "\"}}";
        return Event(eventId, "checkout.session.completed", created, obj);
    }

    private static string Subscription(
        string eventId,
        string customerId,
        string subscriptionId,
        string status,
        long created,
        long? trialEnd,
        long periodEnd,
        int workspaceId)
    {
        var trial = trialEnd is long stamp ? stamp.ToString() : "null";
        var obj = "{\"id\":\"" + subscriptionId + "\",\"object\":\"subscription\",\"customer\":\"" + customerId +
                  "\",\"status\":\"" + status + "\",\"cancel_at_period_end\":false,\"trial_end\":" + trial +
                  ",\"metadata\":{\"workspace_id\":\"" + workspaceId +
                  "\"},\"items\":{\"object\":\"list\",\"data\":[{\"id\":\"si_" + eventId +
                  "\",\"object\":\"subscription_item\",\"current_period_end\":" + periodEnd +
                  ",\"price\":{\"id\":\"price_fake_budget_saas\",\"object\":\"price\"}}]}}";
        return Event(eventId, "customer.subscription.updated", created, obj);
    }

    private static string Event(string eventId, string type, long created, string dataObject) =>
        "{\"id\":\"" + eventId + "\",\"object\":\"event\",\"api_version\":\"2024-06-20\",\"created\":" + created +
        ",\"type\":\"" + type + "\",\"data\":{\"object\":" + dataObject +
        "},\"livemode\":false,\"pending_webhooks\":1,\"request\":{\"id\":null,\"idempotency_key\":null}}";
}
