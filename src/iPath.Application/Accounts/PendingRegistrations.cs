using System.Linq.Expressions;
using iPath.Application.Abstractions;
using iPath.Application.Mail;
using iPath.Domain.Accounts;
using iPath.Domain.Communities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Accounts;

// REG1: a "pending registration" is derived, never stored: an account made by sign-up (not imported) that is active, has a confirmed
// address, is not locked by an admin, is no system admin and belongs to nothing yet: no community membership (any role: a ban is a membership too), no group membership and no pending
// application. An admin adds it to a community and it stops being pending. The imported accounts never are: they were not sign-ups.
public static class PendingRegistrations
{
    // The part that is the account's own columns. The lock is the one the "Active" chip uses.
    public static readonly Expression<Func<User, bool>> IsSignUpAccount = u =>
        u.Status == AccountStatus.Active && u.EmailConfirmed && u.ImportedOn == null && !(u.LockoutEnd >= User.AdminLockEnd);

    // A system admin needs no community to be useful, so is never "waiting for an administrator".
    private static IQueryable<Guid> AdminIds(IAppDbContext db) =>
        db.UserRoles.Where(ur => db.Roles.Any(r => r.Id == ur.RoleId && r.Name == Roles.Admin)).Select(ur => ur.UserId);

    private static readonly Func<User, bool> IsSignUpAccountNow = IsSignUpAccount.Compile();

    public static IQueryable<User> Where(IQueryable<User> accounts, IAppDbContext db) =>
        accounts
            .Where(IsSignUpAccount)
            .Where(u => !AdminIds(db).Contains(u.Id)
                && !db.CommunityMemberships.Any(m => m.UserId == u.Id)
                && !db.GroupMembers.Any(m => m.UserId == u.Id)
                && !db.CommunityApplications.Any(a => a.UserId == u.Id && a.Status == ApplicationStatus.Pending));

    // The accounts among these ids that are pending (the badge of a page of the list).
    public static async Task<HashSet<Guid>> AmongAsync(UserManager<User> users, IAppDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        (await Where(users.Users.AsNoTracking().Where(u => ids.Contains(u.Id)), db).Select(u => u.Id).ToListAsync(ct)).ToHashSet();

    // For an account object that may hold changes not saved yet (just confirmed): its own columns as they are, the rest from the database.
    public static async Task<bool> IsPendingAsync(IAppDbContext db, User account, CancellationToken ct) =>
        IsSignUpAccountNow(account)
        && !await AdminIds(db).AnyAsync(id => id == account.Id, ct)
        && !await db.CommunityMemberships.AnyAsync(m => m.UserId == account.Id, ct)
        && !await db.GroupMembers.AnyAsync(m => m.UserId == account.Id, ct)
        && !await db.CommunityApplications.AnyAsync(a => a.UserId == account.Id && a.Status == ApplicationStatus.Pending, ct);
}

// "New registration to review": a system alert like the application one, so only a notice and the link to the pending list, never who signed up.
// To the system admins who can act; at most one per hour for the whole system. The cap is read from the mail rows (any alert queued in the last
// hour), so it needs no stored state; it is exact only because every caller runs under the one turn of the account gate (confirm-email, external sign-up).
internal static class PendingRegistrationAlerts
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    // Called when an account may have just become pending (its address was confirmed, or a Google/OIDC account was created).
    public static async Task HandOnAsync(
        IAppDbContext db,
        UserManager<User> users,
        IMailQueue mail,
        AccountSettings settings,
        User account,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (!await PendingRegistrations.IsPendingAsync(db, account, ct))
        {
            return;
        }

        var since = now - Interval;
        if (await db.MailMessages.AnyAsync(m => m.TemplateName == NewRegistrationAlertMail.TemplateName && m.CreatedOn > since, ct))
        {
            return;
        }

        var recipients = (await users.GetUsersInRoleAsync(Roles.Admin)).Where(u => u.CanAct).OrderBy(u => u.Id);
        foreach (var recipient in recipients)
        {
            mail.EnqueueValidated(recipient.Email, new NewRegistrationAlertMail(settings.PendingRegistrationsLink));
        }
    }
}

// Content-free by design: the link is the only input.
public sealed record NewRegistrationAlertMail(string Link) : IMailModel
{
    public static string TemplateName => "NewRegistrationAlert";
}
