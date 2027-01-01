using System.ComponentModel.DataAnnotations;
using BudgetApp.Core.Common;
using BudgetApp.Core.Configuration;
using BudgetApp.Core.Interfaces;
using Microsoft.Extensions.Options;

namespace BudgetApp.Web.Api;

internal static class ApiProblems
{
    public static IResult NotFound(string detail) =>
        Results.Problem(title: "Not found", detail: detail, statusCode: StatusCodes.Status404NotFound);

    public static IResult BadRequest(string detail) =>
        Results.Problem(title: "Invalid request", detail: detail, statusCode: StatusCodes.Status400BadRequest);

    public static IResult Forbidden(string detail) =>
        Results.Problem(title: "Forbidden", detail: detail, statusCode: StatusCodes.Status403Forbidden);

    public static IResult Validation(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}

internal static class ApiFilters
{
    public static async ValueTask<object?> Exceptions(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (SubscriptionRequiredException ex)
        {
            return PaymentRequired(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return ApiProblems.BadRequest(ex.Message);
        }
        catch (ArgumentException ex)
        {
            return ApiProblems.BadRequest(ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            return ApiProblems.Forbidden(ex.Message);
        }
        catch (NotSupportedException ex)
        {
            return ApiProblems.BadRequest(ex.Message);
        }
    }

    public static async ValueTask<object?> Validate(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        foreach (var argument in context.Arguments)
        {
            if (argument is null || argument.GetType().Namespace != "BudgetApp.Web.Api.V1")
                continue;

            var problem = ValidateRequest(argument);
            if (problem != null)
                return problem;
        }

        return await next(context);
    }

    /// <summary>Same DataAnnotations check the REST Validate filter runs.</summary>
    public static IResult? ValidateRequest(object argument)
    {
        var results = new List<ValidationResult>();
        if (Validator.TryValidateObject(argument, new ValidationContext(argument), results, validateAllProperties: true))
            return null;

        var errors = results
            .SelectMany(result =>
            {
                var members = result.MemberNames.Any() ? result.MemberNames : [""];
                return members.Select(member => (member, result.ErrorMessage ?? "Invalid value."));
            })
            .GroupBy(pair => pair.member)
            .ToDictionary(group => group.Key, group => group.Select(pair => pair.Item2).Distinct().ToArray());

        return Results.ValidationProblem(errors);
    }

    public static string? FirstValidationError(object argument)
    {
        var results = new List<ValidationResult>();
        if (Validator.TryValidateObject(argument, new ValidationContext(argument), results, validateAllProperties: true))
            return null;
        return results.Select(result => result.ErrorMessage).FirstOrDefault(message => !string.IsNullOrWhiteSpace(message))
            ?? "Invalid value.";
    }

    /// <summary>
    /// Runs after <see cref="Exceptions"/> and before <see cref="Validate"/> so a gated
    /// empty POST is 402, not a validation 400. GET, HEAD, and OPTIONS stay open.
    /// <c>POST /api/v1/feedback</c> stays open. The whole filter is a no-op when SaaS mode is off.
    /// </summary>
    /// <summary>
    /// Agent-scoped keys cannot list keys or read billing. Owner-scoped keys keep
    /// today's access. POST and DELETE of keys stay forbidden for every key.
    /// </summary>
    public static async ValueTask<object?> AgentScope(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var scope = http.User.FindFirst(ApiKeyDefaults.ApiKeyScopeClaim)?.Value;
        if (!BudgetApp.Core.Common.ApiKeyScopes.IsAgent(scope))
            return await next(context);

        var path = http.Request.Path;
        if (path.StartsWithSegments("/api/v1/api-keys") || path.StartsWithSegments("/api/v1/billing"))
        {
            return ApiProblems.Forbidden(
                "This assistant key can read and edit budget data. It cannot manage API keys or billing.");
        }

        return await next(context);
    }

    public static async ValueTask<object?> Billing(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var method = context.HttpContext.Request.Method;
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method))
            return await next(context);

        var path = (context.HttpContext.Request.PathBase + context.HttpContext.Request.Path).ToString().TrimEnd('/');
        if (path.Equals("/api/v1/feedback", StringComparison.OrdinalIgnoreCase))
            return await next(context);

        var options = context.HttpContext.RequestServices.GetRequiredService<IOptions<SaasOptions>>().Value;
        if (!options.Enabled)
            return await next(context);

        var entitlements = context.HttpContext.RequestServices.GetRequiredService<IEntitlementService>();
        if (await entitlements.WritesAllowedAsync(context.HttpContext.RequestAborted))
            return await next(context);

        return PaymentRequired("This workspace is read-only until billing is active.");
    }

    private static IResult PaymentRequired(string detail) =>
        Results.Problem(title: "Payment required", detail: detail, statusCode: StatusCodes.Status402PaymentRequired);
}
