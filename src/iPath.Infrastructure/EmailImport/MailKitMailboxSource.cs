using System.Net.Sockets;
using iPath.Application.EmailImport;
using iPath.Domain.Communities;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;
using MimeKit;

namespace iPath.Infrastructure.EmailImport;

// The real IMAP (MailKit). No protocol logger is ever attached to the client: it would write the sign-in and the mail. Not exercised by the automated tests (a
// fake source stands in); a real mailbox is tried by the maintainer.
public sealed class MailKitMailboxSource : IMailboxSource
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public async Task<IMailboxSession> OpenAsync(MailboxConnection connection, CancellationToken ct)
    {
        var client = new ImapClient { Timeout = (int)Timeout.TotalMilliseconds };
        try
        {
            await client.ConnectAsync(connection.Host, connection.Port, Options(connection.Security), ct);
            await client.AuthenticateAsync(connection.UserName, connection.Password, ct);
            var folder = connection.Folder.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? client.Inbox : await client.GetFolderAsync(connection.Folder, ct);
            await folder.OpenAsync(FolderAccess.ReadWrite, ct);
            return new Session(client, folder);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            client.Dispose();
            throw Map(ex);
        }
    }

    private static SecureSocketOptions Options(MailSecurity security) => security switch
    {
        MailSecurity.Tls => SecureSocketOptions.SslOnConnect,
        MailSecurity.StartTls => SecureSocketOptions.StartTls,
        _ => SecureSocketOptions.Auto,
    };

    // The server's own text can echo the user name or the folder: only a stable code leaves this class.
    internal static MailboxException Map(Exception ex) => ex switch
    {
        MailboxException known => known,
        SslHandshakeException => new MailboxException("CertificateNotTrusted"),
        MailKit.Security.AuthenticationException => new MailboxException("AuthenticationFailed"),
        System.Security.Authentication.AuthenticationException => new MailboxException("CertificateNotTrusted"),
        FolderNotFoundException => new MailboxException("FolderNotFound"),
        TimeoutException or OperationCanceledException => new MailboxException("Timeout"),
        SocketException or IOException or ServiceNotConnectedException => new MailboxException("Unreachable"),
        _ => new MailboxException("Failed"),
    };

    private sealed class Session(ImapClient client, IMailFolder folder) : IMailboxSession
    {
        public Task<int> CountAsync(CancellationToken ct) => Task.FromResult(folder.Count);

        public async Task<IReadOnlyList<MailboxMessageRef>> ListAsync(DateTimeOffset since, int max, CancellationToken ct)
        {
            var uids = await folder.SearchAsync(SearchQuery.DeliveredAfter(since.UtcDateTime.Date), ct);
            var wanted = uids.Take(max).ToList();
            if (wanted.Count == 0)
            {
                return [];
            }

            var summaries = await folder.FetchAsync(wanted, MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.InternalDate | MessageSummaryItems.Size, ct);
            return [.. summaries.OrderBy(s => s.UniqueId.Id).Select(s => new MailboxMessageRef(s.UniqueId.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), s.Envelope?.MessageId, s.InternalDate, s.Size))];
        }

        public async Task<IncomingMessage?> ReadAsync(MailboxMessageRef message, CancellationToken ct)
        {
            var uid = new UniqueId(uint.Parse(message.Handle, System.Globalization.CultureInfo.InvariantCulture));
            try
            {
                return IncomingMessageFactory.From(await folder.GetMessageAsync(uid, ct));
            }
            catch (MessageNotFoundException)
            {
                return null;
            }
        }

        public async Task DeleteAsync(MailboxMessageRef message, CancellationToken ct)
        {
            var uid = new UniqueId(uint.Parse(message.Handle, System.Globalization.CultureInfo.InvariantCulture));
            await folder.AddFlagsAsync(uid, MessageFlags.Deleted, silent: true, ct);
            await folder.ExpungeAsync([uid], ct);
        }

        public async Task MoveAsync(MailboxMessageRef message, string target, CancellationToken ct)
        {
            var uid = new UniqueId(uint.Parse(message.Handle, System.Globalization.CultureInfo.InvariantCulture));
            var destination = await client.GetFolderAsync(target, ct);
            await folder.MoveToAsync(uid, destination, ct);
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (client.IsConnected)
                {
                    await client.DisconnectAsync(quit: true);
                }
            }
            catch (Exception)
            {
                // A closing connection that fails is of no interest: the work is done or already failed.
            }

            client.Dispose();
        }
    }
}
