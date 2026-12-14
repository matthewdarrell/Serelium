namespace BudgetApp.Core.Entities;

/// <summary>
/// Per-user credential for the JSON API. The plaintext is never stored — only a
/// SHA-256 hash — and it is shown once, when the key is created.
/// Not workspace-scoped: authentication looks the key up before a workspace is
/// selected, then acts as the owning user (who belongs to one workspace).
/// </summary>
public class ApiKey
{
    public int Id { get; set; }

    /// <summary>ASP.NET Identity user id.</summary>
    public string UserId { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>Leading characters of the secret, safe to display. Not sufficient to authenticate.</summary>
    public string KeyPrefix { get; set; } = string.Empty;

    /// <summary>Uppercase hex SHA-256 of the full plaintext key.</summary>
    public string KeyHash { get; set; } = string.Empty;

    public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
    public DateTime? LastUsedAt { get; set; }
    public DateTime? RevokedAt { get; set; }

    public bool IsRevoked => RevokedAt != null;
}
