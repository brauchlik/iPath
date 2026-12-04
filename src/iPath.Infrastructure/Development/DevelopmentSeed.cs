using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using iPath.Domain.Communities;
using iPath.Infrastructure.Identity;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Development;

public sealed record DevelopmentSeedRequest(string? Email, string? UserName, string? Password, string Operator);

// Created and Skipped: one line each, for the console (never the password). Failure: why nothing was changed.
public sealed record DevelopmentSeedReport(IReadOnlyList<string> Created, IReadOnlyList<string> Skipped, string? Failure = null)
{
    public bool Succeeded => Failure is null;

    public static DevelopmentSeedReport Failed(string reason) => new([], [], reason);
}

// The host's seed-dev command: a usable local system from an empty database (a confirmed admin with the roles Admin and
// Developer, the default community "iPath" open for registration, general and community terms v1). Maintenance code like RoleBootstrap, through the
// domain and Identity, saved once, so everything lands in one transaction with its audit entries. Whatever is already
// there is left alone, so a second run changes nothing. The Development-only rule is the command's: this service is
// also run by the tests, whose host is not Development.
public sealed class DevelopmentSeed(
    AppDbContext db,
    UserManager<User> users,
    IOperationClock clock,
    ILogger<DevelopmentSeed> logger)
{
    public const string CommunityName = "iPath";
    public const string CommunitySlug = "ipath";
    public const string AdminFirstName = "Development";
    public const string AdminFamilyName = "Admin";

    public const string GeneralTermsText =
        "# General terms of use (development placeholder)\n\nWritten by `seed-dev` for a local development system. These are not iPath's terms.";

    public const string CommunityTermsText =
        "# iPath community terms (development placeholder)\n\nWritten by `seed-dev` for a local development system. These are not iPath's terms.";

    public const string PortalText = "A development community, created by `seed-dev`.";

    public async Task<DevelopmentSeedReport> RunAsync(DevelopmentSeedRequest request, CancellationToken ct)
    {
        var email = AccountRules.ValidEmail(request.Email);
        if (email.IsFailure)
        {
            return DevelopmentSeedReport.Failed("Seed:Admin:Email is not a valid address; nothing changed.");
        }

        var created = new List<string>();
        var skipped = new List<string>();
        var now = clock.UtcNow;

        // Everything is checked before anything is changed.
        var admin = await users.FindByEmailAsync(email.Value);
        User? newAdmin = null;
        if (admin is not null)
        {
            if (await UnusableAsync(admin) is { } unusable)
            {
                return DevelopmentSeedReport.Failed(
                    $"An account with the Seed:Admin:Email address exists but cannot be used as the development admin ({unusable}); it was left alone and nothing changed.");
            }
        }
        else
        {
            var check = await NewAdminAsync(request, email.Value, now);
            if (check.Failure is { } failure)
            {
                return DevelopmentSeedReport.Failed(failure);
            }

            newAdmin = check.User;
        }

        var community = await db.Communities.SingleOrDefaultAsync(c => c.Slug == CommunitySlug, ct);
        if (community is null && await db.Communities.AnyAsync(c => c.NormalizedName == Community.Normalize(CommunityName), ct))
        {
            return DevelopmentSeedReport.Failed($"Another community is named \"{CommunityName}\" (with another slug); nothing changed.");
        }

        var settings = await db.SystemSettings.SingleOrDefaultAsync(ct);
        var generalTerms = await CurrentTermsAsync(null, ct);
        var communityTerms = community is null ? null : await CurrentTermsAsync(community.Id, ct);

        if (community is null)
        {
            community = Community.Create(
                Guid.CreateVersion7(now),
                new CommunityValues(CommunityName, "Created by seed-dev.", CommunitySlug, PortalText, AcceptsRegistrations: true),
                now).Value;
            db.Communities.Add(community);
            created.Add($"Community \"{CommunityName}\" (slug {CommunitySlug}), accepts registrations.");
        }
        else
        {
            skipped.Add($"Community with slug {CommunitySlug} exists (accepts registrations: {community.AcceptsRegistrations}); left alone.");
        }

        if (settings?.DefaultCommunityId is null)
        {
            if (settings is null)
            {
                settings = SystemSettings.CreateDefaults();
                db.SystemSettings.Add(settings);
            }

            settings.SetDefaultCommunity(community.Id, now);
            created.Add($"Default community: \"{community.Name}\".");
        }
        else if (settings.DefaultCommunityId == community.Id)
        {
            skipped.Add($"\"{community.Name}\" is the default community already.");
        }
        else
        {
            skipped.Add("Another community is the default community; left alone.");
        }

        if (generalTerms is null)
        {
            generalTerms = TermsVersion.Create(Guid.CreateVersion7(now), null, 1, GeneralTermsText, now).Value;
            db.TermsVersions.Add(generalTerms);
            created.Add("General terms v1 (development placeholder).");
        }
        else
        {
            skipped.Add($"General terms exist (current version {generalTerms.Version}); left alone.");
        }

        if (communityTerms is null)
        {
            db.TermsVersions.Add(TermsVersion.Create(Guid.CreateVersion7(now), community.Id, 1, CommunityTermsText, now).Value);
            created.Add($"Community terms v1 for \"{community.Name}\" (development placeholder).");
        }
        else
        {
            skipped.Add($"Community terms for \"{community.Name}\" exist (current version {communityTerms.Version}); left alone.");
        }

        if (newAdmin is not null)
        {
            await AddAdminAsync(newAdmin, request, generalTerms, now);
            created.Add($"Admin account {newAdmin.UserName} <{newAdmin.Email}>: roles Admin and Developer, address confirmed, general terms accepted.");
        }
        else if (admin is not null)
        {
            skipped.Add(await users.IsInRoleAsync(admin, Roles.Developer)
                ? $"Admin account {admin.UserName} <{admin.Email}> exists; left alone."
                : $"Admin account {admin.UserName} <{admin.Email}> exists without the Developer role; left alone. To add it: grant-role {admin.Email} Developer");
        }

        if (created.Count > 0)
        {
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // A unique index (or a concurrency check) caught a parallel run that saved first. One save, so nothing of
                // this run was written.
                return DevelopmentSeedReport.Failed("Another seed run (or another change) was faster; nothing changed. Run seed-dev again.");
            }

            logger.LogInformation("Development seed created {Count} items", created.Count);
        }

        return new DevelopmentSeedReport(created, skipped);
    }

    private async Task<(User? User, string? Failure)> NewAdminAsync(DevelopmentSeedRequest request, string email, DateTimeOffset now)
    {
        var userName = AccountRules.ValidUserName(request.UserName);
        if (userName.IsFailure)
        {
            return (null, "Seed:Admin:UserName is not a valid user name; nothing changed.");
        }

        if (await users.FindByNameAsync(userName.Value) is not null)
        {
            return (null, "Another account has the Seed:Admin:UserName name; nothing changed.");
        }

        if (string.IsNullOrEmpty(request.Password))
        {
            return (null, "Seed:Admin:Password is not set; nothing changed.");
        }

        // Confirmed the way the confirm link does it, so the audit has its EmailConfirmed entry like any other account.
        var user = User.Register(Guid.CreateVersion7(now), userName.Value, email, RegistrationMethods.EmailAndPassword, emailVerified: false, now);
        user.ConfirmEmail(now);
        foreach (var validator in users.PasswordValidators)
        {
            if (!(await validator.ValidateAsync(users, user, request.Password)).Succeeded)
            {
                return (null, "Seed:Admin:Password does not meet the password rules; nothing changed.");
            }
        }

        return (user, null);
    }

    private async Task AddAdminAsync(User user, DevelopmentSeedRequest request, TermsVersion generalTerms, DateTimeOffset now)
    {
        Succeeded(await users.CreateAsync(user, request.Password!), "Creating the development admin");
        Succeeded(await users.AddToRoleAsync(user, Roles.User), "Adding the User role");
        Succeeded(await users.AddToRoleAsync(user, Roles.Admin), "Adding the Admin role");
        Succeeded(await users.AddToRoleAsync(user, Roles.Developer), "Adding the Developer role");
        user.RoleWasGranted(Roles.Admin, now, RoleBootstrap.Via, request.Operator);
        user.RoleWasGranted(Roles.Developer, now, RoleBootstrap.Via, request.Operator);
        db.UserProfiles.Add(UserProfile.Create(user.Id, AdminFirstName, AdminFamilyName).Value);
        db.TermsAcceptances.Add(TermsAcceptance.Record(Guid.CreateVersion7(now), user.Id, generalTerms, now));
        user.GeneralTermsWereAccepted();
    }

    // The account the seed would have created, or why an existing one is not that: an Admin who can act (the
    // authorizer's rule), signs in with a password, and is not held back by the terms gate (the seed makes sure
    // general terms exist).
    private async Task<string?> UnusableAsync(User user)
    {
        var reasons = new List<string>();
        if (!await users.IsInRoleAsync(user, Roles.Admin))
        {
            reasons.Add("not an Admin");
        }

        if (user.ActRefusal() is { } refusal)
        {
            reasons.Add($"cannot act: {refusal.Code}");
        }

        if (!await users.HasPasswordAsync(user))
        {
            reasons.Add("no password");
        }

        if (user.MustAcceptTerms)
        {
            reasons.Add("must accept the general terms");
        }

        return reasons.Count == 0 ? null : string.Join(", ", reasons);
    }

    // Checked before anything changed, so a failure here is a bug or a concurrent change: it throws, nothing is saved.
    private static void Succeeded(IdentityResult result, string operation)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException($"{operation} failed: {string.Join(", ", result.Errors.Select(e => e.Code))}.");
        }
    }

    private Task<TermsVersion?> CurrentTermsAsync(Guid? communityId, CancellationToken ct)
    {
        var scope = TermsVersion.ScopeKeyOf(communityId);
        return db.TermsVersions.Where(t => t.ScopeKey == scope).OrderByDescending(t => t.Version).FirstOrDefaultAsync(ct);
    }
}
