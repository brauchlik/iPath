using iPath.Api.Accounts;
using iPath.Api.Http;
using iPath.Api.Security;
using iPath.Application.Abstractions;
using iPath.Application.EmailImport;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.EmailImport;
using Wolverine;

namespace iPath.Api.Admin;

// Every field of the form is present (null = empty), Version: of the last read. Password: absent or null keeps the stored one, a text replaces it; it is
// write-only.
public sealed record MailboxRequest
{
    public string? Version { get; init; }

    public required string? Name { get; init; }

    public required string? Host { get; init; }

    public required int? Port { get; init; }

    public required MailSecurity? Security { get; init; }

    public required string? UserName { get; init; }

    public string? Folder { get; init; }

    public string? QuarantineFolder { get; init; }

    public required MailboxAfterImport? AfterImport { get; init; }

    public string? ProcessedFolder { get; init; }

    public required Guid? DefaultGroupId { get; init; }

    public required int? LookBackDays { get; init; }

    public required bool? PublishDirectly { get; init; }

    public required bool? RequireSenderCheck { get; init; }

    public required int? MaxAttachmentMb { get; init; }

    public required int? MaxAttachments { get; init; }

    public required bool? Enabled { get; init; }

    public string? Password { get; init; }

    public bool ClearPassword { get; init; }

    public SaveMailbox ToCommand(string id) => new(
        id,
        Version,
        new MailboxValues(Name, Host, Port, Security, UserName, Folder, QuarantineFolder, AfterImport, ProcessedFolder, DefaultGroupId, LookBackDays, PublishDirectly, RequireSenderCheck, MaxAttachmentMb, MaxAttachments, Enabled),
        Password,
        ClearPassword);

    // The generated print of a record would list the password.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Name = ").Append(Name);
        return true;
    }
}

// EMAILIN1: Admin > System > Mail import. System admins only (the handlers ask the authorizer). Saving and removing a mailbox are sensitive functions (the verified
// session); reading, checking a saved mailbox, "Fetch now" and the log are not.
public static class EmailImportEndpoints
{
    public static IEndpointRouteBuilder MapEmailImportEndpoints(this IEndpointRouteBuilder routes)
    {
        var import = routes.MapGroup("/admin/email-import").WithTags("EmailImport");

        import.MapGet("/", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<EmailImportSettingsDto, Error>>(new GetEmailImportSettings(), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<EmailImportSettingsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        import.MapPut("/mailboxes/{id}", async (string id, MailboxRequest request, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync("settings", () => bus.InvokeAsync<Result<EmailImportSettingsDto, Error>>(request.ToCommand(id), ct), ct)).ToHttpResult(TypedResults.Ok))
            .SensitiveAdminFunction("emailimport.mailbox.save")
            .Produces<EmailImportSettingsDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);

        import.MapDelete("/mailboxes/{id}", async (string id, string? version, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync("settings", () => bus.InvokeAsync<Result<EmailImportSettingsDto, Error>>(new RemoveMailbox(id, version), ct), ct)).ToHttpResult(TypedResults.Ok))
            .SensitiveAdminFunction("emailimport.mailbox.remove")
            .Produces<EmailImportSettingsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        import.MapPost("/mailboxes/{id}/check", async (string id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<MailboxCheckDto, Error>>(new CheckMailbox(id), ct)).ToHttpResult(TypedResults.Ok))
            .RequireRateLimiting(RateLimits.MailAdmin)
            .Produces<MailboxCheckDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        import.MapPost("/fetch", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<FetchNowResult, Error>>(new FetchMailboxesNow(), ct)).ToHttpResult(result => TypedResults.Accepted((string?)null, result)))
            .RequireRateLimiting(RateLimits.MailAdmin)
            .Produces<FetchNowResult>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);

        import.MapPost("/log/search", async (SearchEmailImportLog query, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<PagedResult<EmailImportLogRow>, Error>>(query, ct)).ToHttpResult(TypedResults.Ok))
            .AllowedWhileReadOnly()
            .Produces<PagedResult<EmailImportLogRow>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        import.MapPost("/log/counts", async (CountEmailImportLog query, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<EmailImportLogCounts, Error>>(query, ct)).ToHttpResult(TypedResults.Ok))
            .AllowedWhileReadOnly()
            .Produces<EmailImportLogCounts>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        return routes;
    }
}
