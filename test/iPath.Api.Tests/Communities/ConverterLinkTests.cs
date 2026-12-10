using iPath.Api.Tests.Infrastructure;
using iPath.Application.Communities;

namespace iPath.Api.Tests.Communities;

// CONVURL1/CONVURL2: the Slide Converter's download page is the project's own page unless configured; "none"/"null" or anything that is not a plain absolute http(s) address switches it off.
public sealed class ConverterLinkTests
{
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("none")]
    [InlineData(" None ")]
    [InlineData("NULL")]
    [InlineData("docs.example.org")]
    [InlineData("/slide-converter.html")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ftp://docs.example.org/")]
    [InlineData("https://")]
    [InlineData("https://docs.example.org/a b")]
    [InlineData("https://docs.example.org/\nx")]
    public void SwitchedOffOrInvalid_IsNull(string? value) => ConverterLink.Resolve(value).Should().BeNull();

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NotSet_IsTheDefaultPage(string? value) => ConverterLink.Resolve(value).Should().Be(ConverterLink.Default);

    [Fact(Timeout = TestTimeouts.Flow)]
    public void TooLong_IsNull() => ConverterLink.Resolve("https://docs.example.org/" + new string('a', ConverterLink.MaxLength)).Should().BeNull();

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("https://docs.example.org/slide-converter.html", "https://docs.example.org/slide-converter.html")]
    [InlineData("  https://docs.example.org/slide-converter.html#download  ", "https://docs.example.org/slide-converter.html#download")]
    [InlineData("http://localhost:8080/", "http://localhost:8080/")]
    public void ValidAddress_IsKeptTrimmed(string value, string expected) => ConverterLink.Resolve(value).Should().Be(expected);

    // SCHEME1: the browser button is on unless the installation switches it off.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("on", true)]
    [InlineData("off", false)]
    [InlineData(" None ", false)]
    [InlineData("FALSE", false)]
    [InlineData("0", false)]
    public void OpenEnabled_OnUnlessSwitchedOff(string? value, bool expected) => ConverterLink.OpenEnabled(value).Should().Be(expected);
}
