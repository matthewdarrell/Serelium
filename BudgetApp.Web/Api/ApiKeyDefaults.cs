namespace BudgetApp.Web.Api;

public static class ApiKeyDefaults
{
    public const string Scheme = "ApiKey";
    public const string Policy = "ApiKey";
    public const string HeaderName = "X-Api-Key";
    public const string PlanHeaderName = "X-Budget-Plan";

    /// <summary>Id of the authenticated <c>ApiKey</c> row. Not a system-admin claim.</summary>
    public const string ApiKeyIdClaim = "api_key_id";
}
