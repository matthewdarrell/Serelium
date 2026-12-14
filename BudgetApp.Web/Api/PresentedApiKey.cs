namespace BudgetApp.Web.Api;

/// <summary>
/// Reads the key the caller presented. Missing means anonymous, not a failure.
/// </summary>
internal static class PresentedApiKey
{
    public static string? From(HttpRequest request)
    {
        if (request.Headers.TryGetValue(ApiKeyDefaults.HeaderName, out var header))
        {
            var value = header.ToString().Trim();
            if (value.Length > 0)
                return value;
        }

        var authorization = request.Headers.Authorization.ToString();
        const string bearer = "Bearer ";
        if (authorization.StartsWith(bearer, StringComparison.OrdinalIgnoreCase))
        {
            var token = authorization[bearer.Length..].Trim();
            if (token.Length > 0)
                return token;
        }

        return null;
    }
}
