using System.Diagnostics;
using System.Net;
using System.Text;
using BudgetApp.Core.Common;
using BudgetApp.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BudgetApp.Tests.Billing;

public class SendTestWebhookScriptTests
{
    [Fact]
    public async Task DryRun_SignatureIsAcceptedByTheApp_AndOnlyLocalhostIsAllowed()
    {
        if (!OperatingSystem.IsWindows() && !File.Exists("/usr/bin/pwsh") && !File.Exists("/usr/local/bin/pwsh") && !File.Exists("/opt/microsoft/powershell/7/pwsh"))
            return;

        var script = Path.Combine(RepoRoot(), "scripts", "saas", "send-test-webhook.ps1");
        using var factory = new Api.SaasAppFactory();
        var user = await Api.ApiTestUsers.SeedAsync(factory, "script-owner");

        var dry = await RunAsync(
            script,
            "-DryRun",
            "-Url", "http://127.0.0.1:8095/api/stripe/webhook",
            "-EventType", "checkout.session.completed",
            "-EventId", "evt_script_1",
            "-CustomerId", "cus_script",
            "-SubscriptionId", "sub_script",
            "-WorkspaceId", user.WorkspaceId.ToString(),
            "-Created", "1700001111");
        Assert.Equal(0, dry.Exit);
        Assert.DoesNotContain("whsec_", dry.Stdout, StringComparison.Ordinal);
        var split = dry.Stdout.IndexOf("\n---\n", StringComparison.Ordinal);
        Assert.True(split > 0, dry.Stdout);
        var signature = dry.Stdout[..split].Trim();
        var payload = dry.Stdout[(split + "\n---\n".Length)..];
        Assert.StartsWith("t=", signature, StringComparison.Ordinal);
        Assert.Contains("\"evt_script_1\"", payload, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", payload, StringComparison.Ordinal);

        using var client = factory.CreateApi(null);
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/stripe/webhook")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        request.Headers.TryAddWithoutValidation("Stripe-Signature", signature);
        var response = await client.SendAsync(request);
        var responseText = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, ((int)response.StatusCode) + " " + responseText);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
        var workspace = await db.Workspaces.SingleAsync(item => item.Id == user.WorkspaceId);
        Assert.Equal("cus_script", workspace.StripeCustomerId);
        Assert.Equal("sub_script", workspace.StripeSubscriptionId);
        Assert.Equal(SubscriptionStatuses.None, workspace.SubscriptionStatus);

        foreach (var url in new[]
                 {
                     "http://example.com/api/stripe/webhook",
                     "http://localhost.example.com/hook",
                     "http://user@127.0.0.1/hook",
                     "http://localhost./hook",
                     "https://169.254.169.254/latest",
                     "file:///tmp/hook"
                 })
        {
            var refused = await RunAsync(script, "-Url", url, "-EventType", "checkout.session.completed");
            Assert.Equal(2, refused.Exit);
            Assert.DoesNotContain("whsec_", refused.Stdout, StringComparison.Ordinal);
            Assert.DoesNotContain("whsec_", refused.Stderr, StringComparison.Ordinal);
        }

        Assert.Equal(0, (await RunAsync(script, "-DryRun", "-Url", "http://localhost:8095/hook")).Exit);
        Assert.Equal(0, (await RunAsync(script, "-DryRun", "-Url", "http://[::1]:8095/hook")).Exit);
    }

    private static async Task<(int Exit, string Stdout, string Stderr)> RunAsync(string script, params string[] args)
    {
        var start = new ProcessStartInfo
        {
            FileName = File.Exists("/usr/bin/pwsh") || File.Exists("/usr/local/bin/pwsh") ? "pwsh" : "powershell.exe",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-File");
        start.ArgumentList.Add(script);
        foreach (var arg in args)
            start.ArgumentList.Add(arg);

        using var process = Process.Start(start);
        Assert.NotNull(process);
        var stdout = await process.StandardOutput.ReadToEndAsync();
        var stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, stdout, stderr);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "BudgetApp.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not find BudgetApp.sln.");
    }
}
