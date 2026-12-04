using iPath.Domain.Common;

namespace iPath.Domain.Communities;

// That a user accepted one version of the terms (general: CommunityId null). Written once per user and version; a
// changed text does not ask for a new acceptance (the maintainer, for now).
public sealed class TermsAcceptance : AuditableEntity
{
    private TermsAcceptance(Guid id, Guid userId, Guid termsVersionId, Guid? communityId, int version, DateTimeOffset acceptedOn)
        : base(id)
    {
        UserId = userId;
        TermsVersionId = termsVersionId;
        CommunityId = communityId;
        Version = version;
        AcceptedOn = acceptedOn;
    }

    public Guid UserId { get; private set; }

    public Guid TermsVersionId { get; private set; }

    public Guid? CommunityId { get; private set; }

    public int Version { get; private set; }

    public DateTimeOffset AcceptedOn { get; private set; }

    public static TermsAcceptance Record(Guid id, Guid userId, TermsVersion terms, DateTimeOffset now)
    {
        var acceptance = new TermsAcceptance(id, userId, terms.Id, terms.CommunityId, terms.Version, now);
        acceptance.Raise(new TermsAccepted(userId, terms.Id, terms.CommunityId, terms.Version, now));
        return acceptance;
    }
}
