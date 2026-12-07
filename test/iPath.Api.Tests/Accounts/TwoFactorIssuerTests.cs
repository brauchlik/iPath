using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;

namespace iPath.Api.Tests.Accounts;

// R34: the authenticator entry carries the environment name, the same text in the label prefix and the issuer parameter, URL-encoded.
public sealed class TwoFactorIssuerTests
{
    private const string Secret = "JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP";

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void NoEnvironmentName_IsExactlyIPath(string? name)
    {
        var issuer = TwoFactorIssuer.From(name);

        issuer.Name.Should().Be("iPath");
        Totp.Uri(issuer.Name, "ada", Secret).Should().Be($"otpauth://totp/iPath:ada?secret={Secret}&issuer=iPath&algorithm=SHA1&digits=6&period=30");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void EnvironmentName_IsInBothPlaces_EncodedAlike()
    {
        var issuer = TwoFactorIssuer.From("cube/demo");

        issuer.Name.Should().Be("iPath (cube/demo)");
        Totp.Uri(issuer.Name, "ada", Secret).Should().Be(
            $"otpauth://totp/iPath%20%28cube%2Fdemo%29:ada?secret={Secret}&issuer=iPath%20%28cube%2Fdemo%29&algorithm=SHA1&digits=6&period=30");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void NameWithSpaceAndSlash_UriParsesBack_ToTheSameIssuerInBothPlaces()
    {
        var issuer = TwoFactorIssuer.From("  My test / site \n");
        var uri = new Uri(Totp.Uri(issuer.Name, "Ada L", Secret));

        issuer.Name.Should().Be("iPath (My test / site)");
        uri.Scheme.Should().Be("otpauth");
        var label = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
        label.Should().Be("iPath (My test / site):Ada L");
        var parameters = uri.Query.TrimStart('?').Split('&').Select(p => p.Split('=')).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
        parameters["issuer"].Should().Be(issuer.Name);
        parameters["secret"].Should().Be(Secret);
        parameters["period"].Should().Be("30");
    }
}
