namespace BudgetApp.Web.Api;

public static class ApiKeyDefaults
{
    public const string Scheme = "ApiKey";
    public const string Policy = "ApiKey";
    /// <summary>HTTP header names are case-insensitive. Docs spell this <c>X-API-Key</c>.</summary>
    public const string HeaderName = "X-API-Key";
    public const string PlanHeaderName = "X-Budget-Plan";

    /// <summary>Id of the authenticated <c>ApiKey</c> row. Not a system-admin claim.</summary>
    public const string ApiKeyIdClaim = "api_key_id";
}
