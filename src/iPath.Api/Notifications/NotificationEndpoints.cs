using iPath.Api.Http;
using iPath.Api.Security;
using iPath.Application.Abstractions;
using iPath.Application.Notifications;
using iPath.Domain.Common;
using Wolverine;

namespace iPath.Api.Notifications;

public sealed record MessageRequest(string? Text, Guid? CaseId = null);

public sealed record NotificationSettingsRequest(string[]? BodySiteCodes, bool? EmailTaskAlerts = null, string[]? CaseTypes = null, string? MailLanguage = null, bool? EmailNewCases = null, bool? EmailUnreadMessages = null, bool? EmailIncludesCaseContent = null);

public sealed record GroupSubscriptionRequest(NotificationSourcesDto? Sources, bool? UseProfileFilter, string[]? FilterCodes, bool? DailySummary, string[]? CaseTypes = null, bool? MailUsesProfile = null, bool? ContentUsesProfile = null);

// N1a and N1b: the bell (the caller's own notifications only; another owner's id answers 404) and "Send message" on the person card.
public static class NotificationEndpoints
{
    public static IEndpointRouteBuilder MapNotificationEndpoints(this IEndpointRouteBuilder routes)
    {
        var notifications = routes.MapGroup("/notifications").WithTags("Notifications");

        notifications.MapGet("/", async (NotificationFilter? filter, string? cursor, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<NotificationPageDto, Error>>(new GetNotifications(filter ?? NotificationFilter.All, cursor), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForDevices()
            .Produces<NotificationPageDto>()
            .ProducesValidationProblem();

        // N1b: the live bell (server-sent events); the poll of unread-count stays as the fallback.
        notifications.MapGet("/stream", NotificationStream.RunAsync)
            .RequireRateLimiting(RateLimits.NotificationStream)
            .AllowedForDevices()
            .Produces(StatusCodes.Status200OK, contentType: "text/event-stream")
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        notifications.MapGet("/unread-count", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<UnreadCountDto, Error>>(new GetUnreadNotificationCount(), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForDevices()
            .Produces<UnreadCountDto>();

        notifications.MapPost("/{id:guid}/read", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<Unit, Error>>(new MarkNotificationRead(id), ct)).ToHttpResult(_ => TypedResults.NoContent()))
            .AllowedForDevices()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        notifications.MapPost("/read-all", async (NotificationFilter? filter, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<Unit, Error>>(new MarkAllNotificationsRead(filter ?? NotificationFilter.All), ct)).ToHttpResult(_ => TypedResults.NoContent()))
            .AllowedForDevices()
            .Produces(StatusCodes.Status204NoContent);

        notifications.MapDelete("/{id:guid}", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<Unit, Error>>(new DeleteNotification(id), ct)).ToHttpResult(_ => TypedResults.NoContent()))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        routes.MapPost("/users/{id:guid}/messages", async (Guid id, MessageRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<Unit, Error>>(new SendMessage(id, request.Text, request.CaseId), ct)).ToHttpResult(_ => TypedResults.NoContent()))
            .WithTags("Users")
            .RequireRateLimiting(RateLimits.Message)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        // NOTIF1: the caller's own settings; no route names another person. Cookie sessions only (not marked for devices or API tokens).
        routes.MapGet("/users/me/notification-settings", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<NotificationSettingsDto, Error>>(new GetMyNotificationSettings(), ct)).ToHttpResult(TypedResults.Ok))
            .WithTags("Notifications")
            .Produces<NotificationSettingsDto>();

        routes.MapPut("/users/me/notification-settings", async (NotificationSettingsRequest request, ICurrentUser currentUser, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync($"account:{currentUser.AccountId}", () => bus.InvokeAsync<Result<NotificationSettingsDto, Error>>(new SetMyNotificationSettings(request.BodySiteCodes, request.EmailTaskAlerts, request.CaseTypes, request.MailLanguage, request.EmailNewCases, request.EmailUnreadMessages, request.EmailIncludesCaseContent), ct), ct))
                    .ToHttpResult(TypedResults.Ok))
            .WithTags("Notifications")
            .Produces<NotificationSettingsDto>()
            .ProducesValidationProblem();

        routes.MapGet("/users/me/group-subscriptions", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<IReadOnlyList<GroupSubscriptionDto>, Error>>(new ListMyGroupSubscriptions(), ct)).ToHttpResult(TypedResults.Ok))
            .WithTags("Notifications")
            .Produces<IReadOnlyList<GroupSubscriptionDto>>();

        routes.MapPut("/groups/{id:guid}/subscription", async (Guid id, GroupSubscriptionRequest request, ICurrentUser currentUser, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync($"account:{currentUser.AccountId}", () => bus.InvokeAsync<Result<GroupSubscriptionDto, Error>>(
                    new SetGroupSubscription(id, request.Sources, request.UseProfileFilter, request.FilterCodes, request.DailySummary, request.CaseTypes, request.MailUsesProfile, request.ContentUsesProfile), ct), ct))
                    .ToHttpResult(TypedResults.Ok))
            .WithTags("Notifications")
            .Produces<GroupSubscriptionDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound);

        routes.MapDelete("/groups/{id:guid}/subscription", async (Guid id, ICurrentUser currentUser, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync($"account:{currentUser.AccountId}", () => bus.InvokeAsync<Result<Unit, Error>>(new ResetGroupSubscription(id), ct), ct))
                    .ToHttpResult(_ => TypedResults.NoContent()))
            .WithTags("Notifications")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return routes;
    }
}
