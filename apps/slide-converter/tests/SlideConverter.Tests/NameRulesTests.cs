namespace SlideConverter.Tests;

public class NameRulesTests
{
    [Fact]
    public void Neutral_suggestion_skips_taken_numbers()
    {
        NameRules.NeutralSuggestion([]).Should().Be("slide-001");
        NameRules.NeutralSuggestion(["slide-001", "SLIDE-002"]).Should().Be("slide-003");
    }

    [Theory]
    [InlineData("case 12.tif", "case 12")]
    [InlineData("  case.TIFF ", "case")]
    [InlineData("a<b>c:d\"e/f\\g|h?i*j", "abcdefghij")]
    [InlineData("scan[1]", "scan1")]
    [InlineData("name. ", "name")]
    [InlineData("CON", "")]
    [InlineData("con.txt", "")]
    [InlineData("NUL.backup.tif", "")]
    [InlineData("COM0", "")]
    [InlineData("LPT\u00b2", "")]
    [InlineData("CONIN$", "")]
    [InlineData("CONOUT$.x", "")]
    [InlineData("console", "console")]
    [InlineData("scan\u202egpj", "scangpj")]
    [InlineData("a\u007fb\tc", "abc")]
    [InlineData("  ", "")]
    [InlineData(null, "")]
    public void Clean_makes_a_typed_name_usable(string? typed, string expected) =>
        NameRules.Clean(typed).Should().Be(expected);

    [Fact]
    public void Unique_path_never_overwrites()
    {
        using var f = new Fixture();
        File.WriteAllText(Path.Combine(f.Slides, "a.dzi.zip"), "x");
        var taken = new HashSet<string> { Path.Combine(f.Slides, "a (2).dzi.zip") };
        NameRules.UniquePath(f.Slides, "a", taken.Contains).Should().Be(Path.Combine(f.Slides, "a (3).dzi.zip"));
        NameRules.UniquePath(f.Slides, "b", _ => false).Should().Be(Path.Combine(f.Slides, "b.dzi.zip"));
    }
}
