using BudgetApp.Core.Common;
using BudgetApp.Core.Configuration;
using BudgetApp.Core.Interfaces;
using BudgetApp.Web.Api;
using Microsoft.Extensions.Options;

namespace BudgetApp.Web.Mcp;

/// <summary>
/// Shared protections for MCP tools: Agent-scope denials, billing write guard,
/// REST DataAnnotations validation, and the same exception-to-message mapping.
/// Tools still call the same Application services as <c>/api/v1</c>.
/// </summary>
public sealed class McpPipeline
{
    private readonly IHttpContextAccessor _http;
    private readonly IOptions<SaasOptions> _saas;
    private readonly IEntitlementService _entitlements;

    public McpPipeline(
        IHttpContextAccessor http,
        IOptions<SaasOptions> saas,
        IEntitlementService entitlements)
    {
        _http = http;
        _saas = saas;
        _entitlements = entitlements;
    }

    public Task<string> ReadAsync(Func<Task<string>> action) =>
        RunAsync(write: false, feedback: false, request: null, action);

    public Task<string> WriteAsync(Func<Task<string>> action, object? request = null, bool feedback = false) =>
        RunAsync(write: true, feedback, request, action);

    public string RefuseAdmin(string tool) =>
        "This assistant key can read and edit budget data. It cannot manage API keys, billing, users, members, passwords, email, or delete the workspace. Refused tool: " + tool;

    private async Task<string> RunAsync(bool write, bool feedback, object? request, Func<Task<string>> action)
    {
        try
        {
            // Same order as the REST filters: billing before validation, so a gated
            // write is "payment required" rather than a validation error.
            if (write && !feedback && _saas.Value.Enabled)
            {
                if (!await _entitlements.WritesAllowedAsync(_http.HttpContext?.RequestAborted ?? CancellationToken.None))
                    return "Payment required. This workspace is read-only until billing is active.";
            }

            if (request != null)
            {
                var invalid = ApiFilters.FirstValidationError(request);
                if (invalid != null)
                    return invalid;
            }

            return await action();
        }
        catch (SubscriptionRequiredException ex)
        {
            return "Payment required. " + ex.Message;
        }
        catch (InvalidOperationException ex)
        {
            return ex.Message;
        }
        catch (ArgumentException ex)
        {
            return ex.Message;
        }
        catch (UnauthorizedAccessException ex)
        {
            return ex.Message;
        }
        catch (NotSupportedException ex)
        {
            return ex.Message;
        }
        catch (Exception)
        {
            return "An unexpected error occurred.";
        }
    }
}
