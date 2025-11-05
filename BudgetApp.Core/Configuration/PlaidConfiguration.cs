namespace BudgetApp.Core.Configuration;

public class PlaidConfiguration
{
    public string ClientId { get; set; } = string.Empty;
    public string Secret { get; set; } = string.Empty;
    public string Environment { get; set; } = "sandbox"; // sandbox, development, or production
    public string[] EnabledProducts { get; set; } = { "auth", "transactions", "investments", "liabilities" };
    public string WebhookUrl { get; set; } = string.Empty; // Optional: for real-time updates
}
