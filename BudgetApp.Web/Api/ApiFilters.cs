using System.ComponentModel.DataAnnotations;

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

            var results = new List<ValidationResult>();
            if (!Validator.TryValidateObject(argument, new ValidationContext(argument), results, validateAllProperties: true))
            {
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
        }

        return await next(context);
    }
}
