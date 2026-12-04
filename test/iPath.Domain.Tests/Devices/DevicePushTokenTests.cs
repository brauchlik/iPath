using iPath.Domain.Devices;

namespace iPath.Domain.Tests.Devices;

// PUSH1: the push token of a device.
public sealed class DevicePushTokenTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

    private static Device NewDevice() => Device.Pair(Guid.NewGuid(), Guid.NewGuid(), "Phone", new string('a', Device.TokenHashLength), Now);

    [Theory(Timeout = 60_000)]
    [InlineData("fcm-token-AAAA1111:BBBB2222_cccc-3333")]
    [InlineData("abcdefghijklmnopqrst")]
    public void CleanPushToken_UrlSafeText_IsKeptAsIs(string token) => Device.CleanPushToken(token).Value.Should().Be(token);

    [Theory(Timeout = 60_000)]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("tooshort")]
    [InlineData("has a space in it 1234567890")]
    [InlineData("quote\"1234567890123456789")]
    [InlineData("line\nbreak123456789012345")]
    [InlineData("ünïcödé-1234567890123456789")]
    public void CleanPushToken_Invalid_IsRefused(string? token) => Device.CleanPushToken(token).Error.Should().Be(DeviceErrors.PushTokenInvalid);

    [Fact(Timeout = 60_000)]
    public void CleanPushToken_LongerThanTheLimit_IsRefused()
    {
        Device.CleanPushToken(new string('a', Device.PushTokenMaxLength)).IsSuccess.Should().BeTrue();
        Device.CleanPushToken(new string('a', Device.PushTokenMaxLength + 1)).Error.Should().Be(DeviceErrors.PushTokenInvalid);
    }

    [Fact(Timeout = 60_000)]
    public void Remove_TakesTheTokenAlong_AndAFreshDeviceHasNone()
    {
        var device = NewDevice();
        device.PushToken.Should().BeNull();
        device.SetPushToken("abcdefghijklmnopqrst");

        device.Remove(Now);

        device.PushToken.Should().BeNull();
    }

    [Fact(Timeout = 60_000)]
    public void ClearPushToken_DropsIt()
    {
        var device = NewDevice();
        device.SetPushToken("abcdefghijklmnopqrst");
        device.ClearPushToken();
        device.PushToken.Should().BeNull();
    }
}
