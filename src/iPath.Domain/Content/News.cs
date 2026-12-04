using iPath.Domain.Common;

namespace iPath.Domain.Content;

public enum NewsAudience
{
    Public,
    SignedIn,
}

// What a create or an edit sets. Audience null: not given.
public sealed record NewsValues(string? Title, string? Body, NewsAudience? Audience, Guid? CommunityId, bool Pinned);

// One news item (CT1). Body is Markdown, stored as typed; the browser's one renderer shows it. An item of one community is
// members only, so it is always SignedIn; the read filter (NewsVisibility) does not rely on that alone.
public sealed class News : AuditableEntity
{
    public const int TitleMaxLength = 200;
    public const int BodyMaxLength = 20_000;

    private News(Guid id, string title, string body, DateTimeOffset publishedOn, NewsAudience audience, Guid? communityId, bool pinned, Guid? authorId)
        : base(id)
    {
        Title = title;
        Body = body;
        PublishedOn = publishedOn;
        Audience = audience;
        CommunityId = communityId;
        Pinned = pinned;
        AuthorId = authorId;
    }

    public string Title { get; private set; }

    public string Body { get; private set; }

    public DateTimeOffset PublishedOn { get; private set; }

    public NewsAudience Audience { get; private set; }

    public Guid? CommunityId { get; private set; }

    public bool Pinned { get; private set; }

    public Guid? AuthorId { get; private set; }

    public string Version => VersionToken.Of(ModifiedOn);

    public static Result<NewsValues, Error> Validate(NewsValues values)
    {
        var title = DisplayText.Clean(values.Title);
        if (title is null)
        {
            return ContentErrors.NewsTitleInvalid;
        }

        if (title.Length == 0)
        {
            return ContentErrors.NewsTitleRequired;
        }

        if (title.Length > TitleMaxLength)
        {
            return ContentErrors.NewsTitleLength;
        }

        var body = MarkdownText.Clean(values.Body);
        if (body is null)
        {
            return ContentErrors.NewsBodyInvalid;
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            return ContentErrors.NewsBodyRequired;
        }

        if (body.Length > BodyMaxLength)
        {
            return ContentErrors.NewsBodyLength;
        }

        if (values.Audience is not { } audience || !Enum.IsDefined(audience))
        {
            return ContentErrors.NewsAudienceUnknown;
        }

        if (values.CommunityId is not null && audience != NewsAudience.SignedIn)
        {
            return ContentErrors.NewsCommunityNeedsSignedIn;
        }

        return values with { Title = title, Body = body };
    }

    public static News Create(Guid id, NewsValues valid, Guid? authorId, DateTimeOffset now)
    {
        var news = new News(id, valid.Title!, valid.Body!, now, valid.Audience!.Value, valid.CommunityId, valid.Pinned, authorId);
        news.Raise(new NewsChanged(id, "Created", news.Title, now));
        return news;
    }

    // True when something changed; a request that changes nothing raises nothing and leaves the version as it is.
    public bool Edit(NewsValues valid, DateTimeOffset now)
    {
        var changed = Title != valid.Title || Body != valid.Body || Audience != valid.Audience || CommunityId != valid.CommunityId || Pinned != valid.Pinned;
        if (!changed)
        {
            return false;
        }

        Title = valid.Title!;
        Body = valid.Body!;
        Audience = valid.Audience!.Value;
        CommunityId = valid.CommunityId;
        Pinned = valid.Pinned;
        Raise(new NewsChanged(Id, "Edited", Title, now));
        return true;
    }

    public void RaiseDeleted(DateTimeOffset now) => Raise(new NewsChanged(Id, "Deleted", Title, now));
}
