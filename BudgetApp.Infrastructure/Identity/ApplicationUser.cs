using Microsoft.AspNetCore.Identity;

namespace BudgetApp.Infrastructure.Identity;

public class ApplicationUser : IdentityUser
{
    public int WorkspaceId { get; set; }
    public bool IsSystemAdmin { get; set; }
}
