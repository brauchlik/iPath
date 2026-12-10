using iPath.Api.Accounts;
using iPath.Api.Http;
using iPath.Api.Security;
using iPath.Application.Abstractions;
using iPath.Application.Admin;
using iPath.Application.Communities;
using iPath.Application.Devices;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using Wolverine;

namespace iPath.Api.Admin;

public sealed record UserNameRequest(string? UserName);

public sealed record EmailRequest(string? Email);

public sealed record PasswordRequest(string? Password);

public sealed record ReasonRequest(string? Reason);

// One request per Save of the settings page (V3): every field present; null clears the default community, the contact address and the
// message, and means "every shipped language" for the languages.
public sealed record SystemSettingsRequest
{
    public string? Version { get; init; }

    public required Guid? DefaultCommunityId { get; init; }

    public required string? ContactAddress { get; init; }

    public required int? DraftRetentionDays { get; init; }

    public required int? EventLogRetentionDays { get; init; }

    public required bool? ReadOnly { get; init; }

    public required string? ReadOnlyMessage { get; init; }

    public required IReadOnlyList<string>? ActiveLanguages { get; init; }

    public required bool? AdminSetsImportedPasswords { get; init; }

    // AI1a: left out = unchanged (the older settings pages do not send them). CaseAssistModel: a provider name; empty returns to the configured default.
    public bool? CaseAssistEnabled { get; init; }

    public string? CaseAssistModel { get; init; }

    public bool? AllowExternalAi { get; init; }

    // REG1: left out = unchanged.
    public bool? OpenSignUp { get; init; }

    // ERRLOG1: left out = unchanged.
    public int? ErrorLogRetentionDays { get; init; }

    // SIGNIN1: left out = unchanged.
    public bool? RecordSignInAddress { get; init; }

    // NOTIF2: left out = unchanged (default on).
    public bool? MailPerNewCase { get; init; }

    public SystemSettingsValues ToValues() => new(DefaultCommunityId, ContactAddress, DraftRetentionDays, EventLogRetentionDays, ReadOnly, ReadOnlyMessage, ActiveLanguages, AdminSetsImportedPasswords, CaseAssistEnabled, CaseAssistModel, AllowExternalAi, OpenSignUp, ErrorLogRetentionDays, RecordSignInAddress, MailPerNewCase);
}

public sealed record CommentGraceRequest(int? Minutes);

// The system admin's API (Q28). Endpoints only require a login (the fallback policy); who may do what is decided in each
// handler by the authorizer. Commands on one account take turns with every other account request for it (the account
// gate), so they meet fresh data instead of a concurrency conflict; the ones that can remove a system admin (revoke
// Admin, ban, lock, email change) also take turns with each other, so the last-admin guard cannot be passed by two at once.
public static class AdminEndpoints
{
    public const string AdminGuardKey = "admin-guard";

    public static IEndpointRouteBuilder MapAdminEndpoints(this IEndpointRouteBuilder routes)
    {
        var users = routes.MapGroup("/admin/users").WithTags("Admin");

        users.MapPost("/search", async (SearchUsers query, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<PagedResult<UserListItem>, Error>>(query, ct)).ToHttpResult(TypedResults.Ok))
            .AllowedWhileReadOnly()
            .Produces<PagedResult<UserListItem>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        users.MapPost("/counts", async (GetUserChipCounts query, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<UserChipCounts, Error>>(query, ct)).ToHttpResult(TypedResults.Ok))
            .AllowedWhileReadOnly()
            .Produces<UserChipCounts>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        users.MapGet("/{id:guid}", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<UserDetail, Error>>(new GetUser(id), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<UserDetail>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        MapAccountCommand(users, HttpMethods.Post, "/{id:guid}/lock", guard: true, id => new LockUser(id));
        MapAccountCommand(users, HttpMethods.Post, "/{id:guid}/unlock", guard: false, id => new UnlockUser(id));
        MapAccountCommand<ReasonRequest>(users, HttpMethods.Post, "/{id:guid}/ban", guard: true, (id, r) => new BanUser(id, r?.Reason));
        MapAccountCommand<ReasonRequest>(users, HttpMethods.Post, "/{id:guid}/unban", guard: false, (id, r) => new UnbanUser(id, r?.Reason));
        MapAccountCommand<UserNameRequest>(users, HttpMethods.Put, "/{id:guid}/username", guard: false, (id, r) => new ChangeUserName(id, r?.UserName));
        MapAccountCommand<EmailRequest>(users, HttpMethods.Put, "/{id:guid}/email", guard: true, (id, r) => new ChangeEmail(id, r?.Email), sensitive: "users.email");
        MapAccountCommand<PasswordRequest>(users, HttpMethods.Put, "/{id:guid}/password", guard: false, (id, r) => new SetUserPassword(id, r?.Password), sensitive: "users.password");
        MapAccountCommand<EmailRequest>(users, HttpMethods.Post, "/{id:guid}/reactivate", guard: false, (id, r) => new ReactivateWithEmail(id, r?.Email));

        users.MapPut("/{id:guid}/roles/{role}", (Guid id, string role, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                RunAsync(gate, id, guard: false, () => bus.InvokeAsync<Result<Unit, Error>>(new GrantRole(id, role), ct), ct))
            .SensitiveAdminFunction("users.role.admin.grant")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        users.MapDelete("/{id:guid}/roles/{role}", (Guid id, string role, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                RunAsync(gate, id, guard: true, () => bus.InvokeAsync<Result<Unit, Error>>(new RevokeRole(id, role), ct), ct))
            .SensitiveAdminFunction("users.role.admin.revoke")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        var settings = routes.MapGroup("/admin/settings").WithTags("Admin");
        settings.MapGet("/", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<SystemSettingsDto, Error>>(new GetSystemSettings(), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<SystemSettingsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);
        settings.MapPut("/", async (SystemSettingsRequest request, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync(
                    "settings",
                    () => bus.InvokeAsync<Result<SystemSettingsDto, Error>>(new SaveSystemSettings(request.Version, request.ToValues()), ct),
                    ct)).ToHttpResult(TypedResults.Ok))
            .SensitiveAdminFunction("settings.weakening")
            .Produces<SystemSettingsDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // S1: what everyone may know before signing in (the read-only band, the offered languages).
        routes.MapGet("/system/status", async (IMessageBus bus, IWebHostEnvironment environment, BuildInfo build, IConfiguration configuration, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<SystemStatusDto, Error>>(new GetSystemStatus(), ct))
                .ToHttpResult(status => TypedResults.Ok(status with { UiBuild = SpaHosting.ReadUiBuild(environment), Version = build.Version, Commit = build.Commit, BuiltOn = build.BuiltOn, EnvironmentName = EnvironmentLabel.From(configuration[EnvironmentLabel.Key]), ManualUrl = ManualLink.Resolve(configuration[ManualLink.Key]), ConverterUrl = ConverterLink.Resolve(configuration[ConverterLink.Key]), ConverterOpen = ConverterLink.OpenEnabled(configuration[ConverterLink.OpenKey]) })))
            .WithTags("Admin")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimits.SystemStatus)
            .Produces<SystemStatusDto>()
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        // D1: the community's comment grace time (system admin, like the storage profile); null: the system default.
        settings.MapPut("/communities/{id:guid}/comment-grace-time", async (Guid id, CommentGraceRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<CommentGraceTimeDto, Error>>(new SetCommentGraceTime(id, request.Minutes), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<CommentGraceTimeDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // S1: the event log (system admins and developers) and the Server page (developers). Both read only.
        var events = routes.MapGroup("/admin/events").WithTags("Admin");
        events.MapPost("/search", async (SearchEvents query, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<PagedResult<EventRow>, Error>>(query, ct)).ToHttpResult(TypedResults.Ok))
            .AllowedWhileReadOnly()
            .Produces<PagedResult<EventRow>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden);
        events.MapPost("/counts", async (CountEvents query, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<EventChipCounts, Error>>(query, ct)).ToHttpResult(TypedResults.Ok))
            .AllowedWhileReadOnly()
            .Produces<EventChipCounts>()
            .ProducesProblem(StatusCodes.Status403Forbidden);
        routes.MapGet("/admin/server", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<ServerInfoDto, Error>>(new GetServerInfo(), ct)).ToHttpResult(TypedResults.Ok))
            .WithTags("Admin")
            .Produces<ServerInfoDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        routes.MapGet("/admin/legacy-images", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<LegacyImagesOverviewDto, Error>>(new GetLegacyImagesOverview(), ct)).ToHttpResult(TypedResults.Ok))
            .WithTags("Admin")
            .Produces<LegacyImagesOverviewDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // D1: the draft trash. API only for now (the maintainer decides on an admin page later).
        var trash = routes.MapGroup("/admin/trash").WithTags("Admin");
        trash.MapGet("/", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<IReadOnlyList<TrashedDraftDto>, Error>>(new ListDraftTrash(), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<IReadOnlyList<TrashedDraftDto>>()
            .ProducesProblem(StatusCodes.Status403Forbidden);
        trash.MapDelete("/{id:guid}", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<Unit, Error>>(new PurgeTrashedDraft(id), ct)).ToHttpResult(_ => TypedResults.NoContent()))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return routes;
    }

    private static void MapAccountCommand(RouteGroupBuilder group, string method, string pattern, bool guard, Func<Guid, object> toCommand) =>
        Described(group.MapMethods(
            pattern,
            [method],
            (Guid id, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                RunAsync(gate, id, guard, () => bus.InvokeAsync<Result<Unit, Error>>(toCommand(id), ct), ct)),
            null);

    private static void MapAccountCommand<TBody>(
        RouteGroupBuilder group,
        string method,
        string pattern,
        bool guard,
        Func<Guid, TBody?, object> toCommand,
        string? sensitive = null)
        where TBody : class =>
        Described(
            group.MapMethods(
                pattern,
                [method],
                (Guid id, TBody? body, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                    RunAsync(gate, id, guard, () => bus.InvokeAsync<Result<Unit, Error>>(toCommand(id, body), ct), ct)),
            sensitive);

    private static void Described(RouteHandlerBuilder builder, string? sensitive) => (sensitive is null ? builder : builder.SensitiveAdminFunction(sensitive))
        .Produces(StatusCodes.Status204NoContent)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

    private static async Task<IResult> RunAsync(AccountGate gate, Guid id, bool guard, Func<Task<Result<Unit, Error>>> invoke, CancellationToken ct)
    {
        Func<Task<Result<Unit, Error>>> onAccount = () => gate.RunAsync(AccountEndpoints.AccountKey(id), invoke, ct);
        var result = guard ? await gate.RunAsync(AdminGuardKey, onAccount, ct) : await onAccount();
        return result.ToHttpResult(_ => TypedResults.NoContent());
    }
}
