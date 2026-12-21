using BudgetApp.Application.DTOs;
using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Common;
using BudgetApp.Core.Interfaces;
using BudgetApp.Web.Api;

namespace BudgetApp.Web.Api.V1;

public static class SpendReviewEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        var review = api.MapGroup("/spend-review").WithTags("SpendReview");

        review.MapGet("/", async (
            ISpendReviewService service,
            IPlanContextService plans,
            int? days = null,
            int? lookbackDays = null,
            DateOnly? startDate = null,
            DateOnly? endDate = null,
            decimal unbudgetedCategoryMinMonthly = SpendReviewRules.DefaultUnbudgetedCategoryMinMonthly,
            decimal driftMinPercent = SpendReviewRules.DefaultDriftMinPercent,
            decimal driftMinMonthlyAmount = SpendReviewRules.DefaultDriftMinMonthlyAmount,
            bool includeDismissed = false) =>
        {
            var rejected = RejectPlan(plans);
            if (rejected != null)
                return rejected;

            var problem = ValidateQuery(unbudgetedCategoryMinMonthly, driftMinPercent, driftMinMonthlyAmount);
            if (problem != null)
                return problem;

            return Results.Ok(await service.ReviewAsync(new SpendReviewQuery
            {
                Days = days,
                LookbackDays = lookbackDays,
                StartDate = startDate,
                EndDate = endDate,
                UnbudgetedCategoryMinMonthly = unbudgetedCategoryMinMonthly,
                DriftMinPercent = driftMinPercent,
                DriftMinMonthlyAmount = driftMinMonthlyAmount,
                IncludeDismissed = includeDismissed
            }));
        })
            .WithName("GetSpendReview")
            .WithSummary("Spend review of posted bank transactions. Default window is 90 days (days or lookbackDays 1-730). Optional startDate/endDate (yyyy-MM-dd) select an explicit window. Use days=30 for a recent check, days=180 or days=365 for seasonal and annual checks. Responses include windowDays, earliestTransactionDate, and effectiveDays so monthly averages use the history that actually exists. unbudgetedCategoryMinMonthly 100, driftMinPercent 15, driftMinMonthlyAmount 15, includeDismissed false. Real budget only.");

        review.MapPost("/dismissals", async (
            SpendReviewDismissalWriteRequest request,
            ISpendReviewService service,
            IPlanContextService plans,
            HttpContext http) =>
        {
            var rejected = RejectPlan(plans);
            if (rejected != null)
                return rejected;

            var created = await service.UpsertDismissalAsync(new SpendReviewDismissalDraft
            {
                Kind = request.Kind,
                TargetKey = request.TargetKey,
                ExpenseId = request.ExpenseId,
                IncomeId = request.IncomeId,
                TransferId = request.TransferId,
                SnoozeUntil = request.SnoozeUntil,
                Reason = request.Reason
            });
            return Results.Created(
                $"{http.Request.PathBase}/api/v1/spend-review/dismissals/{created.Id}",
                created);
        })
            .WithName("UpsertSpendReviewDismissal")
            .WithSummary("Dismiss or snooze a merchant, category, drift, income, or transfer finding. Use the finding's findingType as kind and findingKey as targetKey. snoozeUntil null is permanent. The same kind and targetKey updates the existing row.");

        review.MapGet("/dismissals", async (
            ISpendReviewService service,
            bool includeExpired = false) =>
            Results.Ok(await service.ListDismissalsAsync(includeExpired)))
            .WithName("ListSpendReviewDismissals")
            .WithSummary("Dismissals for this workspace. Expired snoozes are omitted unless includeExpired=true.");

        review.MapDelete("/dismissals/{id:int}", async (
            int id,
            ISpendReviewService service,
            IPlanContextService plans) =>
        {
            var rejected = RejectPlan(plans);
            if (rejected != null)
                return rejected;

            var deleted = await service.DeleteDismissalAsync(id);
            return deleted
                ? Results.NoContent()
                : ApiProblems.NotFound("Dismissal was not found in this workspace.");
        })
            .WithName("DeleteSpendReviewDismissal")
            .WithSummary("Restore a finding by removing its dismissal. 404 outside this workspace.");
    }

    private static IResult? ValidateQuery(
        decimal unbudgetedCategoryMinMonthly,
        decimal driftMinPercent,
        decimal driftMinMonthlyAmount)
    {
        if (unbudgetedCategoryMinMonthly < 0m)
            return ApiProblems.Validation("unbudgetedCategoryMinMonthly", "unbudgetedCategoryMinMonthly cannot be negative.");
        if (driftMinPercent < 0m)
            return ApiProblems.Validation("driftMinPercent", "driftMinPercent cannot be negative.");
        if (driftMinMonthlyAmount < 0m)
            return ApiProblems.Validation("driftMinMonthlyAmount", "driftMinMonthlyAmount cannot be negative.");
        return null;
    }

    private static IResult? RejectPlan(IPlanContextService plans)
    {
        if (!plans.IsViewingPlan)
            return null;
        return ApiProblems.BadRequest(
            "Spend review runs against the real budget. Omit X-Budget-Plan or send real.");
    }
}
