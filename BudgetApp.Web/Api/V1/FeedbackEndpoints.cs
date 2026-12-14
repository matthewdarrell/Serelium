using System.Security.Claims;
using BudgetApp.Application.DTOs;
using BudgetApp.Application.Interfaces;
using BudgetApp.Application.Services;
using BudgetApp.Core.Common;
using BudgetApp.Web.Api;

namespace BudgetApp.Web.Api.V1;

public static class FeedbackEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        var feedback = api.MapGroup("/feedback").WithTags("Feedback");

        feedback.MapPost("/", async (
            FeedbackWriteRequest request,
            IFeedbackService service,
            ClaimsPrincipal user,
            HttpContext http) =>
        {
            if (FeedbackGuard.ContainsApiKey(request.Title))
                return ApiProblems.Validation(nameof(request.Title), "Remove the API key. Title must not contain a bgt_ secret.");
            if (FeedbackGuard.ContainsApiKey(request.Description))
                return ApiProblems.Validation(nameof(request.Description), "Remove the API key. Description must not contain a bgt_ secret.");

            try
            {
                var created = await service.SubmitAsync(new FeedbackDraft
                {
                    Type = request.Type,
                    Source = request.Source,
                    Title = request.Title,
                    Description = request.Description,
                    Severity = request.Severity,
                    Context = request.Context,
                    AgentName = request.AgentName,
                    ApiKeyId = ApiKeyId(user)
                });
                return Results.Created(
                    $"{http.Request.PathBase}/api/v1/feedback/{created.Id}",
                    FeedbackResponse.From(created));
            }
            catch (FeedbackDuplicateException ex)
            {
                return Results.Problem(title: "Conflict", detail: ex.Message, statusCode: StatusCodes.Status409Conflict);
            }
            catch (FeedbackRateLimitException ex)
            {
                return Results.Problem(title: "Too many requests", detail: ex.Message, statusCode: StatusCodes.Status429TooManyRequests);
            }
        })
            .WithName("CreateFeedback")
            .WithSummary("File a feature request, bug, or complaint for this workspace. An exact duplicate within 24 hours is 409. Over 20 per rolling hour or 200 per rolling 24 hours is 429. A title or description that contains an API key is 400 and is not stored.");

        feedback.MapGet("/", async (
            string? status,
            int? limit,
            int? offset,
            IFeedbackService service) =>
        {
            var problem = ValidateList(status, limit, offset);
            if (problem != null)
                return problem;

            var items = await service.ListAsync(status, limit ?? FeedbackService.MaxListLimit, offset ?? 0);
            return Results.Ok(items.Select(FeedbackResponse.From));
        })
            .WithName("ListFeedback")
            .WithSummary("This workspace's feedback, newest first. Optional status filter. The response does not include the submitter, the key id, or the admin note.");

        feedback.MapGet("/{id:int}", async (int id, IFeedbackService service) =>
        {
            var item = await service.GetAsync(id);
            return item == null
                ? ApiProblems.NotFound("Feedback was not found in this workspace.")
                : Results.Ok(FeedbackResponse.From(item));
        })
            .WithName("GetFeedback")
            .WithSummary("One feedback item in this workspace. 404 for another workspace. Status is read-only.");
    }

    private static IResult? ValidateList(string? status, int? limit, int? offset)
    {
        if (!string.IsNullOrWhiteSpace(status) && FeedbackKinds.CanonicalStatus(status) == null)
            return ApiProblems.Validation("status", "Status must be New, Triaged, Planned, Done, or WontFix.");
        if (limit is < 1 or > FeedbackService.MaxListLimit)
            return ApiProblems.Validation("limit", $"limit must be between 1 and {FeedbackService.MaxListLimit}.");
        if (offset is < 0)
            return ApiProblems.Validation("offset", "offset must be zero or greater.");
        return null;
    }

    private static int? ApiKeyId(ClaimsPrincipal user)
    {
        var raw = user.FindFirstValue(ApiKeyDefaults.ApiKeyIdClaim);
        return int.TryParse(raw, out var id) && id > 0 ? id : null;
    }
}
