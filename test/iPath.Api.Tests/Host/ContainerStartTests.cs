using System.Net;
using Docker.DotNet;
using DotNet.Testcontainers.Containers;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace iPath.Api.Tests.Host;

// The Podman port clash of the A6 runs: a retry must start a new container (a new port), not the same one again.
public sealed class ContainerStartTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task StartWithFreshPort_PortTaken_DisposesAndStartsANewContainer()
    {
        var clashing = Substitute.For<IContainer>();
        clashing.StartAsync(Arg.Any<CancellationToken>()).ThrowsAsync(PortClash());
        var fresh = Substitute.For<IContainer>();

        var started = await TestBackend.StartWithFreshPortAsync(clashing, () => fresh, Ct);

        started.Should().BeSameAs(fresh);
        await clashing.Received(1).StartAsync(Arg.Any<CancellationToken>());
        await clashing.Received(1).DisposeAsync();
        await fresh.Received(1).StartAsync(Arg.Any<CancellationToken>());
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task StartWithFreshPort_OtherErrorOnce_RetriedWithANewContainer()
    {
        var resetting = Substitute.For<IContainer>();
        resetting.StartAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new IOException("connection reset"));
        var fresh = Substitute.For<IContainer>();

        var started = await TestBackend.StartWithFreshPortAsync(resetting, () => fresh, Ct);

        started.Should().BeSameAs(fresh);
        await resetting.Received(1).DisposeAsync();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task StartWithFreshPort_OtherErrorEveryTime_ThrownAfterThreeTries()
    {
        var starts = 0;
        IContainer Failing()
        {
            starts++;
            var container = Substitute.For<IContainer>();
            container.StartAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new DockerApiException(HttpStatusCode.InternalServerError, "no such image"));
            return container;
        }

        var start = () => TestBackend.StartWithFreshPortAsync(Failing(), Failing, Ct);

        await start.Should().ThrowAsync<DockerApiException>();
        starts.Should().Be(3);
    }

    private static DockerApiException PortClash() =>
        new(HttpStatusCode.InternalServerError, "{\"cause\":\"rootlessport listen tcp4 0.0.0.0:38109: bind: address already in use\"}");
}
