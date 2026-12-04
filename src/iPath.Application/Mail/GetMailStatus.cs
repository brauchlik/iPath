using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Domain.Common;

namespace iPath.Application.Mail;

public sealed record MailStatusInfo(bool Configured);

public sealed record GetMailStatus : IQuery<Result<MailStatusInfo, Error>>;

public static class GetMailStatusHandler
{
    public static async Task<Result<MailStatusInfo, Error>> Handle(GetMailStatus query, IAuthorizer authorizer, IMailConfiguration mail, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ViewDeveloperTools, null, ct);
        return actor.IsFailure ? actor.Error : new MailStatusInfo(await mail.SourceAsync(ct) != MailSource.None);
    }
}
