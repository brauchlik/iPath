using iPath.Api.Accounts;
using iPath.Api.Http;
using iPath.Api.Security;
using iPath.Application.Abstractions;
using iPath.Application.Mail;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Jobs;
using Wolverine;

namespace iPath.Api.Mail;

// One request per Save of the Sending settings (M2): every field present (null = empty), the version of the read. Password: absent or null keeps the
// stored one, a text replaces it (M3).
public sealed record MailSettingsRequest
{
    public string? Version { get; init; }

    public required string? Host { get; init; }

    public required int? Port { get; init; }

    public required MailSecurity? Security { get; init; }

    public required string? UserName { get; init; }

    public required string? FromAddress { get; init; }

    public required string? FromName { get; init; }

    public required string? ReplyTo { get; init; }

    public string? Password { get; init; }

    public bool ClearPassword { get; init; }

    public SaveMailSettings ToCommand() => new(Version, new OutgoingMailValues(Host, Port, Security, UserName, FromAddress, FromName, ReplyTo), Password, ClearPassword);

    // The generated print of a record would list the password.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Version = ").Append(Version);
        return true;
    }
}

public sealed record AdminTestMailRequest(string? Message);

public static class MailEndpoints
{
    // The developer's read-only view of the mail queue (Q9): no bodies, no template inputs. Only a login is required
    // here; the handler asks the authorizer for the Developer role.
    public static IEndpointRouteBuilder MapMailEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/mail/queue", async (int? page, int? pageSize, JobStatus? status, IMessageBus bus, CancellationToken ct) =>
            {
                var query = new GetMailQueue(page ?? 1, pageSize ?? 50, status);
                return (await bus.InvokeAsync<Result<PagedResult<MailQueueItem>, Error>>(query, ct)).ToHttpResult(TypedResults.Ok);
            })
            .WithTags("Mail")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .Produces<PagedResult<MailQueueItem>>()
            .ProducesValidationProblem();

        routes.MapGet("/mail/status", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<MailStatusInfo, Error>>(new GetMailStatus(), ct)).ToHttpResult(TypedResults.Ok))
            .WithTags("Mail")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .Produces<MailStatusInfo>();

        MapAdminMail(routes.MapGroup("/admin/mail").WithTags("Mail"));
        return routes;
    }

    // E1: the Sending and Settings tabs of mockup 19 (system admins only; the handlers ask the authorizer).
    private static void MapAdminMail(RouteGroupBuilder mail)
    {
        mail.MapGet("/settings", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<MailSettingsDto, Error>>(new GetMailSettings(), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<MailSettingsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        mail.MapPut("/settings", async (MailSettingsRequest request, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync("settings", () => bus.InvokeAsync<Result<MailSettingsDto, Error>>(request.ToCommand(), ct), ct)).ToHttpResult(TypedResults.Ok))
            .SensitiveAdminFunction("mail.settings.save")
            .Produces<MailSettingsDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);

        mail.MapPost("/pause", async (IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync("settings", () => bus.InvokeAsync<Result<Unit, Error>>(new PauseMailSending(), ct), ct)).ToHttpResult(_ => TypedResults.NoContent()))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        mail.MapPost("/resume", async (IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync("settings", () => bus.InvokeAsync<Result<Unit, Error>>(new ResumeMailSending(), ct), ct)).ToHttpResult(_ => TypedResults.NoContent()))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        mail.MapPost("/send-now", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<MailSendNowResult, Error>>(new SendMailQueueNow(), ct)).ToHttpResult(TypedResults.Ok))
            .RequireRateLimiting(RateLimits.MailAdmin)
            .Produces<MailSendNowResult>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);

        mail.MapGet("/status", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<MailSendingStatus, Error>>(new GetMailSendingStatus(), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<MailSendingStatus>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        mail.MapPost("/log/search", async (SearchMailLog query, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<PagedResult<MailLogRow>, Error>>(query, ct)).ToHttpResult(TypedResults.Ok))
            .AllowedWhileReadOnly()
            .Produces<PagedResult<MailLogRow>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        mail.MapPost("/log/counts", async (CountMailLog query, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<MailLogCounts, Error>>(query, ct)).ToHttpResult(TypedResults.Ok))
            .AllowedWhileReadOnly()
            .Produces<MailLogCounts>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        mail.MapGet("/suspended", async (int? page, int? pageSize, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<PagedResult<SuspendedAlertUser>, Error>>(new ListSuspendedAlerts(page ?? 1, pageSize ?? 50), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<PagedResult<SuspendedAlertUser>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        mail.MapPost("/suspended/{id:guid}/restore", async (Guid id, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync(AccountEndpoints.AccountKey(id), () => bus.InvokeAsync<Result<Unit, Error>>(new RestoreAlerts(id), ct), ct)).ToHttpResult(_ => TypedResults.NoContent()))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        mail.MapPost("/test", async (AdminTestMailRequest? request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<AdminTestMailResult, Error>>(new SendAdminTestMail(request?.Message), ct)).ToHttpResult(TypedResults.Ok))
            .RequireRateLimiting(RateLimits.MailAdmin)
            .Produces<AdminTestMailResult>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }
}
