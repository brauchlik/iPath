using iPath.Infrastructure.Files;

namespace iPath.Api.Tests.Cases;

// The server's allow-list straight, for the encodings an attacker would try (P1d review, item 3). Synthetic values.
public sealed class LegacyHtmlSanitizerTests
{
    private static readonly LegacyHtmlSanitizer Sanitizer = new();

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("<a href=\"javascript:alert(1)\">x</a>")]
    [InlineData("<a href=\"JaVaScRiPt:alert(1)\">x</a>")]
    [InlineData("<a href=\"&#106;avascript:alert(1)\">x</a>")]
    [InlineData("<a href=\"&#x6A;avascript:alert(1)\">x</a>")]
    [InlineData("<a href=\"java&#9;script:alert(1)\">x</a>")]
    [InlineData("<a href=\"&#1;javascript:alert(1)\">x</a>")]
    [InlineData("<a href=\" javascript:alert(1)\">x</a>")]
    [InlineData("<a href=\"vbscript:msgbox(1)\">x</a>")]
    [InlineData("<a href=\"data:text/html;base64,PHNjcmlwdD4=\">x</a>")]
    [InlineData("<a href=\"//example.org/x\">x</a>")]
    [InlineData("<a onclick=\"alert(1)\">x</a>")]
    public void Sanitize_AnchorWithoutAWebAddress_OnlyItsText(string html)
    {
        Sanitizer.Sanitize(html).Should().Be("x");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("<a href=\"https://example.org/a\" target=\"_self\" rel=\"opener\" title=\"t\">x</a>", "https://example.org/a")]
    [InlineData("<a href=\"HTTPS://Example.ORG\">x</a>", "https://example.org/")]
    [InlineData("<a href=\"https://example.org/a b\">x</a>", "https://example.org/a%20b")]
    [InlineData("<a href='https://example.org/?q=\"x\"&amp;y=1'>x</a>", "https://example.org/?q=%22x%22&amp;y=1")]
    [InlineData("<a href=\"https://example.org/\" onmouseover=\"alert(1)\">x</a>", "https://example.org/")]
    public void Sanitize_WebLink_NormalisedAddressAndOurTargetRelTitle(string html, string href)
    {
        Sanitizer.Sanitize(html).Should().Be($"<a href=\"{href}\" target=\"_blank\" rel=\"noopener noreferrer\" title=\"example.org\">x</a>");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Sanitize_AddressInsideAnUnwrappedAnchor_StaysText()
    {
        Sanitizer.Sanitize("<a href=\"javascript:x\">see https://example.org/s</a>").Should().Be("see https://example.org/s");
    }
}
