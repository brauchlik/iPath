using iPath.Domain.Accounts;

namespace iPath.Domain.Tests.Accounts;

// ADMIN2FA1: the algorithm is the one every authenticator app implements, so it is pinned to RFC 6238's SHA-1 test vectors (Appendix B, the secret is the
// ASCII string 12345678901234567890; the RFC lists 8 digits, these are their last 6).
public sealed class TotpTests
{
    private const string RfcSecret = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ"; // gitleaks:allow (public RFC 6238 test vector)

    [Theory(Timeout = 60_000)]
    [InlineData(59L, "287082")]
    [InlineData(1111111109L, "081804")]
    [InlineData(1234567890L, "005924")]
    [InlineData(2000000000L, "279037")]
    public void CodeOf_Rfc6238Vectors_Match(long unixSeconds, string expected) =>
        Totp.CodeOf(RfcSecret, Totp.StepOf(DateTimeOffset.FromUnixTimeSeconds(unixSeconds))).Should().Be(expected);

    [Fact(Timeout = 60_000)]
    public void Match_NeighbouringStepsPass_FarOnesAndUsedOnesDoNot()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1234567890);
        var step = Totp.StepOf(now);

        Totp.Match(RfcSecret, Totp.CodeOf(RfcSecret, step), now, 0).Should().Be(step);
        Totp.Match(RfcSecret, Totp.CodeOf(RfcSecret, step - 1), now, 0).Should().Be(step - 1);
        Totp.Match(RfcSecret, Totp.CodeOf(RfcSecret, step + 1), now, 0).Should().Be(step + 1);
        Totp.Match(RfcSecret, Totp.CodeOf(RfcSecret, step + 2), now, 0).Should().BeNull();
        Totp.Match(RfcSecret, Totp.CodeOf(RfcSecret, step - 2), now, 0).Should().BeNull();
        Totp.Match(RfcSecret, Totp.CodeOf(RfcSecret, step), now, step).Should().BeNull("a step already used is refused");
        Totp.Match(RfcSecret, "12345", now, 0).Should().BeNull();
        Totp.Match(RfcSecret, "abcdef", now, 0).Should().BeNull();
    }

    [Fact(Timeout = 60_000)]
    public void NewSecret_IsBase32OfTwentyBytes_AndTheUriCarriesIssuerAndSecret()
    {
        var secret = Totp.NewSecret();

        secret.Should().MatchRegex("^[A-Z2-7]{32}$");
        Totp.Uri("iPath", "Ada L", secret).Should().Be($"otpauth://totp/iPath:Ada%20L?secret={secret}&issuer=iPath&algorithm=SHA1&digits=6&period=30");
    }
}
