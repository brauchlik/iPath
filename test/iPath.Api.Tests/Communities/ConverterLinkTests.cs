using iPath.Api.Tests.Infrastructure;
using iPath.Application.Communities;

namespace iPath.Api.Tests.Communities;

// CONVURL1: the Slide Converter's download page is offered only when the configuration holds a plain absolute http(s) address; anything else means "not configured".
public sealed class ConverterLinkTests
{
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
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
    public void NotConfigured_IsNull(string? value) => ConverterLink.Resolve(value).Should().BeNull();

    [Fact(Timeout = TestTimeouts.Flow)]
    public void TooLong_IsNull() => ConverterLink.Resolve("https://docs.example.org/" + new string('a', ConverterLink.MaxLength)).Should().BeNull();

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("https://docs.example.org/slide-converter.html", "https://docs.example.org/slide-converter.html")]
    [InlineData("  https://docs.example.org/slide-converter.html#download  ", "https://docs.example.org/slide-converter.html#download")]
    [InlineData("http://localhost:8080/", "http://localhost:8080/")]
    public void ValidAddress_IsKeptTrimmed(string value, string expected) => ConverterLink.Resolve(value).Should().Be(expected);
}
