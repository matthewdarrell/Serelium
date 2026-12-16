using System.Security.Cryptography;
using System.Text;
using BudgetApp.Web.Api;

namespace BudgetApp.Web.Hosting;

public static class SaasApiRateLimit
{
    public static string Partition(HttpContext http)
    {
        var raw = Read(http);
        if (string.IsNullOrEmpty(raw))
            return "anonymous";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
    }

    private static string Read(HttpContext http)
    {
        if (http.Request.Headers.TryGetValue(ApiKeyDefaults.HeaderName, out var header))
        {
            var value = header.ToString().Trim();
            if (value.Length > 0)
                return value;
        }

        var authorization = http.Request.Headers.Authorization.ToString();
        const string bearer = "Bearer ";
        if (authorization.StartsWith(bearer, StringComparison.OrdinalIgnoreCase))
            return authorization[bearer.Length..].Trim();

        return string.Empty;
    }
}
