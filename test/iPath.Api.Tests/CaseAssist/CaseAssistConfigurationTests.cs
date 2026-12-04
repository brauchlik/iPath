using iPath.Application.CaseAssist;
using iPath.Infrastructure.CaseAssist;
using Microsoft.Extensions.Configuration;

namespace iPath.Api.Tests.CaseAssist;

// AI1b: the provider address rule (Ai:AllowPrivateHttp), the timeout default and a provider's own TimeoutSeconds, the reason of a provider that is not used.
public sealed class CaseAssistConfigurationTests
{
    private static CaseAssistConfiguration Read(Dictionary<string, string?> settings) =>
        CaseAssistConfiguration.Read(new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), fakeAllowed: false, logger: null);

    private static Dictionary<string, string?> Provider(string url, params (string Key, string Value)[] more)
    {
        var settings = new Dictionary<string, string?> { ["Ai:Providers:p:Kind"] = "openai", ["Ai:Providers:p:Model"] = "m", ["Ai:Providers:p:BaseUrl"] = url };
        foreach (var (key, value) in more)
        {
            settings[key] = value;
        }

        return settings;
    }

    // url, allowPrivateHttp, used, unencrypted
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("https://llm.example.org/v1", false, true, false)]
    [InlineData("https://203.0.113.9/v1", false, true, false)]
    [InlineData("http://127.0.0.1:4000/v1", false, true, false)]
    [InlineData("http://localhost:4000/v1", false, true, false)]
    [InlineData("http://[::1]:4000/v1", false, true, false)]
    [InlineData("http://10.1.2.3:4000/v1", false, false, false)]
    [InlineData("http://10.1.2.3:4000/v1", true, true, true)]
    [InlineData("http://172.16.0.5/v1", true, true, true)]
    [InlineData("http://172.31.255.254/v1", true, true, true)]
    [InlineData("http://192.168.1.20/v1", true, true, true)]
    [InlineData("http://169.254.10.10/v1", true, true, true)]
    [InlineData("http://[fe80::1]/v1", true, true, true)]
    [InlineData("http://[fd12:3456::1]/v1", true, true, true)]
    [InlineData("http://gpu-host:4000/v1", true, true, true)]
    [InlineData("http://gpu-host.local/v1", true, true, true)]
    [InlineData("http://GPU01.LOCAL:4000/v1", true, true, true)]
    [InlineData("http://172.15.0.1/v1", true, false, false)]
    [InlineData("http://172.32.0.1/v1", true, false, false)]
    [InlineData("http://192.169.1.1/v1", true, false, false)]
    [InlineData("http://11.0.0.1/v1", true, false, false)]
    [InlineData("http://203.0.113.9/v1", true, false, false)]
    [InlineData("http://[2001:db8::1]/v1", true, false, false)]
    [InlineData("http://llm.example.org/v1", true, false, false)]
    [InlineData("http://llm.local.example.org/v1", true, false, false)]
    [InlineData("ftp://10.1.2.3/v1", true, false, false)]
    [InlineData("http://user:pass@10.1.2.3/v1", true, false, false)]
    [InlineData("http://10.1.2.3/v1?key=x", true, false, false)]
    [InlineData("not a url", true, false, false)]
    public void BaseUrl_Rule(string url, bool allowPrivateHttp, bool used, bool unencrypted)
    {
        var settings = Provider(url);
        settings["Ai:AllowPrivateHttp"] = allowPrivateHttp ? "true" : "false";

        var configuration = Read(settings);

        configuration.Providers.Select(p => (p.Name, p.Unencrypted)).Should().Equal(used ? [("p", unencrypted)] : []);
        var status = configuration.Status.Should().ContainSingle().Which;
        (status.Usable, status.Unencrypted).Should().Be((used, unencrypted));
        (status.Problem is null).Should().Be(used);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void BaseUrl_RefusedProviders_SayWhy_WithoutTheAddress()
    {
        var privateHttp = Read(Provider("http://10.1.2.3:4000/v1")).Status.Single();
        var publicHttp = Read(Provider("http://203.0.113.9/v1", ("Ai:AllowPrivateHttp", "true"))).Status.Single();

        privateHttp.Problem.Should().Contain("Ai__AllowPrivateHttp").And.NotContain("10.1.2.3");
        publicHttp.Problem.Should().Contain("public address").And.NotContain("203.0.113.9");
        (privateHttp.Name, privateHttp.Kind, privateHttp.Model).Should().Be(("p", "openai", "m"));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Timeout_DefaultIs60Seconds_AProviderHasItsOwnValue()
    {
        var configuration = Read(new Dictionary<string, string?>
        {
            ["Ai:Providers:qwen:Kind"] = "openai",
            ["Ai:Providers:qwen:Model"] = "m",
            ["Ai:Providers:qwen:BaseUrl"] = "https://a.example.org/v1",
            ["Ai:Providers:gemini:Kind"] = "gemini",
            ["Ai:Providers:gemini:Model"] = "g",
            ["Ai:Providers:gemini:ApiKey"] = "fake-key",
            ["Ai:Providers:gemini:TimeoutSeconds"] = "20",
        });

        configuration.Limits.Timeout.Should().Be(TimeSpan.FromSeconds(60));
        configuration.Providers.Single(p => p.Name == "qwen").Timeout.Should().BeNull("it takes Ai:TimeoutSeconds");
        configuration.Providers.Single(p => p.Name == "gemini").Timeout.Should().Be(TimeSpan.FromSeconds(20));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Timeout_GlobalValueIsRead_AProviderValueOutOfRangeRefusesTheProvider()
    {
        var configuration = Read(Provider("https://a.example.org/v1", ("Ai:TimeoutSeconds", "90"), ("Ai:Providers:p:TimeoutSeconds", "500")));

        configuration.Limits.Timeout.Should().Be(TimeSpan.FromSeconds(90));
        configuration.Providers.Should().BeEmpty();
        configuration.Status.Single().Problem.Should().Be("TimeoutSeconds must be 5 to 120");
    }
}
