using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Communities;
using iPath.Application.Groups;
using iPath.Domain.Accounts;
using iPath.Domain.Content;
using Microsoft.AspNetCore.Identity;

namespace iPath.Application.Content;

// Who is reading the news: nobody signed in (also an account that cannot act: locked, banned, terms not accepted), a
// signed-in account, or a system admin who sees everything.
public sealed record NewsViewer(Guid? UserId, bool SeesAll)
{
    public static readonly NewsViewer Anonymous = new(null, false);
}

// CT1 rule V: the one audience filter. Every read of news starts from For(); there is no second path.
//   anonymous: Public news without a community.
//   signed in: news without a community, and the news of the communities the viewer is an effective member of (a member
//              or admin row that is not Banned).
//   system admin: everything.
// A community decides on its own, whatever the audience says, so a Public item with a community (refused on write)
// would still not reach an anonymous or a non-member viewer.
public static class NewsVisibility
{
    // An account that must accept the (new) terms first is held back by the terms gate everywhere else, so it reads as anonymous here too:
    // the content endpoints are anonymous ones, which the gate middleware skips.
    public static async Task<NewsViewer> ViewerAsync(IAuthorizer authorizer, UserManager<User> users, IAppDbContext db, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return NewsViewer.Anonymous;
        }

        var user = await users.FindByIdAsync(actor.Value.UserId.ToString());
        return user is null || await TermsGate.RefusalAsync(user, db, ct) is not null
            ? NewsViewer.Anonymous
            : new NewsViewer(actor.Value.UserId, actor.Value.IsSystemAdmin);
    }

    public static IQueryable<News> For(IAppDbContext db, NewsViewer viewer)
    {
        if (viewer.SeesAll)
        {
            return db.News;
        }

        if (viewer.UserId is not { } userId)
        {
            return db.News.Where(n => n.CommunityId == null && n.Audience == NewsAudience.Public);
        }

        var communities = EffectiveMembers.CommunityIdsOf(db, userId);
        return db.News.Where(n => n.CommunityId == null || communities.Contains(n.CommunityId.Value));
    }
}
