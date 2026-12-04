namespace iPath.Application.Abstractions;

// Member-initialised on purpose: EF composes a filter over a projection only when it can map each member.
public sealed record UserNameRow
{
    public Guid Id { get; init; }

    public string? UserName { get; init; }
}
