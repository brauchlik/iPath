using iPath.Api.Tests.Infrastructure;
using iPath.Application.Communities;

namespace iPath.Api.Tests.Communities;

// MANLINK1: the manual's address from the configuration is used only when it is a plain absolute http(s) address; anything else means no link.
public sealed class ManualLinkTests
{
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("docs.example.org")]
    [InlineData("/manual/")]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/html,<b>x</b>")]
    [InlineData("ftp://docs.example.org/")]
    [InlineData("https://")]
    [InlineData("https://docs.example.org/a b")]
    [InlineData("https://docs.example.org/\nx")]
    public void NotAnAbsoluteWebAddress_IsNull(string? value) => ManualLink.From(value).Should().BeNull();

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("https://docs.example.org", "https://docs.example.org")]
    [InlineData("  https://docs.example.org/manual/  ", "https://docs.example.org/manual/")]
    [InlineData("http://localhost:8080/", "http://localhost:8080/")]
    public void WebAddress_IsKeptTrimmed(string value, string expected) => ManualLink.From(value).Should().Be(expected);

    [Fact(Timeout = TestTimeouts.Flow)]
    public void TooLong_IsNull() => ManualLink.From("https://docs.example.org/" + new string('a', ManualLink.MaxLength)).Should().BeNull();

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Resolve_NotSetOrBlank_IsTheProjectsManual(string? value) => ManualLink.Resolve(value).Should().Be(ManualLink.Default);

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("none")]
    [InlineData("None")]
    [InlineData(" NULL ")]
    public void Resolve_NoneOrNull_SwitchesTheLinkOff(string value) => ManualLink.Resolve(value).Should().BeNull();

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Resolve_OwnAddress_IsUsed_AnInvalidOneMeansNoLink()
    {
        ManualLink.Resolve("https://manual.example.org/").Should().Be("https://manual.example.org/");
        ManualLink.Resolve("manual.example.org").Should().BeNull();
        ManualLink.Resolve("javascript:alert(1)").Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Default_IsAValidAddress() => ManualLink.From(ManualLink.Default).Should().Be(ManualLink.Default);
}
