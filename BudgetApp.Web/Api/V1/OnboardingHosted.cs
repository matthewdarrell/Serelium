using BudgetApp.Core.Configuration;

namespace BudgetApp.Web.Api.V1;

/// <summary>
/// Present only when <c>Saas:Enabled</c> is true. The personal onboarding document leaves this null,
/// and the JSON writer omits nulls, so the flag-off body does not grow.
/// </summary>
public sealed class OnboardingHostedSection
{
    public string WhatThisIs { get; init; } = "";
    public IReadOnlyList<string> Signup { get; init; } = [];
    public string Verification { get; init; } = "";
    public string PasswordReset { get; init; } = "";
    public string TrialAndBilling { get; init; } = "";
    public IReadOnlyList<string> Statuses { get; init; } = [];
    public string PaymentRequired { get; init; } = "";
    public string WhileGated { get; init; } = "";
    public string ApiKey { get; init; } = "";
    public string FinancialConnections { get; init; } = "";
    public string BillingRead { get; init; } = "";
    public string RateLimits { get; init; } = "";
    public string Isolation { get; init; } = "";
    public string Feedback { get; init; } = "";
    public string Legal { get; init; } = "";
}

public static class OnboardingHosted
{
    public static OnboardingHostedSection Create(string baseUrl, SaasOptions saas)
    {
        var api = baseUrl + "/api/v1";
        var limits = saas.RateLimits ?? new SaasRateLimitOptions();
        var trialDays = saas.TrialDays > 0 ? saas.TrialDays : 14;
        var graceDays = saas.GraceDays > 0 ? saas.GraceDays : 7;
        var invite = saas.InviteRequired
            ? " They also enter the invite code they were given. Signup without that code is refused."
            : "";
        var verifyLine = saas.AutoVerifySignup
            ? "The page says the account was created and they can sign in. Email verification is not required on this host."
            : "The page always says \"Check your email to verify your account.\" A duplicate email gets the same sentence. Do not treat that sentence as proof the address was new.";
        var verification = saas.AutoVerifySignup
            ? "This host does not require the human to open a verification email. After signup they sign in at " + baseUrl + "/login with the same email and password."
            : "The human opens the link in that email. It lands on " + baseUrl + "/verify-email. A successful page says the email is verified and they can sign in at " + baseUrl + "/login with the same email and password. An unconfirmed account cannot sign in. A bad or used link fails, and the page can resend the message. You cannot verify the address for them.";
        var billing = saas.FreeBilling
            ? "This host uses complimentary access. Signup does not ask for a card. Writes stay on. The Billing page says access is complimentary and does not start checkout."
            : "A new workspace starts trialing for " + trialDays + " days on the household plan. Signup does not call Stripe and does not ask for a card. The owner starts Checkout and the Customer Portal only while signed in at " + baseUrl + "/billing. Checkout is a subscription. If the remaining trial is at least 48 hours, Checkout continues that trial. A shorter remainder is billed immediately. The Customer Portal is where the owner changes the card or cancels. Card numbers never reach this app. You never call Stripe, and you never ask the human to paste a card into chat. The price is configured by the operator. This document does not quote an amount.";
        return new OnboardingHostedSection
        {
            WhatThisIs = saas.FreeBilling
                ? "This is the hosted Serelium service. A person signs up on the web, gets their own workspace, and uses it with their AI assistant. You guide them. You do not create the account, and you do not take a card."
                : "This is the hosted Serelium service. A person signs up on the web, gets their own workspace, and can pay for it. You guide them. You do not create the account, you do not take a card, and you do not call Stripe.",
            Signup =
            [
                "Preferred: the assistant starts POST " + api + "/oauth/device. The human opens the verification URL, creates the account with their own password, and approves. The assistant polls for the key. The human can also open " + baseUrl + "/signup in a browser.",
                "They enter an email and a password. The password needs at least 8 characters, an uppercase letter, a lowercase letter, and a digit." + invite,
                verifyLine,
                "They are not signed in yet."
            ],
            Verification = verification,
            PasswordReset = "The human opens " + baseUrl + "/forgot-password and submits the email. The page always says to check email, whether or not that address exists. The message contains a one-day link to " + baseUrl + "/reset-password. After they set a new password they sign in at " + baseUrl + "/login. You cannot reset the password through the API.",
            TrialAndBilling = billing,
            Statuses =
            [
                "none: writes are off. Signup sets trialing before the owner uses the workspace.",
                "trialing: writes are on while now is before trialEndsAt.",
                "active: writes are on.",
                "past_due: writes stay on while now is before graceUntil. The first time the subscription goes past_due, grace lasts " + graceDays + " days. Returning to active clears it.",
                "canceled: writes stay on while now is before currentPeriodEnd. If that date is missing, writes are off.",
                "unpaid: writes are off.",
                "incomplete: writes stay on only while the local trial is still in the future. Otherwise writes are off."
            ],
            PaymentRequired = "When writes are blocked, a mutating /api/v1 call returns 402 application/problem+json. title is \"Payment required\". detail is \"This workspace is read-only until billing is active.\" status is 402. GET, HEAD, and OPTIONS stay available. POST " + api + "/feedback stays available until its own caps. Tell the human to open " + baseUrl + "/billing. Do not retry the write in a loop.",
            WhileGated = "While gated the human can still sign in, read the UI, and call GET on /api/v1. They can export the Dashboard JSON from the web UI. There is no export route on /api/v1. They can revoke an API key on " + baseUrl + "/api-keys. They cannot create a key while gated. They can change their password, sign out, and open Checkout or the Customer Portal. They can POST " + api + "/feedback. Import, balance edits, and other changes are refused. Another workspace's id is still 404, not 402. An API key is never a system admin, so it does not bypass the gate.",
            ApiKey = "Preferred: start POST " + api + "/oauth/device and poll POST " + api + "/oauth/token. The approved key is Agent-scoped, starts with bgt_, and should be stored as BUDGET_API_KEY. The human can also create a key at " + baseUrl + "/api-keys. POST " + api + "/api-keys and DELETE " + api + "/api-keys/{id} always return 403. Send the key as X-API-Key or Authorization: Bearer. Call GET " + api + "/me to confirm the key. A usable key returns 200 with workspaceId, keyScope, and on this hosted service also subscriptionStatus and writesAllowed. An Agent key cannot call GET " + api + "/billing.",
            FinancialConnections = "Prompt the human to sign in to and connect their financial accounts inside your AI assistant's financial connector, such as Plaid. Do not ask them to link a bank inside this app. If you have no bank connector, the human can enter balances in Serelium or share a statement so you can update balances. After they connect, map provider accounts to app accounts and keep that mapping current. If you start seeing recurring or repeated payments to a credit card that is not tracked or connected yet, tell them to add it: connect it in the financial connector and add it here. Coach a regularly used card paid by statement onto a CreditCard with a dynamic auto-payment (useDynamicAmount true, dynamicAmountType StatementBalance or CurrentBalance). If a card is carrying a large balance on minimum payments, coach them to stop putting new charges on it and pay it down faster with a larger fixed transfer into the card, or as a Loan if they will stop using it as a card. Confirm before creating the account, transfer, or loan. The Financial connections section has the full setup and daily cycle.",
            BillingRead = "GET " + api + "/billing requires the key. It returns status, trialEndsAt, graceUntil, plan, writesAllowed, and manageUrl. manageUrl is " + baseUrl + "/billing for the owner. Read it before you change data. 401 without a key. This route is read-only. It does not start Checkout.",
            RateLimits = "Auth pages (signup, login, verify, resend, forgot, reset): " + limits.AuthPermitLimit + " requests per " + limits.AuthWindowMinutes + " minutes per IP, and " + limits.AuthEmailPermitLimit + " per " + limits.AuthEmailWindowMinutes + " minutes per email on signup, resend, and reset. The API allows " + limits.ApiPermitLimit + " requests per " + limits.ApiWindowMinutes + " minutes per key. Over the limit is 429. The API body is ProblemDetails with title \"Too many requests\" and detail \"Rate limit exceeded. Try again later.\" Auth pages use the same status and a plain-text body \"Too many requests. Try again later.\" Both send Retry-After, a number of seconds. Wait at least that long. GET " + api + "/docs and GET " + api + "/onboarding are not rate limited. Feedback has its own caps, described in Feedback.",
            Isolation = "Each signup creates a new workspace and makes that person the owner. A key sees only that workspace. Accounts, expenses, incomes, transfers, plans, categories, feedback, and the key list from another workspace look missing and return 404. You cannot pick a workspace id at signup. This document never includes tenant names, workspace counts, emails, API keys, or Stripe customer or subscription ids. A valid key may add connection with keyValid, workspaceId, and workspaceName only. An invalid key is ignored: still 200, no connection, and not 401.",
            Feedback = "Always submit a feedback message with POST " + api + "/feedback whenever something goes wrong or you find a bug, as the Feedback section describes. Use type Bug and source Agent for errors and bugs you found. source is User when the human raised it. Status is changed only on the admin page. The API cannot set it.",
            Legal = "The human should read " + baseUrl + "/terms and " + baseUrl + "/privacy before relying on them. Both pages are marked DRAFT and are placeholder text for the operator's review. They are not finished legal terms. Do not summarize them as if they were final."
        };
    }
}
