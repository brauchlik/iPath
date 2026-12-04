using FluentAssertions;
using iPath.Domain.Cases;

namespace iPath.Domain.Tests.Cases;

// K1a: the domain guards of a tombstone, on their own (the handlers check first; these pin the second line).
public sealed class CommentTombstoneTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);

    private static Comment Tombstone()
    {
        var comment = Comment.Post(Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), "Secret text", Now, TimeSpan.FromMinutes(15)).Value;
        comment.Remove(CommentRemover.Author, Now).IsSuccess.Should().BeTrue();
        return comment;
    }

    [Fact(Timeout = 30_000)]
    public void Edit_OnATombstone_ReturnsRemovedAndKeepsTheTextEmpty()
    {
        var comment = Tombstone();

        var result = comment.Edit("Back again", Now);

        (result.IsFailure, result.Error, comment.Text).Should().Be((true, CaseErrors.CommentRemoved, string.Empty));
    }

    [Fact(Timeout = 30_000)]
    public void Lock_OnATombstone_ReturnsRemoved()
    {
        var comment = Tombstone();

        var result = comment.Lock(Now);

        (result.IsFailure, result.Error, comment.LockedAt).Should().Be((true, CaseErrors.CommentRemoved, (DateTimeOffset?)null));
    }

    [Fact(Timeout = 30_000)]
    public void Remove_OnATombstone_ReturnsRemovedAndChangesNothing()
    {
        var comment = Tombstone();

        var result = comment.Remove(CommentRemover.Manager, Now.AddHours(1));

        (result.IsFailure, result.Error, comment.RemovedBy, comment.RemovedOn).Should().Be((true, CaseErrors.CommentRemoved, (CommentRemover?)CommentRemover.Author, (DateTimeOffset?)Now));
    }

    [Fact(Timeout = 30_000)]
    public void Remove_RaisesOneEventWithoutAnyText()
    {
        var comment = Comment.Post(Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), "Secret text", Now, TimeSpan.Zero).Value;
        comment.ClearDomainEvents();

        comment.Remove(CommentRemover.Manager, Now);

        comment.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<CommentRemoved>();
        comment.DomainEvents.Single().ToString().Should().NotContain("Secret");
    }
}
