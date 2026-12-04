#if DEBUG
using SlideConverter.App;

namespace SlideConverter.Tests;

public class DevHostTests
{
    [Theory]
    [InlineData("http://127.0.0.1:8765", true)]
    [InlineData("http://localhost:8765", true)]
    [InlineData("http://evil.example", false)]
    [InlineData("http://127.0.0.1:9999", false)]
    [InlineData("null", false)]
    [InlineData(null, false)]
    public void A_post_needs_this_servers_own_address_as_origin(string? origin, bool allowed) =>
        DevHost.OriginAllowed(origin, 8765).Should().Be(allowed);

    [Theory]
    [InlineData("127.0.0.1:8765", true)]
    [InlineData("localhost:8765", true)]
    [InlineData("attacker.example:8765", false)]
    [InlineData("127.0.0.1.evil.example:8765", false)]
    [InlineData(null, false)]
    public void Every_request_needs_this_servers_own_address_as_host(string? host, bool allowed) =>
        DevHost.HostAllowed(host, 8765).Should().Be(allowed);
}
#endif
