namespace SlideConverter.Tests;

public class BioFormatsInfoTests
{
    private static readonly string[] Output =
    [
        "Checking file format [Olympus CellSens VSI]",
        "Series count = 4",
        "Series #0 :", "\tWidth = 82000", "\tHeight = 61000", "\tThumbnail series = false",
        "Series #1 :", "\tWidth = 2400", "\tHeight = 1100", "\tThumbnail series = false",
        "Series #2 :", "\tWidth = 387", "\tHeight = 463", "\tThumbnail series = true",
        "Series #3 :", "\tWidth = 99999", "\tHeight = 99999", "\tThumbnail series = true",
    ];

    [Fact]
    public void The_largest_series_that_is_not_a_thumbnail_is_chosen()
    {
        var series = BioFormatsInfo.ParseSeries(Output);
        series.Should().HaveCount(4);
        BioFormatsInfo.PickSlide(series)!.Index.Should().Be(0);
    }

    [Fact]
    public void No_series_gives_null() =>
        BioFormatsInfo.PickSlide(BioFormatsInfo.ParseSeries(["nothing useful"])).Should().BeNull();
}
