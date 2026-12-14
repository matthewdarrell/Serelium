using System.Security.Claims;
using System.Text.Encodings.Web;
using BudgetApp.Application.Interfaces;
using BudgetApp.Infrastructure.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace BudgetApp.Web.Api;

/// <summary>
/// Authenticates <c>X-Api-Key</c> or <c>Authorization: Bearer &lt;key&gt;</c>.
/// A missing key is <see cref="AuthenticateResult.NoResult"/> so cookie auth on the UI is untouched.
/// API routes use a policy that names this scheme only, so a missing key is a 401 and not a login redirect.
/// </summary>
public class ApiKeyAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public ApiKeyAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : base(options, logger, encoder)
    {
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var presented = ReadPresentedKey();
        if (presented == null)
            return AuthenticateResult.NoResult();

        var keys = Context.RequestServices.GetRequiredService<IApiKeyService>();
        var authenticated = await keys.AuthenticateAsync(presented);
        if (authenticated == null)
            return AuthenticateResult.Fail("Invalid or revoked API key.");

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, authenticated.UserId),
            new(ClaimTypes.Name, authenticated.UserName),
            new(WorkspaceClaimTypes.WorkspaceId, authenticated.WorkspaceId.ToString())
        };
        // A key is confined to one workspace. Never copy is_system_admin, even when
        // the workspace owner is also the system admin.
        if (authenticated.IsWorkspaceOwner)
            claims.Add(new Claim(WorkspaceClaimTypes.IsWorkspaceOwner, "true"));

        var identity = new ClaimsIdentity(claims, ApiKeyDefaults.Scheme);
        var principal = new ClaimsPrincipal(identity);
        return AuthenticateResult.Success(new AuthenticationTicket(principal, ApiKeyDefaults.Scheme));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties? properties)
    {
        var hasKey = ReadPresentedKey() != null;
        var detail = hasKey
            ? "API key is invalid or revoked."
            : "API key is required. Send header X-Api-Key or Authorization: Bearer.";

        await Results.Problem(
            title: "Unauthorized",
            detail: detail,
            statusCode: StatusCodes.Status401Unauthorized).ExecuteAsync(Context);
    }

    private string? ReadPresentedKey()
    {
        if (Request.Headers.TryGetValue(ApiKeyDefaults.HeaderName, out var header))
        {
            var value = header.ToString().Trim();
            if (value.Length > 0)
                return value;
        }

        var authorization = Request.Headers.Authorization.ToString();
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
