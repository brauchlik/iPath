using iPath.Api.Tests.Infrastructure;
using iPath.Domain.Cases;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Cases;

// VIEW1: the comment's view is one optional json column. Break checks (each turns a test red): map the property as a required
// one; give the comment a default instead of null; store the thumbnail outside the json.
public abstract class CommentViewStorageTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Comment_View_RoundTripsWithItsThumbnail()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var owner = await _factory.CreateCaseAsync(group, scene.Ids[D1Role.Owner], CaseState.Published, Ct);
        var image = await _factory.AddSlideAsync(owner.Id, WsiContent.PlainZip(), Ct);
        var view = new ViewRegion { X = 0.125, Y = 0.25, Width = 0.5, Height = 0.0000125, Thumbnail = "/9j/4AAQSkZJRgAB" };
        var comment = Comment.Post(Guid.CreateVersion7(), owner.Id, image.Id, scene.Ids[D1Role.Owner], "Here", _factory.Time.GetUtcNow(), TimeSpan.Zero, view: view, documentKind: CaseDocumentKind.Wsi).Value;
        await _factory.SaveAsync(db => db.Comments.Add(comment), Ct);

        var loaded = await _factory.WithDbContextAsync(db => db.Comments.AsNoTracking().SingleAsync(c => c.Id == comment.Id, Ct));

        loaded.View.Should().Be(view);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Comment_WithoutView_ReadsBackNullAndTheColumnIsNull()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var owner = await _factory.CreateCaseAsync(group, scene.Ids[D1Role.Owner], CaseState.Published, Ct);
        var comment = await _factory.AddCommentAsync(owner.Id, scene.Ids[D1Role.Owner], "Plain", _factory.Time.GetUtcNow(), Ct);

        var loaded = await _factory.WithDbContextAsync(db => db.Comments.AsNoTracking().SingleAsync(c => c.Id == comment.Id, Ct));
        var nulls = await _factory.WithDbContextAsync(db => db.Comments.Where(c => c.Id == comment.Id && c.View == null).CountAsync(Ct));

        loaded.View.Should().BeNull();
        nulls.Should().Be(1);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteCommentViewStorageTests(SqliteApiFactory factory) : CommentViewStorageTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresCommentViewStorageTests(PostgresApiFactory factory) : CommentViewStorageTests(factory), IClassFixture<PostgresApiFactory>;
