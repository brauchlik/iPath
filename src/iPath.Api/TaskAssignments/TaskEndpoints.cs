using iPath.Api.Http;
using iPath.Api.Security;
using iPath.Application.Abstractions;
using iPath.Application.TaskAssignments;
using iPath.Domain.Common;
using Wolverine;

namespace iPath.Api.TaskAssignments;

public sealed record AssignTaskRequest(string? Type, Guid? AssigneeId, bool? Direct, string? Note, DateTimeOffset? Deadline);

public sealed record FollowUpRequest(string? Note);

public sealed record TaskReasonRequest(string? Reason);

// TASK1a: tasks that ask one person to review a case or add its follow-up. Cookie sessions only except MOB8: my tasks, the waiting count and accept, decline and return are marked for devices
// (the phone app); everything else carries no device or API-token mark (deny by default). The commands of one case take turns (the gate), so "one open task per case and type" is checked on settled data. A case the
// caller does not see answers 404 like one that does not exist; the rule table is in the TASK1a report (project archive).
public static class TaskEndpoints
{
    private static string CaseKey(Guid caseId) => $"task-case:{caseId}";

    public static IEndpointRouteBuilder MapTaskEndpoints(this IEndpointRouteBuilder routes)
    {
        // Starting a task on a case.
        routes.MapPost("/cases/{id:guid}/tasks", async (Guid id, AssignTaskRequest request, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync(CaseKey(id), () => bus.InvokeAsync<Result<TaskDto, Error>>(
                    new AssignTask(id, request.Type, request.AssigneeId, request.Direct ?? false, request.Note, request.Deadline), ct), ct))
                    .ToHttpResult(dto => TypedResults.Created($"/api/tasks/{dto.Id}", dto)))
            .WithTags("Tasks")
            .Produces<TaskDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        routes.MapPost("/cases/{id:guid}/tasks/take", async (Guid id, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync(CaseKey(id), () => bus.InvokeAsync<Result<TaskDto, Error>>(new TakeCase(id), ct), ct))
                    .ToHttpResult(dto => TypedResults.Created($"/api/tasks/{dto.Id}", dto)))
            .WithTags("Tasks")
            .Produces<TaskDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        routes.MapPost("/cases/{id:guid}/tasks/follow-up", async (Guid id, FollowUpRequest request, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync(CaseKey(id), () => bus.InvokeAsync<Result<TaskDto, Error>>(new RequestFollowUp(id, request.Note), ct), ct))
                    .ToHttpResult(dto => TypedResults.Created($"/api/tasks/{dto.Id}", dto)))
            .WithTags("Tasks")
            .Produces<TaskDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // The people the dialog can offer for a review of this case (the ranking of the automatic assignment, plus the group's moderators).
        routes.MapGet("/cases/{id:guid}/task-candidates", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<TaskCandidatesDto, Error>>(new GetTaskCandidates(id), ct)).ToHttpResult(TypedResults.Ok))
            .WithTags("Tasks")
            .Produces<TaskCandidatesDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        var tasks = routes.MapGroup("/tasks").WithTags("Tasks");

        tasks.MapGet("/mine", async (string? tab, int? page, int? pageSize, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<MyTasksDto, Error>>(new GetMyTasks(tab, page ?? 1, pageSize ?? 25), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForDevices()
            .Produces<MyTasksDto>()
            .ProducesValidationProblem();

        tasks.MapGet("/waiting-count", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<WaitingTasksDto, Error>>(new GetWaitingTaskCount(), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForDevices()
            .Produces<WaitingTasksDto>();

        tasks.MapPost("/{id:guid}/accept", (Guid id, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
            ActionAsync(id, bus, gate, new AcceptTask(id), ct))
            .AllowedForDevices()
            .Produces<TaskDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        tasks.MapPost("/{id:guid}/decline", (Guid id, TaskReasonRequest? request, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
            ActionAsync(id, bus, gate, new DeclineTask(id, request?.Reason), ct))
            .AllowedForDevices()
            .Produces<TaskDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        tasks.MapPost("/{id:guid}/return", (Guid id, TaskReasonRequest? request, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
            ActionAsync(id, bus, gate, new ReturnTask(id, request?.Reason), ct))
            .AllowedForDevices()
            .Produces<TaskDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        tasks.MapPost("/{id:guid}/complete", (Guid id, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
            ActionAsync(id, bus, gate, new CompleteTask(id), ct))
            .Produces<TaskDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        tasks.MapPost("/{id:guid}/cancel", (Guid id, TaskReasonRequest? request, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
            ActionAsync(id, bus, gate, new CancelTask(id, request?.Reason), ct))
            .Produces<TaskDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // The group's task desk for its moderators.
        routes.MapGet("/groups/{id:guid}/tasks", async (Guid id, string? view, int? page, int? pageSize, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<PagedResult<TaskRowDto>, Error>>(new GetGroupTasks(id, view, page ?? 1, pageSize ?? 25), ct)).ToHttpResult(TypedResults.Ok))
            .WithTags("Tasks")
            .Produces<PagedResult<TaskRowDto>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return routes;
    }

    // The case of the task is not known before the handler reads the task, so the gate key is the task's own: actions on one task take turns
    // (two answers at once meet the state table, not the concurrency token).
    private static async Task<IResult> ActionAsync(Guid taskId, IMessageBus bus, AccountGate gate, object command, CancellationToken ct) =>
        (await gate.RunAsync($"task:{taskId}", () => bus.InvokeAsync<Result<TaskDto, Error>>(command, ct), ct)).ToHttpResult(TypedResults.Ok);
}
