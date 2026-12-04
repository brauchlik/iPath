using ImageMagick;
using iPath.Infrastructure.Files;

namespace iPath.Api.Tests.Cases;

// The maintainer's finding 7: a calm field with a small picture icon in the middle, no crossed box; the colours the UI tile uses.
public sealed class ImagePlaceholderTests
{
    [Fact(Timeout = TestTimeouts.Flow)]
    public void Png_CalmFieldWithACentredIconAndNoCross()
    {
        using var image = new MagickImage(new MagickImagePlaceholder().Png.ToArray());
        using var pixels = image.GetPixels();
        string Colour(int x, int y) => pixels.GetPixel(x, y).ToColor()!.ToHexString().ToLowerInvariant()[..7];

        (image.Width, image.Height).Should().Be((320u, 240u));
        Colour(10, 10).Should().Be(MagickImagePlaceholder.Background, "a corner on the old cross's diagonal is the plain field");
        Colour(80, 60).Should().Be(MagickImagePlaceholder.Background);
        Colour(160, 136).Should().Be(MagickImagePlaceholder.Ink, "the icon's hill");
        Colour(126, 120).Should().Be(MagickImagePlaceholder.Ink, "the icon's frame");
    }
}
