using System.Net;
using iPath.Application.Accounts;

namespace iPath.Api.Tests.Accounts;

// Fix round R1/R2: the key a network address is counted under, as plain logic.
public sealed class SignInAddressTests
{
    [Theory(Timeout = 60_000)]
    [InlineData("10.1.2.3", "10.1.2.3")]
    [InlineData("::ffff:10.1.2.3", "10.1.2.3")]
    [InlineData("2001:db8:aa:bb:1:2:3:4", "2001:db8:aa:bb::/64")]
    [InlineData("2001:db8:aa:bb::ffff", "2001:db8:aa:bb::/64")]
    [InlineData("::1", "::/64")]
    public void Key_Address_CountedUnderItsNetworkKey(string address, string key)
    {
        SignInAddress.Key(IPAddress.Parse(address)).Should().Be(key);
    }

    [Fact(Timeout = 60_000)]
    public void Key_NoAddress_NoKey()
    {
        SignInAddress.Key(null).Should().BeNull();
    }
}
