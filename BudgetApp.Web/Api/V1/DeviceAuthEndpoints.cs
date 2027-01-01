using BudgetApp.Core.Configuration;
using BudgetApp.Core.Interfaces;
using BudgetApp.Web.Hosting;
using Microsoft.Extensions.Options;

namespace BudgetApp.Web.Api.V1;

public static class DeviceAuthEndpoints
{
    public const string DevicePath = "/api/v1/oauth/device";
    public const string TokenPath = "/api/v1/oauth/token";

    public static void Map(WebApplication app)
    {
        app.MapPost(DevicePath, StartAsync)
            .AllowAnonymous()
            .DisableAntiforgery()
            .WithName("StartDeviceAuthorization")
            .WithTags("DeviceAuth")
            .WithSummary("Start assistant access. Returns a user code and a verification URL. Nothing is created until a person approves.");

        app.MapPost(TokenPath, PollAsync)
            .AllowAnonymous()
            .DisableAntiforgery()
            .WithName("PollDeviceToken")
            .WithTags("DeviceAuth")
            .WithSummary("Poll for the scoped API key after the person approves. The key is returned once.");
    }

    private static async Task<IResult> StartAsync(
        DeviceStartBody body,
        HttpContext http,
        IDeviceAuthorizationService devices,
        DeviceAuthRateLimiters limits,
        IOptions<SaasOptions> saas)
    {
        var email = (body.Email ?? string.Empty).Trim().ToLowerInvariant();
        var ip = SaasLinks.ClientIp(http) ?? "unknown";
        if (!await limits.AllowStartAsync(ip, email, http.RequestAborted))
        {
            http.Response.Headers.RetryAfter = DeviceAuthRateLimiters.RetryAfterSeconds();
            return DeviceAuthRateLimiters.TooMany();
        }

        var result = await devices.StartAsync(new DeviceStartRequest
        {
            Email = body.Email ?? "",
            InviteCode = body.InviteCode,
            AgentName = body.AgentName ?? body.ClientName,
            IpAddress = ip,
            VerificationBaseUrl = BaseUrl(http, saas.Value)
        });

        if (!result.Accepted)
            return ApiProblems.BadRequest(result.Error ?? "The request could not be started.");

        return Results.Json(new
        {
            device_code = result.DeviceCode,
            user_code = result.UserCode,
            verification_uri = result.VerificationUri,
            verification_uri_complete = result.VerificationUriComplete,
            expires_in = result.ExpiresIn,
            interval = result.Interval
        });
    }

    private static async Task<IResult> PollAsync(
        HttpContext http,
        IDeviceAuthorizationService devices)
    {
        string? grantType = null;
        string? deviceCode = null;
        if (http.Request.HasFormContentType)
        {
            var form = await http.Request.ReadFormAsync();
            grantType = form["grant_type"].ToString();
            deviceCode = form["device_code"].ToString();
        }
        else
        {
            var body = await http.Request.ReadFromJsonAsync<DeviceTokenBody>();
            grantType = body?.GrantType;
            deviceCode = body?.DeviceCode;
        }

        if (!string.IsNullOrWhiteSpace(grantType)
            && !string.Equals(grantType, "urn:ietf:params:oauth:grant-type:device_code", StringComparison.Ordinal)
            && !string.Equals(grantType, "device_code", StringComparison.OrdinalIgnoreCase))
        {
            return Results.Json(new { error = "unsupported_grant_type" }, statusCode: StatusCodes.Status400BadRequest);
        }

        var poll = await devices.PollAsync(deviceCode ?? "", SaasLinks.ClientIp(http), http.RequestAborted);
        if (poll.Succeeded)
        {
            return Results.Json(new
            {
                access_token = poll.AccessToken,
                token_type = poll.TokenType,
                scope = poll.Scope
            });
        }

        var status = poll.Error is "authorization_pending" or "slow_down"
            ? StatusCodes.Status400BadRequest
            : StatusCodes.Status400BadRequest;
        return Results.Json(new { error = poll.Error, interval = poll.Interval }, statusCode: status);
    }

    internal static string BaseUrl(HttpRequest request, SaasOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.PublicBaseUrl))
            return options.PublicBaseUrl.TrimEnd('/');
        return OnboardingEndpoints.BaseUrl(request);
    }

    private static string BaseUrl(HttpContext http, SaasOptions options) => BaseUrl(http.Request, options);
}

public sealed class DeviceStartBody
{
    public string? Email { get; set; }
    public string? InviteCode { get; set; }
    public string? AgentName { get; set; }
    public string? ClientName { get; set; }
}

public sealed class DeviceTokenBody
{
    [System.Text.Json.Serialization.JsonPropertyName("grant_type")]
    public string? GrantType { get; set; }

    [System.Text.Json.Serialization.JsonPropertyName("device_code")]
    public string? DeviceCode { get; set; }
}
