namespace iPath.Api.Security;

// ADMIN2FA1: marks a route that runs a sensitive admin function. The handler asks the one shared guard (IAdminStepUp) first; this mark is what the
// endpoint table test lists (test/iPath.Api.Tests/Conventions/SensitiveAdminEndpoints.txt) and walks: every marked route must answer
// 403 Admin.TwoFactorStepUpRequired to an admin whose session has not shown a code, and none may be reachable with a device or API token.
// Settings and roles: the guard runs only for the changes that are sensitive (a grant of Admin, a setting that weakens a guard).
public sealed record SensitiveAdminFunction(string Name);

public static class SensitiveAdminFunctionExtensions
{
    public static TBuilder SensitiveAdminFunction<TBuilder>(this TBuilder builder, string name)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new SensitiveAdminFunction(name));
}
