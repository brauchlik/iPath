using iPath.Api.Tests.Infrastructure;
using iPath.Application.Devices;

namespace iPath.Api.Tests.Devices;

// ENV1: the installation's name from the configuration is trimmed, capped and plain; empty means no name.
public sealed class EnvironmentLabelTests
{
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\n\t")]
    public void EmptyOrBlank_IsNull(string? value) => EnvironmentLabel.From(value).Should().BeNull();

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Value_IsTrimmed_ControlCharactersBecomeSpaces()
    {
        EnvironmentLabel.From("  My test site \n").Should().Be("My test site");
        EnvironmentLabel.From("Stag\ting").Should().Be("Stag ing");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void LongValue_IsCappedAt40()
    {
        var label = EnvironmentLabel.From(new string('a', 100) + "tail");

        label.Should().Be(new string('a', EnvironmentLabel.MaxLength));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Markup_IsKeptAsText_NotInterpreted()
    {
        EnvironmentLabel.From("<b>Test</b>").Should().Be("<b>Test</b>");
    }
}
