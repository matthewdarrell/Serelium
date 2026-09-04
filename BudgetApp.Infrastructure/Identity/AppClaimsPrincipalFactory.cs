using System.Security.Claims;
using BudgetApp.Infrastructure.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace BudgetApp.Infrastructure.Identity;

public class AppClaimsPrincipalFactory : UserClaimsPrincipalFactory<ApplicationUser, IdentityRole>
{
    private readonly BudgetDbContext _db;

    public AppClaimsPrincipalFactory(
        UserManager<ApplicationUser> userManager,
        RoleManager<IdentityRole> roleManager,
        IOptions<IdentityOptions> optionsAccessor,
        BudgetDbContext db)
        : base(userManager, roleManager, optionsAccessor)
    {
        _db = db;
    }

    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(ApplicationUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        identity.AddClaim(new Claim(WorkspaceClaimTypes.WorkspaceId, user.WorkspaceId.ToString()));
        if (user.IsSystemAdmin)
            identity.AddClaim(new Claim(WorkspaceClaimTypes.IsSystemAdmin, "true"));

        var workspace = await _db.Workspaces.FindAsync(user.WorkspaceId);
        if (workspace?.OwnerUserId == user.Id)
            identity.AddClaim(new Claim(WorkspaceClaimTypes.IsWorkspaceOwner, "true"));

        return identity;
    }
}
