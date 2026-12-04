using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using iPath.Api.Security;
using iPath.Application.Accounts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace iPath.Api.Tests.Infrastructure;

// The person a test signs in as, sent along with the challenge request.
public sealed record FakeExternalIdentity(string Subject, string? Email, bool EmailVerified, string? GivenName = "Grace", string? FamilyName = "Hopper")
{
    public const string Header = "X-Test-External-Identity";

    // provider: the scheme the test challenges, which the subject (the provider key) names.
    public static FakeExternalIdentity For(string email, bool verified = true, string provider = LoginProviders.Google) =>
        new($"{provider.ToLowerInvariant()}-{Guid.NewGuid():N}", email, verified);

    public string ToHeader() => JsonSerializer.Serialize(this);
}

// Registered under the external scheme names (Google, Oidc) in the test hosts, in place of the providers' handlers.
// A challenge does at once what a provider's handler does at the end of the real round trip: it signs the person into
// Identity's external cookie, with the claims the handler would give (sub as the name identifier, the standard types
// for email and the names, email_verified under its own name), and redirects to the callback the challenge named.
public sealed class FakeExternalHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        var person = JsonSerializer.Deserialize<FakeExternalIdentity>(Request.Headers[FakeExternalIdentity.Header].ToString())
            ?? throw new InvalidOperationException($"An external challenge in a test needs the {FakeExternalIdentity.Header} header.");
        var identity = new ClaimsIdentity(Scheme.Name);
        identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, person.Subject));
        AddIfPresent(identity, ClaimTypes.Email, person.Email);
        AddIfPresent(identity, ClaimTypes.GivenName, person.GivenName);
        AddIfPresent(identity, ClaimTypes.Surname, person.FamilyName);
        identity.AddClaim(new Claim(ExternalClaims.EmailVerified, JsonSerializer.SerializeToElement(person.EmailVerified).ToString()));

        await Context.SignInAsync(IdentityConstants.ExternalScheme, new ClaimsPrincipal(identity), properties);
        Response.Redirect(properties.RedirectUri!);
    }

    private static void AddIfPresent(ClaimsIdentity identity, string type, string? value)
    {
        if (value is not null)
        {
            identity.AddClaim(new Claim(type, value));
        }
    }
}
