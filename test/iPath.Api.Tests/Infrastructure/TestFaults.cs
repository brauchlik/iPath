using System.Collections.Concurrent;
using System.Data.Common;
using System.Runtime.CompilerServices;
using iPath.Domain.Audit;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.Jobs;
using iPath.Domain.Mail;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace iPath.Api.Tests.Infrastructure;

public enum Fault
{
    // Right before the insert is saved, a row with the same normalized name is written, as if a concurrent request
    // had won the race: the insert itself hits the unique index.
    CollidingInsert,

    // Right before the save, an audit row with the id of the audit entry being saved is written: the audit insert
    // fails on its primary key, after the business insert in the same SaveChanges.
    CollidingAuditInsert,

    // SaveChanges throws an unexpected exception.
    ThrowOnSave,

    // The inserts succeed, then the database transaction fails to commit.
    FailCommit,
}

// Faults are keyed by community name or mail recipient, so arming one in a test cannot affect any other test.
public sealed class TestFaults
{
    public const string CollidingAuditPayload = "collision";

    private readonly ConcurrentDictionary<string, Fault> _armed = new();
    private readonly ConcurrentDictionary<string, ClaimRace> _races = new();
    private readonly ConditionalWeakTable<DbContext, ClaimRace> _claiming = new();

    private readonly ConcurrentDictionary<string, byte> _failingClaims = new();
    private readonly ConcurrentDictionary<string, Func<Exception>> _claimFaults = new();
    private readonly ConcurrentDictionary<string, Func<Exception>> _loadFaults = new();
    private readonly ConcurrentDictionary<Guid, Func<Exception>> _loadTargets = new();
    private readonly ConcurrentDictionary<Guid, (Func<string, bool> Match, Func<Exception> Exception)> _queryFaults = new();
    private readonly ConcurrentDictionary<string, Func<Exception>> _answerLostClaims = new();
    private volatile Func<Exception>? _markingFault;

    private readonly ConcurrentDictionary<Guid, Func<Task>> _beforeGrantSaves = new();

    // Every lease renewal (the heartbeat's UPDATE that sets only LockedUntil) throws while this is on.
    public bool FailLeaseRenewals { get; set; }

    // The save that writes the legacy import's audit entry throws once.
    public bool FailImportAudit { get; set; }

    // The save that adds a group of this name throws a DbUpdateException once, as a lost race would.
    public string? FailSaveAddingGroup { get; set; }

    internal void ThrowOnSaveAddingGroup(DbContext? context)
    {
        if (FailSaveAddingGroup is { } name
            && context?.ChangeTracker.Entries<Group>().Any(e => e.State == EntityState.Added && e.Entity.Name == name) == true)
        {
            FailSaveAddingGroup = null;
            throw new DbUpdateException("Simulated save failure adding a group");
        }
    }

    internal void ThrowOnImportAudit(DbContext? context)
    {
        if (FailImportAudit && context?.ChangeTracker.Entries<AuditLogEntry>().Any(e => e.State == EntityState.Added && e.Entity.ObjectType == "LegacyUserImport") == true)
        {
            FailImportAudit = false;
            throw new InvalidOperationException("Simulated failure of the import's audit save");
        }
    }

    // Runs the action once, right before the save that grants this application: a change another request saves between
    // the grant's reads and its save (it commits on its own connection).
    public void BeforeGrantSave(Guid applicationId, Func<Task> action) => _beforeGrantSaves[applicationId] = action;

    internal Task RunBeforeGrantSaveAsync(DbContext? context)
    {
        var granted = context?.ChangeTracker.Entries<CommunityApplication>()
            .Where(e => e.State == EntityState.Modified && e.Entity.Status == ApplicationStatus.Granted)
            .Select(e => e.Entity.Id)
            .FirstOrDefault(_beforeGrantSaves.ContainsKey) ?? Guid.Empty;
        return granted != Guid.Empty && _beforeGrantSaves.TryRemove(granted, out var action) ? action() : Task.CompletedTask;
    }

    private volatile Func<Task>? _beforeImageSave;

    // UPRES1: runs the action once, right before the save that adds a stored file (the window between "the blob is written" and "the row is committed" of a complete call).
    public void BeforeImageSave(Func<Task> action) => _beforeImageSave = action;

    internal Task RunBeforeImageSaveAsync(DbContext? context)
    {
        if (context?.ChangeTracker.Entries<iPath.Domain.Cases.CaseImage>().Any(e => e.State == EntityState.Added) != true)
        {
            return Task.CompletedTask;
        }

        var action = _beforeImageSave;
        _beforeImageSave = null;
        return action?.Invoke() ?? Task.CompletedTask;
    }

    private readonly ConcurrentDictionary<Guid, Func<Task>> _beforeCaseSaves = new();

    // CE1: runs the action once, right before a save that changes or deletes this case (another request's write
    // between this one's reads and its save, or a throw that fails the save).
    public void BeforeCaseSave(Guid caseId, Func<Task> action) => _beforeCaseSaves[caseId] = action;

    internal Task RunBeforeCaseSaveAsync(DbContext? context)
    {
        var touched = context?.ChangeTracker.Entries<iPath.Domain.Cases.Case>()
            .Where(e => e.State is EntityState.Modified or EntityState.Deleted)
            .Select(e => e.Entity.Id)
            .FirstOrDefault(_beforeCaseSaves.ContainsKey) ?? Guid.Empty;
        return touched != Guid.Empty && _beforeCaseSaves.TryRemove(touched, out var action) ? action() : Task.CompletedTask;
    }

    private readonly ConcurrentDictionary<Guid, Func<Task>> _beforeNotificationSaves = new();

    // N1a: runs the action once, right before a save that adds a notification for this owner (a throw fails the save).
    public void BeforeNotificationSave(Guid ownerId, Func<Task> action) => _beforeNotificationSaves[ownerId] = action;

    internal Task RunBeforeNotificationSaveAsync(DbContext? context)
    {
        var owner = context?.ChangeTracker.Entries<iPath.Domain.Notifications.Notification>()
            .Where(e => e.State == EntityState.Added)
            .Select(e => e.Entity.OwnerId)
            .FirstOrDefault(_beforeNotificationSaves.ContainsKey) ?? Guid.Empty;
        return owner != Guid.Empty && _beforeNotificationSaves.TryRemove(owner, out var action) ? action() : Task.CompletedTask;
    }

    private readonly ConcurrentDictionary<Guid, (Func<object, bool> Match, Func<Task> Action)> _beforeAddSaves = new();

    // H1 (X10): runs the action once, right before a save that adds an entity the predicate matches: another request's turn between
    // this one's reads and its save.
    public void BeforeSaveAdding<T>(Func<T, bool> match, Func<Task> action)
        where T : class =>
        _beforeAddSaves[Guid.NewGuid()] = (entity => entity is T typed && match(typed), action);

    internal async Task RunBeforeAddSavesAsync(DbContext? context)
    {
        if (context is null || _beforeAddSaves.IsEmpty)
        {
            return;
        }

        var added = context.ChangeTracker.Entries().Where(e => e.State == EntityState.Added).Select(e => e.Entity).ToList();
        foreach (var (key, (match, action)) in _beforeAddSaves)
        {
            if (added.Any(match) && _beforeAddSaves.TryRemove(key, out _))
            {
                await action();
            }
        }
    }

    public void Arm(string communityNameOrRecipient, Fault fault) => _armed[communityNameOrRecipient] = fault;

    // Every claim of the recipient's mail throws, with the address in the message: a row the worker can never run.
    public void ArmFailingClaim(string recipient) => _failingClaims[recipient] = 0;

    // JOBPG1: every claim of the recipient's mail throws the exception the factory makes, until the claim is disarmed.
    // Dispose disarms it, so a failing test leaves no armed claim behind for the next one (a claim that always fails would
    // end every round of the worker at that job).
    public IDisposable ArmClaimFault(string recipient, Func<Exception> exception)
    {
        _claimFaults[recipient] = exception;
        return new Disarm(() => _claimFaults.TryRemove(recipient, out _));
    }

    private sealed class Disarm(Action disarm) : IDisposable
    {
        public void Dispose() => disarm();
    }

    // JOBPG1: once the recipient's mail has been claimed, the first query that reads it by id (the attempt's own load of the
    // row) throws the exception the factory makes. The handler has not started then.
    public void ArmLoadFaultAfterClaim(string recipient, Func<Exception> exception) => _loadFaults[recipient] = exception;

    // JOBPG1: the UPDATE that marks a job failed because it could not be run throws the exception the factory makes, until
    // it is disarmed (by Dispose).
    public IDisposable ArmMarkingFault(Func<Exception> exception)
    {
        _markingFault = exception;
        return new Disarm(() => _markingFault = null);
    }

    // JOBPG1: the first SELECT whose text the predicate accepts throws the exception the factory makes (once). For queries the
    // worker runs without a row id: the candidate query of its loop and the release at its start.
    public IDisposable ArmQueryFault(Func<string, bool> match, Func<Exception> exception)
    {
        var key = Guid.NewGuid();
        _queryFaults[key] = (match, exception);
        return new Disarm(() => _queryFaults.TryRemove(key, out _));
    }

    // JOBPG1: the recipient's claim is saved, and then throws (once) as if the connection had dropped before the answer
    // arrived: the row is already Processing.
    public IDisposable ArmClaimAnswerLost(string recipient, Func<Exception> exception)
    {
        _answerLostClaims[recipient] = exception;
        return new Disarm(() => _answerLostClaims.TryRemove(recipient, out _));
    }

    internal void ThrowOnClaimAnswerLost(DbContext? context)
    {
        if (_answerLostClaims.IsEmpty || context is null)
        {
            return;
        }

        foreach (var entry in context.ChangeTracker.Entries<MailMessage>().Where(e => e.Entity.Status == JobStatus.Processing))
        {
            if (_answerLostClaims.TryRemove(entry.Entity.Recipient, out var exception))
            {
                throw exception();
            }
        }
    }

    internal void RememberClaimedForLoadFault(DbContext? context)
    {
        if (_loadFaults.IsEmpty || context is null)
        {
            return;
        }

        foreach (var entry in context.ChangeTracker.Entries<MailMessage>().Where(e => e.Entity.Status == JobStatus.Processing))
        {
            if (_loadFaults.TryRemove(entry.Entity.Recipient, out var exception))
            {
                _loadTargets[entry.Entity.Id] = exception;
            }
        }
    }

    internal void ThrowOnLoad(DbCommand command)
    {
        if (!command.CommandText.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        foreach (var (key, (match, exception)) in _queryFaults)
        {
            if (match(command.CommandText) && _queryFaults.TryRemove(key, out _))
            {
                throw exception();
            }
        }

        if (_loadTargets.IsEmpty)
        {
            return;
        }

        foreach (DbParameter parameter in command.Parameters)
        {
            if (parameter.Value is Guid id && _loadTargets.TryRemove(id, out var exception))
            {
                throw exception();
            }
        }
    }

    internal void ThrowOnMarking(DbCommand command)
    {
        if (_markingFault is { } exception
            && command.CommandText.StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase)
            && command.Parameters.Cast<DbParameter>().Any(p => p.Value is string text && text.StartsWith("The job could not be run", StringComparison.Ordinal)))
        {
            throw exception();
        }
    }

    internal void ThrowOnFailingClaim(DbContext? context)
    {
        var claimable = context?.ChangeTracker.Entries<MailMessage>()
            .Where(e => e.State == EntityState.Modified
                && e.Entity.Status == JobStatus.Processing
                && e.Property(m => m.Status).OriginalValue == JobStatus.Queued)
            .Select(e => e.Entity.Recipient)
            .FirstOrDefault(_claimFaults.ContainsKey);
        if (claimable is not null)
        {
            throw _claimFaults[claimable]();
        }

        var claimed = context?.ChangeTracker.Entries<MailMessage>()
            .Where(e => e.State == EntityState.Modified
                && e.Entity.Status == JobStatus.Processing
                && e.Property(m => m.Status).OriginalValue == JobStatus.Queued)
            .Select(e => e.Entity.Recipient)
            .FirstOrDefault(_failingClaims.ContainsKey);
        if (claimed is not null)
        {
            throw new InvalidOperationException($"Simulated claim failure for {claimed}");
        }
    }

    // The first worker that claims the recipient's mail waits (up to the timeout) until a second worker tries to
    // claim it too; then both claims go to the database at the same time. Afterwards neither worker goes on until
    // both claim saves have settled (saved or failed), so the winner cannot finish the job before the loser's claim
    // has reached the database (on SQLite the loser's write waits for the lock and would otherwise come late).
    public ClaimRace ArmClaimRace(string recipient) => _races[recipient] = new ClaimRace();

    internal Task HoldClaimAsync(DbContext? context)
    {
        var claimed = context?.ChangeTracker.Entries<MailMessage>()
            .Where(e => e.State == EntityState.Modified
                && e.Entity.Status == JobStatus.Processing
                && e.Property(m => m.Status).OriginalValue == JobStatus.Queued)
            .Select(e => e.Entity.Recipient)
            .FirstOrDefault(_races.ContainsKey);
        if (claimed is null)
        {
            return Task.CompletedTask;
        }

        var race = _races[claimed];
        _claiming.AddOrUpdate(context!, race);
        return race.ArriveAsync();
    }

    internal Task ClaimSettledAsync(DbContext? context) =>
        context is not null && _claiming.TryGetValue(context, out var race) && _claiming.Remove(context)
            ? race.SettleAsync()
            : Task.CompletedTask;

    internal bool TryTake(DbContext? context, Fault fault)
    {
        if (TryTake(context, fault, out _))
        {
            return true;
        }

        var recipient = context?.ChangeTracker.Entries<MailMessage>()
            .Select(e => e.Entity.Recipient)
            .FirstOrDefault(r => _armed.TryGetValue(r, out var armed) && armed == fault);
        return recipient is not null && _armed.TryRemove(recipient, out _);
    }

    internal bool TryTake(DbContext? context, Fault fault, out Community community)
    {
        community = null!;
        var match = context?.ChangeTracker.Entries<Community>()
            .Select(e => e.Entity)
            .FirstOrDefault(c => _armed.TryGetValue(c.Name, out var armed) && armed == fault);
        if (match is null || !_armed.TryRemove(match.Name, out _))
        {
            return false;
        }

        community = match;
        return true;
    }
}

public sealed class ClaimRace
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private readonly TaskCompletionSource _bothArrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _bothSettled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _arrivals;
    private int _settled;

    public int Arrivals => Volatile.Read(ref _arrivals);

    internal Task ArriveAsync() => MeetAsync(Interlocked.Increment(ref _arrivals), _bothArrived);

    internal Task SettleAsync() => MeetAsync(Interlocked.Increment(ref _settled), _bothSettled);

    private static async Task MeetAsync(int count, TaskCompletionSource both)
    {
        if (count >= 2)
        {
            both.TrySetResult();
        }

        try
        {
            await both.Task.WaitAsync(Timeout);
        }
        catch (TimeoutException)
        {
            // The test asserts Arrivals; a missing second claim fails it there.
        }
    }
}

public sealed class FaultInjectingSaveInterceptor(TestFaults faults) : SaveChangesInterceptor
{
    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        faults.ThrowOnFailingClaim(eventData.Context);
        faults.ThrowOnImportAudit(eventData.Context);
        faults.ThrowOnSaveAddingGroup(eventData.Context);
        await faults.HoldClaimAsync(eventData.Context);
        await faults.RunBeforeGrantSaveAsync(eventData.Context);
        await faults.RunBeforeCaseSaveAsync(eventData.Context);
        await faults.RunBeforeImageSaveAsync(eventData.Context);
        await faults.RunBeforeNotificationSaveAsync(eventData.Context);
        await faults.RunBeforeAddSavesAsync(eventData.Context);

        if (faults.TryTake(eventData.Context, Fault.ThrowOnSave, out _))
        {
            throw new InvalidOperationException("Simulated save failure");
        }

        if (faults.TryTake(eventData.Context, Fault.CollidingInsert, out var community))
        {
            var row = eventData.Context!.Entry(community);
            await InsertCopyAsync(row, nameof(Community.Id), Guid.CreateVersion7(), cancellationToken);
        }

        if (faults.TryTake(eventData.Context, Fault.CollidingAuditInsert, out _))
        {
            var audit = eventData.Context!.ChangeTracker.Entries<AuditLogEntry>().Single(e => e.State == EntityState.Added);
            await InsertCopyAsync(audit, nameof(AuditLogEntry.Payload), TestFaults.CollidingAuditPayload, cancellationToken);
        }

        return result;
    }

    public override async ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData,
        int result,
        CancellationToken cancellationToken = default)
    {
        faults.RememberClaimedForLoadFault(eventData.Context);
        faults.ThrowOnClaimAnswerLost(eventData.Context);
        await faults.ClaimSettledAsync(eventData.Context);
        return result;
    }

    public override async Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default) =>
        await faults.ClaimSettledAsync(eventData.Context);

    // Writes a copy of the tracked row with one property replaced, outside EF's save (it commits on its own). Built
    // from the model, so it follows each provider's naming and value conversions.
    private static Task InsertCopyAsync(EntityEntry row, string replacedProperty, object replacement, CancellationToken ct)
    {
        var context = row.Context;
        var entity = row.Metadata;
        var table = StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());
        var sql = context.GetService<ISqlGenerationHelper>();
        var properties = entity.GetProperties().ToList();
        var values = properties
            .Select(p =>
            {
                var value = p.Name == replacedProperty ? replacement : row.Property(p.Name).CurrentValue;
                var converter = p.GetTypeMapping().Converter;
                return converter is null ? value : converter.ConvertToProvider(value);
            })
            .ToArray();
        var json = entity.GetComplexProperties().Where(c => c.ComplexType.IsMappedToJson()).ToList();
        var columns = properties.Select(p => sql.DelimitIdentifier(p.GetColumnName(table)!))
            .Concat(json.Select(c => sql.DelimitIdentifier(c.ComplexType.GetContainerColumnName()!))).ToList();
        var parameters = values.Concat(json.Select(c => (object?)System.Text.Json.JsonSerializer.Serialize(row.ComplexProperty(c).CurrentValue))).ToArray();
        var cast = context.Database.IsNpgsql() ? "CAST({{{0}}} AS jsonb)" : "{{{0}}}";
        var placeholders = properties.Select((_, i) => $"{{{i}}}").Concat(json.Select((_, i) => string.Format(cast, properties.Count + i)));
        var statement = $"INSERT INTO {sql.DelimitIdentifier(table.Name, table.Schema)} "
            + $"({string.Join(", ", columns)}) "
            + $"VALUES ({string.Join(", ", placeholders)})";
        return context.Database.ExecuteSqlRawAsync(statement, parameters!, ct);
    }
}

public sealed class FaultInjectingTransactionInterceptor(TestFaults faults) : DbTransactionInterceptor
{
    public override ValueTask<InterceptionResult> TransactionCommittingAsync(
        DbTransaction transaction,
        TransactionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default) =>
        faults.TryTake(eventData.Context, Fault.FailCommit)
            ? throw new InvalidOperationException("Simulated commit failure")
            : ValueTask.FromResult(result);
}

// Fails the job worker's lease renewal while TestFaults.FailLeaseRenewals is on: the one UPDATE whose SET clause holds
// LockedUntil alone (claims, releases and outcomes set other columns too).
public sealed partial class FaultInjectingCommandInterceptor(TestFaults faults) : DbCommandInterceptor
{
    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default) =>
        Intercept(command) ? throw new InvalidOperationException("Simulated lease renewal failure") : ValueTask.FromResult(result);

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        faults.ThrowOnLoad(command);
        return ValueTask.FromResult(result);
    }

    private bool Intercept(DbCommand command)
    {
        faults.ThrowOnMarking(command);
        return faults.FailLeaseRenewals && LeaseRenewal().IsMatch(command.CommandText);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^UPDATE\b.*\bSET\s+""?(LockedUntil|locked_until)""?\s*=\s*[^,]*?\bWHERE\b", System.Text.RegularExpressions.RegexOptions.Singleline)]
    private static partial System.Text.RegularExpressions.Regex LeaseRenewal();
}
