namespace iPath.Application.Accounts;

// The global roles. Admin, Developer and QuestionnaireAdmin are independent: none implies another. Community roles are not
// Identity roles. QROLE1: QuestionnaireAdmin maintains the questionnaires (Permission.ManageQuestionnaires) and nothing else.
public static class Roles
{
    public const string User = "User";
    public const string Admin = "Admin";
    public const string Developer = "Developer";
    public const string QuestionnaireAdmin = "QuestionnaireAdmin";
}

// How an account was registered, as the audit entry names it. Google registrations name the provider.
public static class RegistrationMethods
{
    public const string EmailAndPassword = "Password";
}

public static class LoginProviders
{
    public const string Google = "Google";

    // The generic OpenID Connect provider (scheme name and the UserLogins.LoginProvider value).
    public const string Oidc = "Oidc";

    // An imported account's reference to its legacy user id (the provider key), kept forever. Never a way to sign in:
    // no authentication scheme has this name, and an external sign-in naming it is refused.
    public const string Legacy = "iPath.Legacy";
    public const string LegacyDisplayName = "iPath (legacy)";
}

// How the owner of an imported account took it over, as the audit entry names it. Google takes over as "Google".
public static class TakeoverMethods
{
    public const string LegacyPassword = "LegacyPassword";
    public const string ReplacedLegacyPassword = "ReplacedLegacyPassword";
    public const string PasswordReset = "PasswordReset";
    public const string AdminSet = "AdminSet";
}
