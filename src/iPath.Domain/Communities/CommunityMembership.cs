using System.Globalization;
using System.Text;
using iPath.Domain.Common;

namespace iPath.Domain.Communities;

public enum CommunityRole
{
    Member,
    Admin,
    Banned,
}

// A user's membership in one community; at most one per user and community (unique index).
public sealed class CommunityMembership : AuditableEntity
{
    private CommunityMembership(Guid id, Guid communityId, Guid userId, CommunityRole role) : base(id)
    {
        CommunityId = communityId;
        UserId = userId;
        Role = role;
    }

    public Guid CommunityId { get; private set; }

    public Guid UserId { get; private set; }

    public CommunityRole Role { get; private set; }

    // Only while Banned.
    public string? BanReason { get; private set; }

    public static Result<string, Error> CleanBanReason(string? reason)
    {
        var kept = new string((reason ?? string.Empty)
            .Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format)
            .ToArray());
        var cleaned = kept.Trim().Normalize(NormalizationForm.FormC);
        if (cleaned.Length == 0)
        {
            return CommunityErrors.BanReasonRequired;
        }

        return cleaned.Length > BanReasonMaxLength ? CommunityErrors.BanReasonLength : cleaned;
    }

    public const int BanReasonMaxLength = 500;

    public static Result<CommunityMembership, Error> Create(Guid id, Guid communityId, Guid userId, CommunityRole role, string? banReason, DateTimeOffset now)
    {
        var reason = ReasonFor(role, banReason);
        if (reason.IsFailure)
        {
            return reason.Error;
        }

        var membership = new CommunityMembership(id, communityId, userId, role) { BanReason = reason.Value };
        if (role == CommunityRole.Banned)
        {
            membership.Raise(new MemberBanned(communityId, userId, now));
        }
        else
        {
            membership.Raise(new MemberAdded(communityId, userId, role, now));
        }

        return membership;
    }

    public static Error? Check(CommunityRole role, string? banReason) =>
        ReasonFor(role, banReason) is { IsFailure: true } failed ? failed.Error : null;

    private static Result<string?, Error> ReasonFor(CommunityRole role, string? banReason)
    {
        if (!Enum.IsDefined(role))
        {
            return CommunityErrors.UnknownRole;
        }

        if (role != CommunityRole.Banned)
        {
            return (string?)null;
        }

        var cleaned = CleanBanReason(banReason);
        return cleaned.IsFailure ? cleaned.Error : cleaned.Value;
    }

    public static CommunityMembership Add(Guid id, Guid communityId, Guid userId, CommunityRole role, DateTimeOffset now)
    {
        var membership = new CommunityMembership(id, communityId, userId, role);
        membership.Raise(new MemberAdded(communityId, userId, role, now));
        return membership;
    }

    // I1, the structure import's rebuild from the groups: always a plain member, no event (one audit entry per run).
    public static CommunityMembership Import(Guid id, Guid communityId, Guid userId) => new(id, communityId, userId, CommunityRole.Member);

    public Result<Unit, Error> ChangeRole(CommunityRole role, string? banReason, DateTimeOffset now)
    {
        var reason = ReasonFor(role, banReason);
        if (reason.IsFailure)
        {
            return reason.Error;
        }

        if (role == Role && reason.Value == BanReason)
        {
            return Unit.Value;
        }

        if (role == Role && role == CommunityRole.Banned)
        {
            Raise(new MemberBanReasonChanged(CommunityId, UserId, now));
        }

        var old = Role;
        if (role != old)
        {
            Raise(new MemberRoleChanged(CommunityId, UserId, old, role, now));
            if (role == CommunityRole.Banned)
            {
                Raise(new MemberBanned(CommunityId, UserId, now));
            }
            else if (old == CommunityRole.Banned)
            {
                Raise(new MemberUnbanned(CommunityId, UserId, now));
            }
        }

        Role = role;
        BanReason = reason.Value;
        return Unit.Value;
    }

    // Records the removal; the caller deletes the row in the same unit of work.
    public void Remove(DateTimeOffset now)
    {
        Raise(new MemberRemoved(CommunityId, UserId, Role, now));
        if (Role == CommunityRole.Banned)
        {
            Raise(new MemberUnbanned(CommunityId, UserId, now));
        }
    }
}
