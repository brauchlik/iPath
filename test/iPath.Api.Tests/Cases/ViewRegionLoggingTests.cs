using iPath.Application.Cases;
using iPath.Domain.Cases;

namespace iPath.Api.Tests.Cases;

// VIEW1: the thumbnail is up to 32 KB of base64; an interpolated message or a log of the command or the answer must not carry it.
public sealed class ViewRegionLoggingTests
{
    private const string Marker = "c2VjcmV0LXBpY3R1cmU=";

    [Fact(Timeout = TestTimeouts.Flow)]
    public void ToString_OfTheRegionAndEverythingThatCarriesIt_NeverPrintsTheThumbnail()
    {
        var region = ViewRegion.Create(0.1, 0.2, 0.3, 0.4, Marker).Value;
        var command = new PostComment(Guid.NewGuid(), "Look here", Guid.NewGuid(), ViewRegion: region);
        var dto = new CommentDto(Guid.NewGuid(), new PersonDto(Guid.NewGuid(), "someone", null), "Look here", DateTimeOffset.UnixEpoch, null, false, false, null, false, ViewRegion: region);

        new object[] { region, command, dto }.Select(o => o.ToString()).Should().AllSatisfy(text => text.Should().NotContain(Marker).And.Contain("0.3"));
    }
}
