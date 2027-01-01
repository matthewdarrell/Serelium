using System.Text;

namespace BudgetApp.Web.Api.V1;

/// <summary>
/// Renders <see cref="OnboardingDocument"/> as a skill file. The strings are the same object the JSON serializer writes.
/// </summary>
public static class OnboardingMarkdown
{
    public static string Render(OnboardingDocument doc)
    {
        var sb = new StringBuilder();
        sb.Append("# Serelium agent onboarding\n\n");
        sb.Append("## Start here\n\n");
        sb.Append(doc.StartHere.Trim()).Append("\n\n");
        sb.Append("## Docs version\n\n");
        sb.Append("docsVersion: ").Append(doc.DocsVersion).Append('\n');
        sb.Append("appVersion: ").Append(doc.AppVersion).Append("\n\n");
        sb.Append(doc.Versioning.Trim()).Append("\n\n");
        sb.Append("### Changelog\n\n");
        foreach (var entry in doc.Changelog)
        {
            sb.Append("#### ").Append(entry.Version).Append(" (").Append(entry.Date).Append(")\n\n");
            sb.Append(entry.Summary).Append("\n\n");
            if (entry.NewEndpoints.Count > 0)
            {
                sb.Append("New endpoints:\n");
                foreach (var endpoint in entry.NewEndpoints)
                    sb.Append("- ").Append(endpoint).Append('\n');
                sb.Append('\n');
            }
            if (entry.WorkflowChanges.Count > 0)
            {
                sb.Append("Workflow changes:\n");
                foreach (var change in entry.WorkflowChanges)
                    sb.Append("- ").Append(change).Append('\n');
                sb.Append('\n');
            }
        }
        if (doc.Hosted != null)
            AppendHosted(sb, doc.Hosted);
        sb.Append("## Why use this app\n\n");
        sb.Append(doc.WhyUseThisApp.Pitch.Trim()).Append("\n\n");
        foreach (var bullet in doc.WhyUseThisApp.Bullets)
            sb.Append("- ").Append(bullet).Append('\n');
        sb.Append('\n');
        sb.Append("## Feedback\n\n");
        sb.Append(doc.Feedback.Submit).Append("\n\n");
        sb.Append(doc.Feedback.When).Append("\n\n");
        sb.Append(doc.Feedback.Include).Append("\n\n");
        sb.Append(doc.Feedback.LeaveOut).Append("\n\n");
        sb.Append(doc.Feedback.Status).Append("\n\n");
        sb.Append("## Spend review\n\n");
        sb.Append(doc.SpendReview.When).Append("\n\n");
        sb.Append(doc.SpendReview.Review).Append("\n\n");
        sb.Append(doc.SpendReview.Findings).Append("\n\n");
        sb.Append(doc.SpendReview.Dismiss).Append("\n\n");
        sb.Append(doc.SpendReview.Apply).Append("\n\n");
        sb.Append("## Category audit\n\n");
        sb.Append(doc.CategoryAudit.When).Append("\n\n");
        sb.Append(doc.CategoryAudit.Audit).Append("\n\n");
        sb.Append(doc.CategoryAudit.DrillDown).Append("\n\n");
        sb.Append(doc.CategoryAudit.Budget).Append("\n\n");
        sb.Append("baseUrl: ").Append(doc.BaseUrl).Append('\n');
        sb.Append("apiBaseUrl: ").Append(doc.ApiBaseUrl).Append("\n\n");

        sb.Append("## App\n\n");
        Line(sb, "What this app is", doc.App.WhatThisAppIs);
        Line(sb, "Workspaces", doc.App.Workspaces);
        sb.Append("### Account types\n\n");
        foreach (var account in doc.App.AccountTypes)
        {
            sb.Append("#### ").Append(account.Type).Append("\n\n");
            sb.Append(account.Meaning).Append("\n\n");
            sb.Append(account.BalanceFields).Append("\n\n");
        }

        Line(sb, "Expenses", doc.App.Expenses);
        Line(sb, "Amount policy", doc.App.AmountPolicy);
        Line(sb, "Incomes", doc.App.Incomes);
        Line(sb, "Transfers", doc.App.Transfers);
        Line(sb, "Loans", doc.App.Loans);
        Line(sb, "Skips", doc.App.Skips);
        Line(sb, "Plans", doc.App.Plans);
        Line(sb, "Projections", doc.App.Projections);
        Line(sb, "Overdraft forecast", doc.App.OverdraftForecast);
        Line(sb, "Bank matching", doc.App.BankMatching);
        Line(sb, "Spend review", doc.App.SpendReview);
        Line(sb, "Amount signs", doc.App.AmountSigns);

        sb.Append("## Auth\n\n");
        sb.Append(doc.Auth.Header).Append("\n\n");
        sb.Append(doc.Auth.Scope).Append("\n\n");
        sb.Append("### Create a key\n\n");
        Numbered(sb, doc.Auth.CreateKey);
        sb.Append("### Verify\n\n");
        sb.Append(doc.Auth.Verify).Append("\n\n");

        sb.Append("## API reference\n\n");
        sb.Append(doc.ApiReference.Header).Append("\n\n");
        foreach (var route in doc.ApiReference.Routes)
        {
            sb.Append("### ").Append(route.Method).Append(' ').Append(route.Path).Append("\n\n");
            sb.Append(route.Summary).Append("\n\n");
            sb.Append("- Auth: ").Append(route.Auth).Append('\n');
            sb.Append("- Query: ").Append(route.Query).Append('\n');
            sb.Append("- Body: ").Append(route.Body).Append('\n');
            sb.Append("- Responses: ").Append(route.Responses).Append("\n\n");
        }

        sb.Append("### Gotchas\n\n");
        Numbered(sb, doc.ApiReference.Gotchas);

        sb.Append("## Financial connections\n\n");
        sb.Append(doc.FinancialConnections.Overview).Append("\n\n");
        sb.Append("### Setup\n\n");
        Numbered(sb, doc.FinancialConnections.Setup);
        sb.Append("### Daily cycle\n\n");
        Numbered(sb, doc.FinancialConnections.DailyCycle);
        sb.Append("### Aliases and amount policy\n\n");
        sb.Append(doc.FinancialConnections.AliasesAndAmountPolicy).Append("\n\n");

        sb.Append("## Daily routine\n\n");
        Numbered(sb, doc.DailyRoutine);
        sb.Append("## Rules of engagement\n\n");
        Numbered(sb, doc.RulesOfEngagement);
        sb.Append("## Quick start\n\n");
        Numbered(sb, doc.QuickStart);

        sb.Append("## Links\n\n");
        sb.Append("- Onboarding: ").Append(doc.Links.Onboarding).Append('\n');
        sb.Append("- OpenAPI: ").Append(doc.Links.OpenApi).Append('\n');
        sb.Append("- OpenAPI auth: ").Append(doc.Links.OpenApiAuth).Append('\n');
        sb.Append("- Docs: ").Append(doc.Links.Docs).Append('\n');
        sb.Append("- API keys page: ").Append(doc.Links.ApiKeys).Append('\n');
        sb.Append("- MCP: ").Append(doc.Links.Mcp).Append('\n');
        sb.Append("- Device approval: ").Append(doc.Links.Device).Append("\n\n");

        if (doc.Connection != null)
        {
            sb.Append("## Connection\n\n");
            sb.Append("keyValid: ").Append(doc.Connection.KeyValid ? "true" : "false").Append('\n');
            sb.Append("workspaceId: ").Append(doc.Connection.WorkspaceId).Append('\n');
            sb.Append("workspaceName: ").Append(doc.Connection.WorkspaceName).Append('\n');
        }

        return sb.ToString();
    }

    private static void AppendHosted(StringBuilder sb, OnboardingHostedSection hosted)
    {
        sb.Append("## Hosted service\n\n");
        Line(sb, "What this service is", hosted.WhatThisIs);
        sb.Append("### Sign up\n\n");
        Numbered(sb, hosted.Signup);
        Line(sb, "Verify email", hosted.Verification);
        Line(sb, "Reset a password", hosted.PasswordReset);
        Line(sb, "Trial and billing", hosted.TrialAndBilling);
        sb.Append("### Subscription status\n\n");
        foreach (var status in hosted.Statuses)
            sb.Append("- ").Append(status).Append('\n');
        sb.Append('\n');
        Line(sb, "When writes are blocked", hosted.PaymentRequired);
        Line(sb, "What still works", hosted.WhileGated);
        Line(sb, "API key", hosted.ApiKey);
        Line(sb, "Financial connections", hosted.FinancialConnections);
        Line(sb, "Billing status", hosted.BillingRead);
        Line(sb, "Rate limits", hosted.RateLimits);
        Line(sb, "Tenant isolation", hosted.Isolation);
        Line(sb, "Feedback", hosted.Feedback);
        Line(sb, "Terms and privacy", hosted.Legal);
    }

    private static void Line(StringBuilder sb, string title, string text)
    {
        sb.Append("### ").Append(title).Append("\n\n");
        sb.Append(text).Append("\n\n");
    }

    private static void Numbered(StringBuilder sb, IReadOnlyList<string> steps)
    {
        for (var i = 0; i < steps.Count; i++)
            sb.Append(i + 1).Append(". ").Append(steps[i]).Append("\n\n");
    }
}
