using System.Net.Http.Json;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace iPath.Api.Tests.Infrastructure;

// A Mailpit SMTP server. Recipients ending in AcceptedDomain are accepted; any other recipient is refused with a
// permanent 550. Chaos is enabled so a test can make the server refuse temporarily (4xx). Backends share the run's one
// instance (SharedMailpit) and look their mail up by a unique recipient; a class that switches chaos on owns one.
public sealed class Mailpit : IAsyncDisposable
{
    public const string Image = "axllent/mailpit:v1.32.0";
    public const string AcceptedDomain = "example.test";
    public const string RejectedDomain = "rejected.test";
    private const int SmtpPort = 1025;
    private const int HttpPort = 8025;

    private IContainer _container = Create();

    private HttpClient? _api;

    public string Host => _container.Hostname;

    public int SmtpHostPort => _container.GetMappedPublicPort(SmtpPort);

    private HttpClient Api => _api ?? throw new InvalidOperationException("Mailpit has not been started.");

    private static IContainer Create() => new ContainerBuilder(Image)
        .WithPortBinding(SmtpPort, assignRandomHostPort: true)
        .WithPortBinding(HttpPort, assignRandomHostPort: true)
        .WithEnvironment("MP_ENABLE_CHAOS", "true")
        .WithEnvironment("MP_MAX_MESSAGES", "0")
        .WithEnvironment("MP_SMTP_ALLOWED_RECIPIENTS", $"@{AcceptedDomain.Replace(".", @"\.", StringComparison.Ordinal)}$")
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(HttpPort).ForPath("/livez")))
        .Build();

    public static string Recipient(string prefix) => $"{prefix}-{Guid.NewGuid():N}@{AcceptedDomain}";

    public static string RejectedRecipient(string prefix) => $"{prefix}-{Guid.NewGuid():N}@{RejectedDomain}";

    public async Task StartAsync(CancellationToken ct)
    {
        _container = await TestBackend.StartWithFreshPortAsync(_container, Create, ct);
        _api = new HttpClient { BaseAddress = new Uri($"http://{_container.Hostname}:{_container.GetMappedPublicPort(HttpPort)}/api/v1/") };
    }

    public async Task<IReadOnlyList<MailpitSummary>> MessagesToAsync(string recipient, CancellationToken ct)
    {
        var result = await Api.GetFromJsonAsync<MailpitSearchResult>($"search?query={Uri.EscapeDataString($"to:\"{recipient}\"")}", ct);
        return result!.Messages;
    }

    public async Task<MailpitMessage> MessageAsync(string id, CancellationToken ct) =>
        (await Api.GetFromJsonAsync<MailpitMessage>($"message/{id}", ct))!;

    // probability 100 makes the server refuse every recipient with errorCode; 0 switches it off.
    public async Task SetRecipientChaosAsync(int errorCode, int probability, CancellationToken ct)
    {
        var response = await Api.PutAsJsonAsync("chaos", new { Recipient = new { ErrorCode = errorCode, Probability = probability } }, ct);
        response.EnsureSuccessStatusCode();
    }

    public async ValueTask DisposeAsync()
    {
        _api?.Dispose();
        await _container.DisposeAsync();
    }
}

public sealed record MailpitAddress(string Name, string Address);

public sealed record MailpitSummary(string ID, IReadOnlyList<MailpitAddress> To, string Subject);

public sealed record MailpitSearchResult(IReadOnlyList<MailpitSummary> Messages);

public sealed record MailpitMessage(string ID, MailpitAddress From, IReadOnlyList<MailpitAddress> To, string Subject, string HTML, string Text, IReadOnlyList<MailpitAddress>? ReplyTo = null);
