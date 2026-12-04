using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Mail;

// Registered instead of a mail worker while Mail:SenderAddress is missing: the mail rows stay queued.
internal sealed class UnconfiguredMailNotice(ILogger<UnconfiguredMailNotice> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        logger.LogWarning("Mail is not configured (Mail:SenderAddress); outgoing mail stays queued");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
