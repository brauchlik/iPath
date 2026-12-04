using iPath.Api.Admin;
using iPath.Infrastructure.Identity;

namespace iPath.Api.Security;

// The password rules are configurable everywhere; the one hard floor is a minimum length of 8. Below that the host does
// not start, except on a developer's own machine behind two independent guards (as seed-dev): the Development
// environment and a loopback App:PublicBaseUrl.
public static class PasswordRuleFloor
{
    public static void Enforce(IHostEnvironment environment, IConfiguration configuration)
    {
        var options = PasswordRuleSettings.Read(configuration);
        if (options.RequiredLength >= PasswordRuleSettings.MinimumLength
            || (environment.IsDevelopment() && SeedDevCommand.IsLoopback(configuration[IdentitySetup.PublicBaseUrlKey])))
        {
            return;
        }

        throw new InvalidOperationException(
            $"'{PasswordRuleSettings.Section}:{nameof(options.RequiredLength)}' is {options.RequiredLength}, below the minimum of {PasswordRuleSettings.MinimumLength}. "
            + $"A shorter minimum is allowed only in the Development environment with a loopback '{IdentitySetup.PublicBaseUrlKey}'.");
    }

    public static void WarnIfRelaxed(ILogger logger, IConfiguration configuration)
    {
        var weaker = PasswordRuleSettings.DescribeWeaker(PasswordRuleSettings.Read(configuration));
        if (weaker.Count > 0)
        {
            logger.LogWarning("Password rules are weaker than the defaults: {RelaxedRules}", string.Join(", ", weaker));
        }
    }
}
