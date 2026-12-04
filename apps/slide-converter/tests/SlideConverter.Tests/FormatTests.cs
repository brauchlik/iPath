namespace SlideConverter.Tests;

public class FormatTests
{
    [Theory]
    [InlineData("a.svs", SlideFormat.Svs, "SVS")]
    [InlineData("A.SVS", SlideFormat.Svs, "SVS")]
    [InlineData("scan.ndpi", SlideFormat.Ndpi, "NDPI")]
    [InlineData("Scan.NDPI", SlideFormat.Ndpi, "NDPI")]
    [InlineData("slide.mrxs", SlideFormat.Mrxs, "MRXS")]
    [InlineData("Slide.MRXS", SlideFormat.Mrxs, "MRXS")]
    [InlineData("v.vsi", SlideFormat.Vsi, "VSI")]
    public void The_extension_tells_the_format(string name, SlideFormat format, string label)
    {
        SlideFormats.FromPath(name).Should().Be(format);
        SlideFormats.Label(format).Should().Be(label);
    }

    [Theory]
    [InlineData("a.dzi")]
    [InlineData("a.czi")]
    [InlineData("a.mrxs.zip")]
    [InlineData("ndpi")]
    public void Other_files_are_not_slides(string name) => SlideFormats.FromPath(name).Should().Be(SlideFormat.Unknown);

    [Fact]
    public void A_folder_lists_the_four_kinds_and_not_the_companion_folders()
    {
        using var f = new Fixture();
        f.Slide("a.svs");
        f.Slide("b.ndpi");
        f.Slide("c.mrxs");
        f.Slide("d.vsi");
        File.WriteAllText(Path.Combine(f.Slides, "notes.txt"), "x");
        File.WriteAllText(Path.Combine(f.Slides, "c", "Slidedat.ini"), "[GENERAL]");
        SlideFormats.FindSlides(f.Slides).Select(Path.GetFileName).Should().Equal("a.svs", "b.ndpi", "c.mrxs", "d.vsi");
    }
}
