using System.Text.Json;
using BudgetApp.Core.Billing;
using BudgetApp.Core.Common;
using Status = BudgetApp.Core.Common.SubscriptionStatuses;
using BudgetApp.Core.Configuration;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Stripe;
using Stripe.Checkout;

namespace BudgetApp.Infrastructure.Billing;

public sealed class StripeWebhookHandler : IStripeWebhookHandler
{
    public const string CheckoutCompleted = "checkout.session.completed";
    public const string SubscriptionCreated = "customer.subscription.created";
    public const string SubscriptionUpdated = "customer.subscription.updated";
    public const string SubscriptionDeleted = "customer.subscription.deleted";
    public const string InvoicePaid = "invoice.paid";
    public const string InvoicePaymentFailed = "invoice.payment_failed";

    private readonly IOptions<SaasOptions> _options;
    private readonly IDbContextFactory<BudgetDbContext> _contexts;
    private readonly ILogger<StripeWebhookHandler> _logger;

    public StripeWebhookHandler(
        IOptions<SaasOptions> options,
        IDbContextFactory<BudgetDbContext> contexts,
        ILogger<StripeWebhookHandler> logger)
    {
        _options = options;
        _contexts = contexts;
        _logger = logger;
    }

    public Task<StripeWebhookResult> HandleAsync(string payload, string? signatureHeader, CancellationToken cancellationToken = default) =>
        HandleAsync(payload, signatureHeader, fault: null, cancellationToken);

    /// <summary>
    /// <paramref name="fault"/> runs after the event id is reserved and before the workspace changes.
    /// Tests use it to prove a failure does not leave the event row behind.
    /// </summary>
    internal async Task<StripeWebhookResult> HandleAsync(
        string payload,
        string? signatureHeader,
        Func<CancellationToken, Task>? fault,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(signatureHeader))
            return StripeWebhookResult.BadRequest();

        var secret = _options.Value.Stripe?.WebhookSecret?.Trim() ?? "";
        if (secret.Length == 0)
            return StripeWebhookResult.BadRequest();

        Event stripeEvent;
        try
        {
            stripeEvent = EventUtility.ConstructEvent(
                payload,
                signatureHeader,
                secret,
                throwOnApiVersionMismatch: false);
        }
        catch (StripeException)
        {
            _logger.LogWarning("Stripe webhook signature was rejected.");
            return StripeWebhookResult.BadRequest();
        }

        if (string.IsNullOrWhiteSpace(stripeEvent.Id))
            return StripeWebhookResult.BadRequest();

        var createdUtc = ToUtc(stripeEvent.Created);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

        var row = new ProcessedStripeEvent
        {
            EventId = Truncate(stripeEvent.Id, 255),
            EventType = Truncate(stripeEvent.Type ?? "", 128),
            ReceivedAt = DateTime.UtcNow,
            StripeCreatedUtc = createdUtc,
            Outcome = ProcessedStripeOutcomes.Processed
        };
        db.ProcessedStripeEvents.Add(row);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException or ArgumentException)
        {
            // Postgres raises DbUpdateException on a duplicate event id. The InMemory test
            // store raises ArgumentException from Dictionary.Add. Either way a stored id is a replay.
            await SafeRollbackAsync(tx, cancellationToken);
            if (await EventExistsAsync(row.EventId, cancellationToken))
                return StripeWebhookResult.Ok();
            throw;
        }

        try
        {
            if (fault != null)
                await fault(cancellationToken);

            await ApplyAsync(db, row, stripeEvent, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }
        catch
        {
            await SafeRollbackAsync(tx, cancellationToken);
            await DeleteEventAsync(row.EventId, cancellationToken);
            throw;
        }

        _logger.LogInformation(
            "Stripe webhook {EventId} workspace {WorkspaceId} outcome {Outcome}.",
            row.EventId,
            row.WorkspaceId,
            row.Outcome);
        return StripeWebhookResult.Ok();
    }

    private async Task ApplyAsync(BudgetDbContext db, ProcessedStripeEvent row, Event stripeEvent, CancellationToken cancellationToken)
    {
        var kind = stripeEvent.Type switch
        {
            CheckoutCompleted => EventKind.Checkout,
            SubscriptionCreated or SubscriptionUpdated or SubscriptionDeleted => EventKind.Subscription,
            InvoicePaid => EventKind.InvoicePaid,
            InvoicePaymentFailed => EventKind.InvoiceFailed,
            _ => EventKind.Unknown
        };

        if (kind == EventKind.Unknown)
        {
            row.Outcome = ProcessedStripeOutcomes.Ignored;
            return;
        }

        var parsed = Parse(stripeEvent, kind);
        if (parsed == null)
        {
            row.Outcome = ProcessedStripeOutcomes.Ignored;
            return;
        }

        var workspace = await ResolveWorkspaceAsync(db, parsed, cancellationToken);
        if (workspace == null)
        {
            row.Outcome = ProcessedStripeOutcomes.Ignored;
            return;
        }

        row.WorkspaceId = workspace.Id;
        if (await NewerProcessedExistsAsync(db, workspace.Id, row, cancellationToken))
        {
            row.Outcome = ProcessedStripeOutcomes.Ignored;
            return;
        }

        if (kind == EventKind.Checkout && !string.Equals(parsed.Mode, StripeBillingGateway.SubscriptionMode, StringComparison.Ordinal))
        {
            row.Outcome = ProcessedStripeOutcomes.Ignored;
            return;
        }

        if (!await ClaimIdsAsync(db, workspace, parsed.CustomerId, parsed.SubscriptionId, cancellationToken))
        {
            row.Outcome = ProcessedStripeOutcomes.Ignored;
            return;
        }

        var oldStatus = workspace.SubscriptionStatus;
        switch (kind)
        {
            case EventKind.Checkout:
                break;
            case EventKind.Subscription:
                ApplySubscription(workspace, parsed);
                break;
            case EventKind.InvoicePaid:
                ApplyInvoicePaid(workspace);
                break;
            case EventKind.InvoiceFailed:
                ApplyInvoiceFailed(workspace);
                break;
        }

        db.AuditEvents.Add(new AuditEvent
        {
            OccurredUtc = DateTime.UtcNow,
            EventType = AuditEventTypes.SubscriptionChanged,
            WorkspaceId = workspace.Id,
            Summary = Summarize(oldStatus, workspace.SubscriptionStatus, row.EventId),
            MetadataJson = JsonSerializer.Serialize(new
            {
                eventId = row.EventId,
                oldStatus,
                newStatus = workspace.SubscriptionStatus
            })
        });
        row.Outcome = ProcessedStripeOutcomes.Processed;
    }

    private void ApplySubscription(Workspace workspace, ParsedEvent parsed)
    {
        if (parsed.CancelAtPeriodEnd is bool cancel)
            workspace.CancelAtPeriodEnd = cancel;
        if (parsed.CurrentPeriodEnd is DateTime periodEnd)
            workspace.CurrentPeriodEnd = periodEnd;
        if (!string.IsNullOrWhiteSpace(parsed.PriceId))
            workspace.StripePriceId = parsed.PriceId;

        switch (parsed.StripeStatus)
        {
            case Status.Trialing:
                workspace.SubscriptionStatus = Status.Trialing;
                if (parsed.TrialEnd is DateTime trialEnd)
                    workspace.TrialEndsAt = trialEnd;
                break;
            case Status.Active:
                workspace.SubscriptionStatus = Status.Active;
                workspace.GraceUntil = null;
                break;
            case Status.PastDue:
                workspace.SubscriptionStatus = Status.PastDue;
                SetGraceOnce(workspace);
                break;
            case Status.Canceled:
                workspace.SubscriptionStatus = Status.Canceled;
                break;
            case Status.Unpaid:
                workspace.SubscriptionStatus = Status.Unpaid;
                break;
            case "incomplete":
            case "incomplete_expired":
                workspace.SubscriptionStatus = Status.Incomplete;
                break;
        }
    }

    private static void ApplyInvoicePaid(Workspace workspace)
    {
        if (workspace.SubscriptionStatus is Status.PastDue
            or Status.Unpaid
            or Status.Incomplete
            or Status.None)
        {
            workspace.SubscriptionStatus = Status.Active;
            workspace.GraceUntil = null;
        }
    }

    private void ApplyInvoiceFailed(Workspace workspace)
    {
        workspace.SubscriptionStatus = Status.PastDue;
        SetGraceOnce(workspace);
    }

    private void SetGraceOnce(Workspace workspace)
    {
        if (workspace.GraceUntil != null)
            return;

        var days = _options.Value.GraceDays > 0 ? _options.Value.GraceDays : 7;
        workspace.GraceUntil = DateTime.UtcNow.AddDays(days);
    }

    private static async Task<bool> ClaimIdsAsync(
        BudgetDbContext db,
        Workspace workspace,
        string? customerId,
        string? subscriptionId,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(customerId)
            && !string.IsNullOrWhiteSpace(workspace.StripeCustomerId)
            && !string.Equals(workspace.StripeCustomerId, customerId, StringComparison.Ordinal))
            return false;

        if (!string.IsNullOrWhiteSpace(subscriptionId)
            && !string.IsNullOrWhiteSpace(workspace.StripeSubscriptionId)
            && !string.Equals(workspace.StripeSubscriptionId, subscriptionId, StringComparison.Ordinal))
            return false;

        if (!string.IsNullOrWhiteSpace(customerId))
        {
            var taken = await db.Workspaces.AsNoTracking().AnyAsync(
                item => item.Id != workspace.Id && item.StripeCustomerId == customerId,
                cancellationToken);
            if (taken)
                return false;
        }

        if (!string.IsNullOrWhiteSpace(subscriptionId))
        {
            var taken = await db.Workspaces.AsNoTracking().AnyAsync(
                item => item.Id != workspace.Id && item.StripeSubscriptionId == subscriptionId,
                cancellationToken);
            if (taken)
                return false;
        }

        if (!string.IsNullOrWhiteSpace(customerId))
            workspace.StripeCustomerId = customerId;
        if (!string.IsNullOrWhiteSpace(subscriptionId))
            workspace.StripeSubscriptionId = subscriptionId;
        return true;
    }

    private static async Task<Workspace?> ResolveWorkspaceAsync(
        BudgetDbContext db,
        ParsedEvent parsed,
        CancellationToken cancellationToken)
    {
        Workspace? byCustomer = null;
        if (!string.IsNullOrWhiteSpace(parsed.CustomerId))
        {
            byCustomer = await db.Workspaces.FirstOrDefaultAsync(
                item => item.StripeCustomerId == parsed.CustomerId,
                cancellationToken);
        }

        Workspace? bySubscription = null;
        if (!string.IsNullOrWhiteSpace(parsed.SubscriptionId))
        {
            bySubscription = await db.Workspaces.FirstOrDefaultAsync(
                item => item.StripeSubscriptionId == parsed.SubscriptionId,
                cancellationToken);
        }

        if (byCustomer != null && bySubscription != null && byCustomer.Id != bySubscription.Id)
            return null;

        if (byCustomer != null || bySubscription != null)
            return byCustomer ?? bySubscription;

        if (parsed.WorkspaceHint is not int hint)
            return null;

        var hinted = await db.Workspaces.FirstOrDefaultAsync(item => item.Id == hint, cancellationToken);
        if (hinted == null)
            return null;

        if (!string.IsNullOrWhiteSpace(parsed.CustomerId)
            && !string.IsNullOrWhiteSpace(hinted.StripeCustomerId)
            && !string.Equals(hinted.StripeCustomerId, parsed.CustomerId, StringComparison.Ordinal))
            return null;

        if (!string.IsNullOrWhiteSpace(parsed.SubscriptionId)
            && !string.IsNullOrWhiteSpace(hinted.StripeSubscriptionId)
            && !string.Equals(hinted.StripeSubscriptionId, parsed.SubscriptionId, StringComparison.Ordinal))
            return null;

        return hinted;
    }

    private static async Task<bool> NewerProcessedExistsAsync(
        BudgetDbContext db,
        int workspaceId,
        ProcessedStripeEvent current,
        CancellationToken cancellationToken)
    {
        return await db.ProcessedStripeEvents.AnyAsync(
            item => item.EventId != current.EventId
                && item.WorkspaceId == workspaceId
                && item.Outcome == ProcessedStripeOutcomes.Processed
                && item.StripeCreatedUtc > current.StripeCreatedUtc,
            cancellationToken);
    }

    private static ParsedEvent? Parse(Event stripeEvent, EventKind kind)
    {
        switch (kind)
        {
            case EventKind.Checkout when stripeEvent.Data.Object is Session session:
                return new ParsedEvent(
                    session.CustomerId,
                    session.SubscriptionId,
                    Hint(session.ClientReferenceId, session.Metadata),
                    session.Mode,
                    null,
                    null,
                    null,
                    null,
                    null);
            case EventKind.Subscription when stripeEvent.Data.Object is Subscription subscription:
                var item = subscription.Items?.Data?.FirstOrDefault();
                return new ParsedEvent(
                    subscription.CustomerId,
                    subscription.Id,
                    Hint(null, subscription.Metadata),
                    null,
                    MapStripeStatus(subscription.Status),
                    ToNullableUtc(subscription.TrialEnd),
                    ToNullableUtc(item?.CurrentPeriodEnd),
                    subscription.CancelAtPeriodEnd,
                    item?.Price?.Id);
            case EventKind.InvoicePaid or EventKind.InvoiceFailed when stripeEvent.Data.Object is Invoice invoice:
                return new ParsedEvent(
                    invoice.CustomerId,
                    invoice.Parent?.SubscriptionDetails?.SubscriptionId,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null);
            default:
                return null;
        }
    }

    private static string? MapStripeStatus(string? status) => status switch
    {
        "trialing" => Status.Trialing,
        "active" => Status.Active,
        "past_due" => Status.PastDue,
        "canceled" => Status.Canceled,
        "unpaid" => Status.Unpaid,
        "incomplete" => "incomplete",
        "incomplete_expired" => "incomplete_expired",
        _ => status
    };

    private static int? Hint(string? clientReferenceId, Dictionary<string, string>? metadata)
    {
        if (int.TryParse(clientReferenceId, out var fromReference) && fromReference > 0)
            return fromReference;
        if (metadata != null
            && metadata.TryGetValue(StripeBillingGateway.WorkspaceMetadataKey, out var raw)
            && int.TryParse(raw, out var fromMetadata)
            && fromMetadata > 0)
            return fromMetadata;
        return null;
    }

    private async Task<bool> EventExistsAsync(string eventId, CancellationToken cancellationToken)
    {
        await using var check = await _contexts.CreateDbContextAsync(cancellationToken);
        return await check.ProcessedStripeEvents.AsNoTracking().AnyAsync(item => item.EventId == eventId, cancellationToken);
    }

    private async Task DeleteEventAsync(string eventId, CancellationToken cancellationToken)
    {
        await using var cleanup = await _contexts.CreateDbContextAsync(cancellationToken);
        var stuck = await cleanup.ProcessedStripeEvents.FirstOrDefaultAsync(item => item.EventId == eventId, cancellationToken);
        if (stuck == null)
            return;

        cleanup.ProcessedStripeEvents.Remove(stuck);
        await cleanup.SaveChangesAsync(cancellationToken);
    }

    private static async Task SafeRollbackAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx, CancellationToken cancellationToken)
    {
        try
        {
            await tx.RollbackAsync(cancellationToken);
        }
        catch (Exception)
        {
            // The explicit delete is the guarantee when the provider rollback is a no-op.
        }
    }

    private static DateTime ToUtc(DateTime value)
    {
        if (value == default)
            return DateTime.UnixEpoch;
        return value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime();
    }

    private static DateTime? ToNullableUtc(DateTime? value)
    {
        if (value is not DateTime stamp || stamp == default)
            return null;
        return stamp.Kind == DateTimeKind.Utc ? stamp : stamp.ToUniversalTime();
    }

    private static string Summarize(string oldStatus, string newStatus, string eventId)
    {
        var text = oldStatus + " -> " + newStatus + " (" + eventId + ")";
        return text.Length <= 500 ? text : text[..500];
    }

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max];

    private enum EventKind
    {
        Unknown,
        Checkout,
        Subscription,
        InvoicePaid,
        InvoiceFailed
    }

    private sealed record ParsedEvent(
        string? CustomerId,
        string? SubscriptionId,
        int? WorkspaceHint,
        string? Mode,
        string? StripeStatus,
        DateTime? TrialEnd,
        DateTime? CurrentPeriodEnd,
        bool? CancelAtPeriodEnd,
        string? PriceId);
}
