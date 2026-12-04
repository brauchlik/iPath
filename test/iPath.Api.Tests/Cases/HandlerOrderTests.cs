using iPath.Application.Authorization;
using iPath.Application.Cases;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Groups;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace iPath.Api.Tests.Cases;

// X13 (H1): the ground rule "a handler never returns a failure Result after its first mutation", checked on the handler itself: the
// transaction guard would discard the change, so only the change tracker right after the handler shows the order.
public abstract class HandlerOrderTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EditDocument_RemovedCase_RefusedBeforeTheDocumentIsTouched()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Handler order");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var owner = await _factory.CreateAccountAsync("order-owner", Ct, password: null);
        var @case = await _factory.CreateCaseAsync(group.Id, owner.Id, CaseState.Removed, Ct);
        var image = await _factory.AddImageAsync(@case.Id, 0, "a.png", "image/png", null, Ct);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var authorizer = Substitute.For<IAuthorizer>();
        authorizer.AuthorizeAsync(Permission.UseContent, null, Arg.Any<CancellationToken>())
            .Returns(Result<Actor, Error>.Success(new Actor(Guid.CreateVersion7(), IsSystemAdmin: true, IsDeveloper: false, AdminOf: null)));

        var result = await EditDocumentHandler.Handle(
            new EditDocument(@case.Id, image.Id, "A new title", "A new description"),
            authorizer,
            db,
            scope.ServiceProvider.GetRequiredService<Application.Abstractions.IOperationClock>(),
            Ct);

        result.IsFailure.Should().BeTrue();
        db.ChangeTracker.Entries().Where(e => e.State != EntityState.Unchanged).Select(e => e.Metadata.ClrType.Name)
            .Should().BeEmpty("the removed case is refused before the document is edited");
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteHandlerOrderTests(SqliteApiFactory factory) : HandlerOrderTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresHandlerOrderTests(PostgresApiFactory factory) : HandlerOrderTests(factory), IClassFixture<PostgresApiFactory>;
