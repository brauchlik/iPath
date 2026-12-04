using iPath.Application.Abstractions;
using Microsoft.AspNetCore.Identity;

namespace iPath.Application.Accounts;

// One rule of the configured Identity password options, as the UI lists and checks them: "length" and "uniqueChars"
// carry their minimum; "upper", "lower", "digit" (ASCII) and "symbol" (anything else) need one such character.
public sealed record PasswordRuleDto(string Rule, int? Min = null);

public static class PasswordRuleSet
{
    public static IReadOnlyList<PasswordRuleDto> From(PasswordOptions options)
    {
        var rules = new List<PasswordRuleDto> { new("length", options.RequiredLength) };
        if (options.RequireUppercase)
        {
            rules.Add(new("upper"));
        }

        if (options.RequireLowercase)
        {
            rules.Add(new("lower"));
        }

        if (options.RequireDigit)
        {
            rules.Add(new("digit"));
        }

        if (options.RequireNonAlphanumeric)
        {
            rules.Add(new("symbol"));
        }

        if (options.RequiredUniqueChars > 1)
        {
            rules.Add(new("uniqueChars", options.RequiredUniqueChars));
        }

        return rules;
    }
}

// Anonymous: the rules a new password must meet, for the register, legacy and reset pages. The server stays the judge.
public sealed record GetPasswordRules : IQuery<IReadOnlyList<PasswordRuleDto>>;

public static class GetPasswordRulesHandler
{
    public static IReadOnlyList<PasswordRuleDto> Handle(GetPasswordRules query, UserManager<User> users) =>
        PasswordRuleSet.From(users.Options.Password);
}
