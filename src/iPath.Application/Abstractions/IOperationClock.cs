namespace iPath.Application.Abstractions;

// The time of the current unit of work. It is read once per DI scope (one message), so the handler's response,
// the audit fields written on save and the domain events of that message all carry the same timestamp.
public interface IOperationClock
{
    DateTimeOffset UtcNow { get; }
}
