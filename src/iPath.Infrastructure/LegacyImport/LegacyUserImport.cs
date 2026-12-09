using System.Globalization;
using System.Text;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using iPath.Domain.Communities;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.LegacyImport;

public enum LegacyImportStage
{
    // Everything is read, planned and hashed; the write transaction is not open yet.
    BeforeTransaction,

    // The transaction is open, the imported accounts are locked and the plan was made again; nothing is written yet.
    InTransaction,
}

// ConnectionString: the legacy MySQL database; null takes "ConnectionStrings:LegacyIPath". SinceUsers (SINCE1): the legacy
// users of a partial test import; a person outside it is skipped and left as it is (an imported account is never tightened
// for it). Pause: a test seam, awaited
// at each stage of a real run, so a test can act (take an account over, move the clock) at exactly that point.
public sealed record LegacyImportRequest(
    bool DryRun,
    string StartedBy,
    string? ConnectionString = null,
    Func<LegacyImportStage, Task>? Pause = null,
    IReadOnlySet<int>? SinceUsers = null);

// The legacy user import, re-runnable until it is right, also while the app is live. Maintenance code, not a use case:
// it writes in bulk, past UserManager and per-row audit, and records one audit entry per run.
//
// I1: the old system wins, in place. An imported account is either protected (taken over: TakenOverOn, an Identity
// password or a login other than the legacy reference; KeepOnReimport; the Admin role; a community admin row) and never
// touched, or refreshable and updated in place from its legacy row (names, address, confirmed, status, ban reason,
// wrapped hash, profile), keeping its id, roles, memberships and content. The status is only ever tightened, a lockout
// never cleared. Nothing is deleted: an imported account whose legacy row is unusable stays as it is; one whose row is
// deleted or gone, or that now has no access and no content in legacy, is tightened (Active becomes Disabled, no legacy
// password).
//
// Clashes (the maintainer's rule): an email or user name (case-insensitive, NFC) goes to whoever claims it first. Accounts whose
// names do not move in this run (never imported, protected, without a usable row) claim theirs first; then the legacy
// rows claim theirs in ascending legacy id. A row whose email or user name is already claimed is skipped and claims
// nothing. A refreshable account whose row is skipped stays as it is, so its current names stay claimed; that can skip
// further rows, so the resolution repeats until no new account gets stuck. Deterministic.
//
// A real run first plans and computes every wrapped hash (the expensive part, including the check of a refreshable
// account's current hash against its legacy digest) without a transaction. Then, in one short transaction: lock the
// imported accounts (Postgres FOR UPDATE; Sqlite's transaction holds the single write lock), plan again on what is now
// there, move renamed accounts to temporary names (so two accounts can swap an address), refresh, insert, write the
// audit entry, commit. A takeover that commits before the lock is seen by the second plan and kept; one that comes after
// waits for the commit and then meets the refreshed account (its save fails on the concurrency stamp and the account
// gate runs it again). After the takeover window the rows are written expired: no legacy password, Active becomes
// Disabled.
public sealed class LegacyUserImport(
    AppDbContext db,
    IPasswordHasher<User> hasher,
    ILookupNormalizer normalizer,
    LegacyImportSettings settings,
    LegacyContentSource content,
    TimeProvider time,
    ILogger<LegacyUserImport> logger)
{
    public const int BatchSize = 500;

    // Never a valid address or user name; held only inside the import's transaction.
    private const string TemporaryNamePrefix = "#LEGACY-IMPORT-MOVE#";

    public async Task<LegacyImportReport> RunAsync(LegacyImportRequest request, CancellationToken ct)
    {
        var started = time.GetTimestamp();
        var runId = Guid.CreateVersion7(time.GetUtcNow());
        var connectionString = request.ConnectionString ?? settings.ConnectionString
            ?? throw new InvalidOperationException(
                $"'ConnectionStrings:{LegacyImportSettings.ConnectionStringName}' is not configured (user secrets or environment).");
        logger.LogInformation("Legacy user import {RunId} started ({Mode})", runId, request.DryRun ? "dry run" : "real run");

        var people = await LegacyUserSource.ReadAsync(connectionString, ct);
        var adminIds = (await LegacyUserSource.ReadAdminGroupMembersAsync(connectionString, ct)).ToHashSet();
        var withAccessOrContent = await LegacyUserSource.ReadWithAccessOrContentAsync(connectionString, ct);
        var mappings = people
            .Select(p => LegacyUserMapping.WithoutAccessOrContent(LegacyUserMapping.Map(p, content.ToUtc), withAccessOrContent))
            .Select(m => request.SinceUsers is { } sinceUsers ? LegacyUserMapping.OutsideSince(m, sinceUsers) : m)
            .ToList();
        var expired = !settings.IsOpen(time.GetUtcNow());

        Plan plan;
        Written written;
        LegacyImportReport report;
        if (request.DryRun)
        {
            plan = await PlanAsync(mappings, adminIds, expired, ct);
            written = await WriteAsync(plan, DryRunHashes(plan), Guid.Empty, Guid.Empty, expired, request.StartedBy, dryRun: true, ct);
            db.ChangeTracker.Clear();
            report = Report(runId, request.StartedBy, LegacyImportOutcome.DryRun, started, people.Count, mappings, plan, written, expired);
        }
        else
        {
            var hashes = Hashes(await PlanAsync(mappings, adminIds, expired, ct), expired, ct);
            var userRoleId = await db.Roles.Where(r => r.NormalizedName == Roles.User.ToUpperInvariant()).Select(r => r.Id).SingleAsync(ct);
            await PauseAsync(request, LegacyImportStage.BeforeTransaction);

            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await LockImportedAccountsAsync(ct);
            plan = await PlanAsync(mappings, adminIds, expired, ct);
            await PauseAsync(request, LegacyImportStage.InTransaction);
            written = await WriteAsync(plan, hashes, userRoleId, await AdminRoleIdAsync(ct), expired, request.StartedBy, dryRun: false, ct);
            report = Report(runId, request.StartedBy, LegacyImportOutcome.Imported, started, people.Count, mappings, plan, written, expired);
            db.Record(RunEvent(report));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        foreach (var duplicate in plan.Duplicates)
        {
            logger.LogInformation("Legacy user {LegacyId} skipped: {Reason}", duplicate.LegacyId, duplicate.Reason);
        }

        logger.LogInformation(
            "Legacy user import {RunId} ended as {Outcome}: {SourceRows} rows, {Imported} imported, {Updated} updated, {Unchanged} unchanged, {Kept} kept, {Orphaned} orphaned ({OrphansDisabled} disabled), {ClashKept} kept on a clash, {StatusNotRelaxed} status not relaxed, {Skipped} skipped, {Duplicates} duplicates, {Problems} problems; Admin role: {AdminsGranted} granted, {AdminsAlready} already, {Group1Memberships} group 1 memberships skipped",
            runId,
            report.Outcome,
            report.SourceRows,
            report.Imported,
            report.Updated,
            report.Unchanged,
            report.Kept,
            report.Orphaned,
            report.OrphansDisabled,
            report.ClashKept,
            report.StatusNotRelaxed,
            report.SkippedTotal,
            plan.Duplicates.Count,
            report.Problems.Count,
            report.AdminsGranted,
            report.AdminsAlready,
            report.AdminGroupMemberships);
        return report;
    }

    // Every account in iPath as the plan needs it. LegacyId: the legacy login of an imported account.
    private sealed record ExistingAccount(
        Guid UserId,
        bool Imported,
        int? LegacyId,
        bool Protected,
        bool IsAdmin,
        AccountStatus Status,
        string? NormalizedEmail,
        string? NormalizedUserName,
        string? LegacyPasswordHash);

    private sealed record Refresh(LegacyAccount Account, ExistingAccount Existing);

    private sealed record Plan(
        HashSet<int> Kept,
        List<Refresh> ToRefresh,
        List<LegacyAccount> ToInsert,
        List<LegacyDuplicate> Duplicates,
        int Orphaned,
        List<Guid> OrphansToDisable,
        int ClashKept,
        List<int> UserNamesLikeAnotherEmail,
        List<LegacyAccount> AdminsToGrantNew,
        List<ExistingAccount> AdminsToGrantExisting,
        int AdminsAlready,
        int AdminGroupMemberships,
        List<int> AdminsSkipped);

    // The hash to write per legacy id; for a refresh, decided against the account's hash as it was when planned.
    private sealed record HashDecision(string? PlannedFrom, string Hash);

    private sealed record Written(int Updated, int Unchanged, int StatusNotRelaxed, int OrphansDisabled);

    private static Task PauseAsync(LegacyImportRequest request, LegacyImportStage stage) =>
        request.Pause?.Invoke(stage) ?? Task.CompletedTask;

    private async Task<Plan> PlanAsync(List<LegacyMapping> mappings, HashSet<int> adminIds, bool expired, CancellationToken ct)
    {
        var accounts = await ExistingAccountsAsync(ct);
        var byLegacy = accounts.Where(a => a.Imported && a.LegacyId is not null).ToDictionary(a => a.LegacyId!.Value);
        var kept = byLegacy.Values.Where(a => a.Protected).Select(a => a.LegacyId!.Value).ToHashSet();
        var candidates = mappings
            .Where(m => m.Account is not null && !kept.Contains(m.LegacyId))
            .Select(m => m.Account!)
            .OrderBy(a => a.LegacyId)
            .ToList();
        var candidateIds = candidates.Select(a => a.LegacyId).ToHashSet();
        var moving = byLegacy.Values.Where(a => !a.Protected && candidateIds.Contains(a.LegacyId!.Value)).Select(a => a.UserId).ToHashSet();
        var orphans = byLegacy.Values.Where(a => !a.Protected && !candidateIds.Contains(a.LegacyId!.Value)).ToList();
        var inLegacy = mappings.Where(m => m.SkipReason is not (LegacySkipReasons.Deleted or LegacySkipReasons.NoAccessNoContent)).Select(m => m.LegacyId).ToHashSet();
        var orphansToDisable = orphans.Where(a => !inLegacy.Contains(a.LegacyId!.Value)).Select(a => a.UserId).ToList();

        var (duplicates, emails, stuck) = ResolveClashes(candidates, accounts.Where(a => !moving.Contains(a.UserId)).ToList(), byLegacy);
        var skipped = duplicates.Select(d => d.LegacyId).ToHashSet();
        var written = candidates.Where(a => !skipped.Contains(a.LegacyId)).ToList();
        var toRefresh = written.Where(a => byLegacy.ContainsKey(a.LegacyId)).Select(a => new Refresh(a, byLegacy[a.LegacyId])).ToList();
        var toInsert = written.Where(a => !byLegacy.ContainsKey(a.LegacyId)).ToList();
        var namesLikeEmails = written
            .Where(a => emails.TryGetValue(normalizer.NormalizeEmail(a.UserName), out var owner) && owner != a.LegacyId)
            .Select(a => a.LegacyId)
            .ToList();

        // Only an account that comes out Active gets the role; banned and disabled ones are listed in the report.
        var refreshedStatus = toRefresh.ToDictionary(r => r.Existing.UserId, r => User.StatusAfterRefresh(r.Existing.Status, TargetStatus(r.Account, expired)));
        var existingAdmins = byLegacy.Values.Where(a => adminIds.Contains(a.LegacyId!.Value)).ToList();
        var newAdmins = toInsert.Where(a => adminIds.Contains(a.LegacyId)).ToList();
        AccountStatus StatusOf(ExistingAccount a) => refreshedStatus.GetValueOrDefault(a.UserId, a.Status);
        var existingToGrant = existingAdmins.Where(a => !a.IsAdmin && StatusOf(a) == AccountStatus.Active).ToList();
        var skippedAdmins = newAdmins.Where(a => a.Status != AccountStatus.Active).Select(a => a.LegacyId)
            .Concat(existingAdmins.Where(a => !a.IsAdmin && StatusOf(a) != AccountStatus.Active).Select(a => a.LegacyId!.Value))
            .Order()
            .ToList();
        return new Plan(
            kept,
            toRefresh,
            toInsert,
            duplicates,
            orphans.Count,
            orphansToDisable,
            stuck,
            namesLikeEmails,
            newAdmins.Where(a => a.Status == AccountStatus.Active).ToList(),
            existingToGrant,
            existingAdmins.Count(a => a.IsAdmin),
            adminIds.Count,
            skippedAdmins);
    }

    private static AccountStatus TargetStatus(LegacyAccount account, bool expired) =>
        expired && account.Status == AccountStatus.Active ? AccountStatus.Disabled : account.Status;

    private async Task<List<ExistingAccount>> ExistingAccountsAsync(CancellationToken ct)
    {
        var adminRoleId = await AdminRoleIdAsync(ct);
        var rows = await db.Users
            .Select(u => new
            {
                u.Id,
                Imported = u.ImportedOn != null,
                LegacyKey = db.UserLogins.Where(l => l.UserId == u.Id && l.LoginProvider == LoginProviders.Legacy).Select(l => l.ProviderKey).FirstOrDefault(),
                IsAdmin = db.UserRoles.Any(r => r.UserId == u.Id && r.RoleId == adminRoleId),
                u.Status,
                u.NormalizedEmail,
                u.NormalizedUserName,
                u.LegacyPasswordHash,
                Protected = u.TakenOverOn != null
                    || u.KeepOnReimport
                    || u.PasswordHash != null
                    || db.UserLogins.Any(l => l.UserId == u.Id && l.LoginProvider != LoginProviders.Legacy)
                    || db.UserRoles.Any(r => r.UserId == u.Id && r.RoleId == adminRoleId)
                    || db.CommunityMemberships.Any(m => m.UserId == u.Id && m.Role == CommunityRole.Admin),
            })
            .AsNoTracking()
            .ToListAsync(ct);
        return rows
            .Select(r => new ExistingAccount(
                r.Id,
                r.Imported,
                int.TryParse(r.LegacyKey, CultureInfo.InvariantCulture, out var id) ? id : null,
                r.Protected,
                r.IsAdmin,
                r.Status,
                r.NormalizedEmail,
                r.NormalizedUserName,
                r.LegacyPasswordHash))
            .ToList();
    }

    private Task<Guid> AdminRoleIdAsync(CancellationToken ct) =>
        db.Roles.Where(r => r.NormalizedName == Roles.Admin.ToUpperInvariant()).Select(r => r.Id).SingleAsync(ct);

    // Postgres: every imported account, and its profile row, is locked until the commit, so a takeover cannot slip in between the plan made in
    // the transaction and the writes, and a profile save (whose ModifiedOn is the profile's version token, S1/X12) waits instead of making the
    // batch's save fail with a concurrency exception (it then gets a clean 409). Sqlite: the transaction already holds the database's single write lock.
    private async Task LockImportedAccountsAsync(CancellationToken ct)
    {
        if (db.Database.IsNpgsql())
        {
            await db.Database.ExecuteSqlRawAsync("SELECT id FROM users WHERE imported_on IS NOT NULL FOR UPDATE", ct);
            await db.Database.ExecuteSqlRawAsync("SELECT id FROM user_profiles WHERE id IN (SELECT id FROM users WHERE imported_on IS NOT NULL) FOR UPDATE", ct);
        }
    }

    // Fixed: the accounts whose names do not move in this run. Returns the skipped rows, every email that stays or is
    // written with the legacy id that claimed it (null: an account whose names stay), and how many refreshable accounts
    // got stuck on a clash.
    private (List<LegacyDuplicate> Duplicates, Dictionary<string, int?> Emails, int Stuck) ResolveClashes(
        List<LegacyAccount> candidates,
        List<ExistingAccount> fixedAccounts,
        Dictionary<int, ExistingAccount> byLegacy)
    {
        var stuck = new Dictionary<int, LegacyDuplicate>();
        while (true)
        {
            var emails = new Dictionary<string, int?>(StringComparer.Ordinal);
            var names = new Dictionary<string, int?>(StringComparer.Ordinal);
            foreach (var account in fixedAccounts.Concat(stuck.Keys.Select(id => byLegacy[id])))
            {
                if (account.NormalizedEmail is not null)
                {
                    emails[account.NormalizedEmail] = null;
                }

                if (account.NormalizedUserName is not null)
                {
                    names[account.NormalizedUserName] = null;
                }
            }

            var duplicates = new List<LegacyDuplicate>();
            var newlyStuck = false;
            foreach (var account in candidates)
            {
                if (stuck.TryGetValue(account.LegacyId, out var known))
                {
                    duplicates.Add(known);
                    continue;
                }

                var email = normalizer.NormalizeEmail(account.Email);
                var name = normalizer.NormalizeName(account.UserName);
                string? reason = null;
                int? clashesWith = null;
                if (emails.TryGetValue(email, out var byEmail))
                {
                    (reason, clashesWith) = (byEmail is null ? LegacySkipReasons.EmailOfAnotherAccount : LegacySkipReasons.DuplicateEmail, byEmail);
                }
                else if (names.TryGetValue(name, out var byName))
                {
                    (reason, clashesWith) = (byName is null ? LegacySkipReasons.UserNameOfAnotherAccount : LegacySkipReasons.DuplicateUserName, byName);
                }

                if (reason is not null)
                {
                    var duplicate = new LegacyDuplicate(
                        account.LegacyId,
                        reason,
                        account.LegacyStatus,
                        account.LegacyDeleted,
                        clashesWith);
                    duplicates.Add(duplicate);
                    if (byLegacy.ContainsKey(account.LegacyId))
                    {
                        stuck[account.LegacyId] = duplicate;
                        newlyStuck = true;
                    }

                    continue;
                }

                emails[email] = account.LegacyId;
                names[name] = account.LegacyId;
            }

            if (!newlyStuck)
            {
                return (duplicates, emails, stuck.Count);
            }
        }
    }

    // Identity's full password hash per account, spread over the cores; done before any transaction is open. A
    // refreshable account keeps its current wrapped hash when it still matches the legacy digest, so a re-run without a
    // change writes nothing.
    private Dictionary<int, HashDecision> Hashes(Plan plan, bool expired, CancellationToken ct)
    {
        if (expired)
        {
            return [];
        }

        var work = plan.ToInsert.Where(a => a.PasswordMd5 is not null).Select(a => (Account: a, Current: (string?)null))
            .Concat(plan.ToRefresh.Where(r => r.Account.PasswordMd5 is not null).Select(r => (r.Account, Current: r.Existing.LegacyPasswordHash)))
            .ToArray();
        var hashes = new string[work.Length];
        Parallel.For(
            0,
            work.Length,
            new ParallelOptions { CancellationToken = ct },
            i =>
            {
                var (account, current) = work[i];
                hashes[i] = current is not null && hasher.VerifyHashedPassword(null!, current, account.PasswordMd5!) != PasswordVerificationResult.Failed
                    ? current
                    : LegacyPassword.Wrap(hasher, account.PasswordMd5!);
            });
        return work.Select((w, i) => (w.Account.LegacyId, Decision: new HashDecision(w.Current, hashes[i]))).ToDictionary(x => x.LegacyId, x => x.Decision);
    }

    // A dry run hashes nothing: an account with a wrapped hash is taken to keep it.
    private static Dictionary<int, HashDecision> DryRunHashes(Plan plan) =>
        plan.ToRefresh
            .Where(r => r.Account.PasswordMd5 is not null && r.Existing.LegacyPasswordHash is not null)
            .ToDictionary(r => r.Account.LegacyId, r => new HashDecision(r.Existing.LegacyPasswordHash, r.Existing.LegacyPasswordHash!));

    private string? LegacyHash(LegacyAccount account, string? current, Dictionary<int, HashDecision> hashes, bool expired, bool dryRun)
    {
        if (expired || account.PasswordMd5 is not { } md5)
        {
            return null;
        }

        if (hashes.TryGetValue(account.LegacyId, out var decision) && decision.PlannedFrom == current)
        {
            return decision.Hash;
        }

        // The account's hash changed between the plans (rare): decided again here.
        return dryRun ? current : LegacyPassword.Wrap(hasher, md5);
    }

    private async Task<Written> WriteAsync(
        Plan plan,
        Dictionary<int, HashDecision> hashes,
        Guid userRoleId,
        Guid adminRoleId,
        bool expired,
        string startedBy,
        bool dryRun,
        CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var targets = plan.ToRefresh.ToDictionary(
            r => r.Existing.UserId,
            r => (r.Account, Email: normalizer.NormalizeEmail(r.Account.Email), Name: normalizer.NormalizeName(r.Account.UserName)));

        // First every renamed account to a temporary name, so that accounts swapping an address or a user name never
        // meet on the unique indexes.
        var renamed = plan.ToRefresh
            .Where(r => targets[r.Existing.UserId].Email != r.Existing.NormalizedEmail || targets[r.Existing.UserId].Name != r.Existing.NormalizedUserName)
            .Select(r => r.Existing.UserId)
            .ToList();
        if (!dryRun)
        {
            foreach (var chunk in renamed.Chunk(BatchSize))
            {
                foreach (var user in await db.Users.Where(u => chunk.Contains(u.Id)).ToListAsync(ct))
                {
                    user.NormalizedEmail = $"{TemporaryNamePrefix}{user.Id:N}";
                    user.NormalizedUserName = $"{TemporaryNamePrefix}{user.Id:N}";
                }

                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
            }
        }

        var updated = 0;
        var unchanged = 0;
        var notRelaxed = 0;
        foreach (var chunk in plan.ToRefresh.Chunk(BatchSize))
        {
            var ids = chunk.Select(r => r.Existing.UserId).ToList();
            var users = await db.Users.Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, ct);
            var profiles = await db.UserProfiles.Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
            foreach (var refresh in chunk)
            {
                var user = users[refresh.Existing.UserId];
                var (account, email, name) = targets[user.Id];
                var result = user.RefreshFromLegacy(
                    account.UserName,
                    name,
                    account.Email,
                    email,
                    account.EmailConfirmed,
                    TargetStatus(account, expired),
                    account.BanReason,
                    LegacyHash(account, user.LegacyPasswordHash, hashes, expired, dryRun));
                var profileChanged = RefreshProfile(user.Id, account, profiles.GetValueOrDefault(user.Id));
                if (result.Changed || profileChanged)
                {
                    updated++;
                }
                else
                {
                    unchanged++;
                }

                if (result.StatusNotRelaxed)
                {
                    notRelaxed++;
                }
            }

            if (!dryRun)
            {
                await db.SaveChangesAsync(ct);
            }

            db.ChangeTracker.Clear();
        }

        // An orphan whose legacy row is deleted or gone: tightened only (I1 fix round), never deleted.
        var orphansDisabled = 0;
        foreach (var chunk in plan.OrphansToDisable.Chunk(BatchSize))
        {
            foreach (var user in await db.Users.Where(u => chunk.Contains(u.Id)).ToListAsync(ct))
            {
                orphansDisabled += user.DisableAsOrphanedImport() ? 1 : 0;
            }

            if (!dryRun)
            {
                await db.SaveChangesAsync(ct);
            }

            db.ChangeTracker.Clear();
        }

        if (dryRun)
        {
            return new Written(updated, unchanged, notRelaxed, orphansDisabled);
        }

        foreach (var existing in plan.AdminsToGrantExisting)
        {
            db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = existing.UserId, RoleId = adminRoleId });
            db.Record(new RoleGranted(existing.UserId, Roles.Admin, "LegacyImport", startedBy, now, existing.LegacyId));
        }

        var newAdmins = plan.AdminsToGrantNew.Select(a => a.LegacyId).ToHashSet();
        foreach (var batch in plan.ToInsert.Chunk(BatchSize))
        {
            foreach (var account in batch)
            {
                var user = User.Import(
                    Guid.CreateVersion7(now),
                    account.UserName,
                    account.Email,
                    account.EmailConfirmed,
                    TargetStatus(account, expired),
                    account.BanReason,
                    LegacyHash(account, null, hashes, expired, dryRun: false),
                    now);
                user.NormalizedEmail = normalizer.NormalizeEmail(user.Email);
                user.NormalizedUserName = normalizer.NormalizeName(user.UserName);
                user.SecurityStamp = Guid.NewGuid().ToString();
                user.ConcurrencyStamp = Guid.NewGuid().ToString();
                db.Users.Add(user);
                db.UserLogins.Add(new IdentityUserLogin<Guid>
                {
                    LoginProvider = LoginProviders.Legacy,
                    ProviderKey = account.LegacyId.ToString(CultureInfo.InvariantCulture),
                    ProviderDisplayName = LoginProviders.LegacyDisplayName,
                    UserId = user.Id,
                });
                db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = user.Id, RoleId = userRoleId });
                if (newAdmins.Contains(account.LegacyId))
                {
                    db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = user.Id, RoleId = adminRoleId });
                    db.Record(new RoleGranted(user.Id, Roles.Admin, "LegacyImport", startedBy, now, account.LegacyId));
                }

                db.UserProfiles.Add(NewProfile(user.Id, account));
            }

            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }

        return new Written(updated, unchanged, notRelaxed, orphansDisabled);
    }

    // True when the profile was written (a missing one is created).
    private bool RefreshProfile(Guid userId, LegacyAccount account, UserProfile? profile)
    {
        var wanted = NewProfile(userId, account);
        if (profile is null)
        {
            db.UserProfiles.Add(wanted);
            return true;
        }

        // The iPath-owned fields (ProfileData) never make a profile differ; legacy has none of them.
        if (profile.Data == wanted.Data with { InAppMessagesBlocked = profile.Data.InAppMessagesBlocked, IsConsultant = profile.Data.IsConsultant, NotificationBodySites = profile.Data.NotificationBodySites, EmailTaskAlerts = profile.Data.EmailTaskAlerts, EmailNewCases = profile.Data.EmailNewCases, EmailUnreadMessages = profile.Data.EmailUnreadMessages, EmailIncludesCaseContent = profile.Data.EmailIncludesCaseContent, NotificationCaseTypes = profile.Data.NotificationCaseTypes, MailLanguage = profile.Data.MailLanguage })
        {
            return false;
        }

        profile.Update(account.Profile);
        return true;
    }

    private static UserProfile NewProfile(Guid userId, LegacyAccount account)
    {
        var profile = UserProfile.Empty(userId);
        return profile.Update(account.Profile).IsFailure
            ? throw new InvalidOperationException($"The mapped profile of legacy user {account.LegacyId} is invalid.")
            : profile;
    }

    private LegacyImportReport Report(
        Guid runId,
        string startedBy,
        LegacyImportOutcome outcome,
        long started,
        int sourceRows,
        List<LegacyMapping> mappings,
        Plan plan,
        Written written,
        bool expired)
    {
        var skippedAsDuplicate = plan.Duplicates.ToDictionary(d => d.LegacyId, d => d.Reason);
        string Target(LegacyMapping m) =>
            plan.Kept.Contains(m.LegacyId) && m.Account is not null ? "kept"
            : skippedAsDuplicate.TryGetValue(m.LegacyId, out var reason) ? $"skipped ({reason})"
            : expired && m.Account is { Status: AccountStatus.Active } ? $"{m.Target} -> Disabled (takeover window ended)"
            : m.Target;
        return new LegacyImportReport(
            runId,
            startedBy,
            outcome,
            time.GetElapsedTime(started),
            sourceRows,
            plan.ToInsert.Count,
            written.Updated,
            written.Unchanged,
            mappings.Count(m => m.Account is not null && plan.Kept.Contains(m.LegacyId)),
            plan.Orphaned,
            plan.ClashKept,
            written.StatusNotRelaxed,
            mappings
                .Select(m => m.SkipReason ?? skippedAsDuplicate.GetValueOrDefault(m.LegacyId))
                .OfType<string>()
                .GroupBy(r => r)
                .ToDictionary(g => g.Key, g => g.Count()),
            mappings.GroupBy(m => (m.Source, Target: Target(m)))
                .Select(g => new LegacyMappingLine(g.Key.Source, g.Key.Target, g.Count()))
                .OrderByDescending(l => l.Count)
                .ThenBy(l => l.Source, StringComparer.Ordinal)
                .ThenBy(l => l.Target, StringComparer.Ordinal)
                .ToList(),
            plan.Duplicates,
            AccentVariants(plan.ToInsert.Concat(plan.ToRefresh.Select(r => r.Account)).ToList()),
            mappings.SelectMany(m => m.Problems)
                .Concat(plan.UserNamesLikeAnotherEmail.Select(id => new LegacyProblem(id, "username", LegacyProblemKinds.UserNameIsAnotherEmail)))
                .Concat(plan.AdminsSkipped.Select(id => new LegacyProblem(id, "admin", LegacyProblemKinds.AdminNotGranted)))
                .ToList(),
            plan.AdminsToGrantNew.Count + plan.AdminsToGrantExisting.Count,
            plan.AdminsAlready,
            plan.AdminGroupMemberships,
            written.OrphansDisabled);
    }

    // User names that differ only in accents ("Müller", "Muller"): both are imported (decision Q2), listed by id so they
    // can be looked at by hand.
    private static List<IReadOnlyList<int>> AccentVariants(List<LegacyAccount> accounts) =>
        accounts
            .GroupBy(a => WithoutAccents(a.UserName).ToUpperInvariant())
            .Where(g => g.Select(a => a.UserName.ToUpperInvariant()).Distinct(StringComparer.Ordinal).Count() > 1)
            .Select(g => (IReadOnlyList<int>)g.Select(a => a.LegacyId).Order().ToList())
            .OrderBy(ids => ids[0])
            .ToList();

    private static string WithoutAccents(string value) =>
        string.Concat(value.Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark))
            .Normalize(NormalizationForm.FormC);

    private LegacyUserImportRan RunEvent(LegacyImportReport report) => new(
        report.RunId,
        report.StartedBy,
        false,
        report.Outcome.ToString(),
        report.Counts(),
        (long)report.Duration.TotalMilliseconds,
        time.GetUtcNow());
}
