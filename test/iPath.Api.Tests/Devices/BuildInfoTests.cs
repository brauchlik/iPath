using iPath.Api.Tests.Infrastructure;
using iPath.Application.Devices;
using iPath.Infrastructure.Devices;
using Microsoft.Extensions.Configuration;

namespace iPath.Api.Tests.Devices;

// VERSION2: the build the image passes in (commit, build time) is read once; invalid values are dropped, never shown.
public sealed class BuildInfoTests
{
    private static IConfiguration Config(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => v.Value)).Build();

    [Fact(Timeout = TestTimeouts.Flow)]
    public void ValidValues_AreKept_CommitInLowerCase_TimeAsUtc()
    {
        var info = BuildInfo.From(" E74E608E ", "2026-12-04T14:30:00+02:00");

        info.Commit.Should().Be("e74e608e");
        info.BuiltOn.Should().Be(new DateTimeOffset(2026, 12, 4, 12, 30, 0, TimeSpan.Zero));
        info.BuiltOn!.Value.Offset.Should().Be(TimeSpan.Zero);
        info.Version.Should().Be(ServerVersion.Current);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void ZuluTime_AsWrittenByDateUFormat_IsAccepted()
    {
        BuildInfo.From("abc1234", "2026-12-04T12:30:05Z").BuiltOn.Should().Be(new DateTimeOffset(2026, 12, 4, 12, 30, 5, TimeSpan.Zero));
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("not-hex")]
    [InlineData("abc 123")]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("0123456789abcdef0123456789abcdef012345678")]
    public void InvalidOrMissingCommit_IsUnknown(string? commit)
    {
        BuildInfo.From(commit, null).Commit.Should().Be("unknown");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void FortyHexCharacters_AreTheLongestCommit()
    {
        var full = new string('a', 40);

        BuildInfo.From(full, null).Commit.Should().Be(full);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("yesterday")]
    [InlineData("2026-12-04")]
    [InlineData("04.12.2026 12:30")]
    [InlineData("2026-13-45T99:00:00Z")]
    [InlineData("2026-12-04T12:30:00Z and some free text")]
    public void InvalidOrMissingTime_IsNull(string? builtOn)
    {
        BuildInfo.From("abc1234", builtOn).BuiltOn.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Configuration_ReadsTheTwoEnvironmentNames_AndNothingBreaksWithout()
    {
        var set = BuildConfiguration.FromConfiguration(Config(("IPATH_BUILD_COMMIT", "abc1234"), ("IPATH_BUILD_TIME", "2026-12-04T12:30:00Z")));
        var none = BuildConfiguration.FromConfiguration(Config());

        (set.Commit, set.BuiltOn).Should().Be(("abc1234", new DateTimeOffset(2026, 12, 4, 12, 30, 0, TimeSpan.Zero)));
        (none.Commit, none.BuiltOn).Should().Be(("unknown", null));
    }
}
