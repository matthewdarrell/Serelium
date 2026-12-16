using System.Net;
using BudgetApp.Core.Configuration;

namespace BudgetApp.Web.Hosting;

/// <summary>
/// Local compose runs on plain HTTP. Secure cookies and HTTPS redirection would block that.
/// Both switches refuse to start unless the public URL is an HTTP loopback address, so a
/// hosted task cannot turn them on by leaving a localhost URL out of the config.
/// </summary>
public static class SaasLocalHttp
{
    public static bool UseInsecureCookies(SaasOptions options, string? environmentName = null)
    {
        if (!options.AllowInsecureLocalhost && !options.LocalSmoke)
            return false;

        if (options.LocalSmoke && !options.Enabled)
        {
            throw new InvalidOperationException(
                "Saas:LocalSmoke requires Saas:Enabled. Leave it false on every hosted deploy.");
        }

        if (!IsLoopbackHttp(options.PublicBaseUrl))
        {
            var production = string.Equals(environmentName, "Production", StringComparison.OrdinalIgnoreCase);
            throw new InvalidOperationException(
                production
                    ? "Saas:AllowInsecureLocalhost and Saas:LocalSmoke cannot be set when ASPNETCORE_ENVIRONMENT is Production unless " +
                      "Saas:PublicBaseUrl is http://localhost, http://127.0.0.1, or http://[::1], with an optional port."
                    : "Saas:AllowInsecureLocalhost and Saas:LocalSmoke are only allowed when " +
                      "Saas:PublicBaseUrl is http://localhost, http://127.0.0.1, or http://[::1], with an optional port.");
        }

        return options.AllowInsecureLocalhost;
    }

    public static bool IsLoopbackHttp(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Contains('@', StringComparison.Ordinal))
            return false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
            return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
            return false;
        if (!string.IsNullOrEmpty(uri.UserInfo))
            return false;

        return IsLoopbackHost(uri.IdnHost);
    }

    public static bool IsLoopbackHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return false;

        var name = host.Trim().Trim('[', ']');
        if (name.Length == 0 || name.EndsWith('.'))
            return false;
        if (string.Equals(name, "localhost", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!IPAddress.TryParse(name, out var address))
            return false;

        return IPAddress.Loopback.Equals(address) || IPAddress.IPv6Loopback.Equals(address);
    }
}
