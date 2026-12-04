using System.Globalization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;

namespace iPath.Infrastructure.Identity;

// The password rules, from "Identity:Password" over today's defaults. Every rule is configurable in any environment; the
// host warns about those weaker than the defaults and refuses a length below MinimumLength outside development
// (PasswordRuleFloor in the host).
public static class PasswordRuleSettings
{
    public const string Section = "Identity:Password";

    public const int MinimumLength = 8;

    public static PasswordOptions Defaults() => new()
    {
        RequiredLength = 10,
        RequiredUniqueChars = 1,
        RequireDigit = true,
        RequireLowercase = true,
        RequireUppercase = true,
        RequireNonAlphanumeric = true,
    };

    public static PasswordOptions Read(IConfiguration configuration)
    {
        var options = Defaults();
        configuration.GetSection(Section).Bind(options, o => o.ErrorOnUnknownConfiguration = true);
        return options;
    }

    // The names of the settings in which the options are weaker than the defaults.
    public static IReadOnlyList<string> WeakerThanDefaults(PasswordOptions options) =>
        [.. WeakerSettings(options).Select(w => w.Name)];

    // The weaker settings with their configured values ("RequiredLength=8"): rule names and numbers only.
    public static IReadOnlyList<string> DescribeWeaker(PasswordOptions options) =>
        [.. WeakerSettings(options).Select(w => $"{w.Name}={w.Value}")];

    private static List<(string Name, string Value)> WeakerSettings(PasswordOptions options)
    {
        var defaults = Defaults();
        var weaker = new List<(string Name, string Value)>();
        if (options.RequiredLength < defaults.RequiredLength)
        {
            weaker.Add((nameof(PasswordOptions.RequiredLength), options.RequiredLength.ToString(CultureInfo.InvariantCulture)));
        }

        if (options.RequiredUniqueChars < defaults.RequiredUniqueChars)
        {
            weaker.Add((nameof(PasswordOptions.RequiredUniqueChars), options.RequiredUniqueChars.ToString(CultureInfo.InvariantCulture)));
        }

        void Flag(bool value, bool required, string name)
        {
            if (required && !value)
            {
                weaker.Add((name, "false"));
            }
        }

        Flag(options.RequireDigit, defaults.RequireDigit, nameof(PasswordOptions.RequireDigit));
        Flag(options.RequireLowercase, defaults.RequireLowercase, nameof(PasswordOptions.RequireLowercase));
        Flag(options.RequireUppercase, defaults.RequireUppercase, nameof(PasswordOptions.RequireUppercase));
        Flag(options.RequireNonAlphanumeric, defaults.RequireNonAlphanumeric, nameof(PasswordOptions.RequireNonAlphanumeric));
        return weaker;
    }
}
