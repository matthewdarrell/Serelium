using BudgetApp.Core.Configuration;

namespace BudgetApp.Web.Hosting;

public static class SaasLinks
{
    public static string BaseUrl(HttpRequest request, SaasOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.PublicBaseUrl))
            return options.PublicBaseUrl.TrimEnd('/');

        var pathBase = request.PathBase.HasValue && request.PathBase.Value != "/"
            ? request.PathBase.Value!.TrimEnd('/')
            : "";
        return $"{request.Scheme}://{request.Host}{pathBase}";
    }

    public static string BillingUrl(HttpRequest request, SaasOptions options) =>
        BaseUrl(request, options) + "/billing";

    public static string? ClientIp(HttpContext http) =>
        http.Connection.RemoteIpAddress?.ToString();
}
