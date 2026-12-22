using iPath.Application.Abstractions;

namespace iPath.Infrastructure.Identity;

// Outside any request (design-time tooling): every change is attributed to the system identity.
public sealed class SystemCurrentUser : ICurrentUser
{
    public string UserId => ActingUser.System;

    public Guid? AccountId => null;

    public string? SecurityStamp => null;

    public Guid? DeviceId => null;

    public Guid? ApiTokenId => null;

    public string? ApiTokenName => null;

    public Guid? UploadLinkId => null;

    public Guid? UploadLinkCaseId => null;

    public string? SessionId => null;

    public DateTimeOffset? SessionSignedInAt => null;

    public string? SessionSignInMethod => null;
}
