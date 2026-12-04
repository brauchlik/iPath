using iPath.Application.Accounts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace iPath.Api.Security;

// Every cookie revalidation (SecurityStampValidator, every ValidationInterval) also applies the account's sign-in rule,
// so a ban or a disabled account ends existing sessions within the interval even when the security stamp is unchanged.
public sealed class IPathSignInManager(
    UserManager<User> userManager,
    IHttpContextAccessor contextAccessor,
    IUserClaimsPrincipalFactory<User> claimsFactory,
    IOptions<IdentityOptions> optionsAccessor,
    ILogger<SignInManager<User>> logger,
    IAuthenticationSchemeProvider schemes,
    IUserConfirmation<User> confirmation)
    : SignInManager<User>(userManager, contextAccessor, claimsFactory, optionsAccessor, logger, schemes, confirmation)
{
    public override async Task<bool> ValidateSecurityStampAsync(User? user, string? securityStamp) =>
        await base.ValidateSecurityStampAsync(user, securityStamp) && user!.SignInRefusal() is null;
}
