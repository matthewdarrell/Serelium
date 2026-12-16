using BudgetApp.Core.Configuration;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace BudgetApp.Infrastructure.Identity;

/// <summary>
/// When SaaS mode is on, two users cannot share an email. A blank email stays
/// allowed so the bootstrap admin, who has no email, can still be created.
/// </summary>
public class SaasUniqueEmailValidator : IUserValidator<ApplicationUser>
{
    private readonly IOptions<SaasOptions> _options;

    public SaasUniqueEmailValidator(IOptions<SaasOptions> options)
    {
        _options = options;
    }

    public async Task<IdentityResult> ValidateAsync(UserManager<ApplicationUser> manager, ApplicationUser user)
    {
        if (!_options.Value.Enabled || string.IsNullOrWhiteSpace(user.Email))
            return IdentityResult.Success;

        var existing = await manager.FindByEmailAsync(user.Email);
        if (existing != null && !string.Equals(existing.Id, user.Id, StringComparison.Ordinal))
            return IdentityResult.Failed(manager.ErrorDescriber.DuplicateEmail(user.Email));

        return IdentityResult.Success;
    }
}
