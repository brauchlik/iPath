using System.Collections.Concurrent;
using iPath.Application.EmailImport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace iPath.Api.Tests.EmailImport;

// EMAILIN1: a mail server in memory behind IMailboxSource. A mailbox is found by its user name (every test uses its own); it has folders by name. No network.
public sealed class FakeMailboxSource : IMailboxSource
{
    private int _handles;

    public ConcurrentDictionary<(string User, string Folder), List<FakeMail>> Folders { get; } = new();

    // When set, opening any mailbox fails with this code.
    public string? FailWith { get; set; }

    public int Opened { get; private set; }

    public static void Register(IServiceCollection services, FakeMailboxSource fake)
    {
        services.RemoveAll<IMailboxSource>();
        services.AddSingleton<IMailboxSource>(fake);
    }

    public FakeMail Put(string user, string folder, string? messageId, string? from, string subject, string text, IReadOnlyList<MessageHeader>? headers = null, IReadOnlyList<IncomingAttachment>? attachments = null, string? deliveryReport = null)
    {
        var mail = new FakeMail(
            new MailboxMessageRef(Interlocked.Increment(ref _handles).ToString(System.Globalization.CultureInfo.InvariantCulture), messageId, null),
            new IncomingMessage(from, subject, text, headers ?? [], deliveryReport, attachments ?? []));
        lock (Folders)
        {
            Folders.GetOrAdd((user, folder), _ => []).Add(mail);
        }

        return mail;
    }

    public IReadOnlyList<FakeMail> In(string user, string folder)
    {
        lock (Folders)
        {
            return Folders.TryGetValue((user, folder), out var list) ? [.. list] : [];
        }
    }

    public Task<IMailboxSession> OpenAsync(MailboxConnection connection, CancellationToken ct)
    {
        if (FailWith is { } code)
        {
            throw new MailboxException(code);
        }

        Opened++;
        return Task.FromResult<IMailboxSession>(new Session(this, connection.UserName, connection.Folder));
    }

    public sealed record FakeMail(MailboxMessageRef Ref, IncomingMessage Message);

    private sealed class Session(FakeMailboxSource owner, string user, string folder) : IMailboxSession
    {
        public Task<int> CountAsync(CancellationToken ct) => Task.FromResult(owner.In(user, folder).Count);

        public Task<IReadOnlyList<MailboxMessageRef>> ListAsync(DateTimeOffset since, int max, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<MailboxMessageRef>>([.. owner.In(user, folder).Select(m => m.Ref).Take(max)]);

        public Task<IncomingMessage?> ReadAsync(MailboxMessageRef message, CancellationToken ct) =>
            Task.FromResult(owner.In(user, folder).FirstOrDefault(m => m.Ref.Handle == message.Handle)?.Message);

        public Task DeleteAsync(MailboxMessageRef message, CancellationToken ct)
        {
            lock (owner.Folders)
            {
                owner.Folders.GetValueOrDefault((user, folder))?.RemoveAll(m => m.Ref.Handle == message.Handle);
            }

            return Task.CompletedTask;
        }

        public Task MoveAsync(MailboxMessageRef message, string target, CancellationToken ct)
        {
            var mail = owner.In(user, folder).FirstOrDefault(m => m.Ref.Handle == message.Handle);
            if (mail is not null)
            {
                lock (owner.Folders)
                {
                    owner.Folders[(user, folder)].Remove(mail);
                    owner.Folders.GetOrAdd((user, target), _ => []).Add(mail);
                }
            }

            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
