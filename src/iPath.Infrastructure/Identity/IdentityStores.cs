using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace iPath.Infrastructure.Identity;

// The stores never save: an account change is part of the handler's unit of work, which the transaction middleware
// saves once, together with the audit entries and mails it caused.
public sealed class IPathUserStore : UserStore<User, IdentityRole<Guid>, AppDbContext, Guid>
{
    public IPathUserStore(AppDbContext context, IdentityErrorDescriber? describer = null)
        : base(context, describer)
    {
        AutoSaveChanges = false;
    }

    // The base Attach()es and Update()s the user, built for a save per call. In one unit of work with several updates
    // that breaks twice: Attach() accepts the pending changes as original values, so the concurrency check compares
    // against a stamp that was never saved; and a user added in this unit of work would be saved as an UPDATE. A
    // tracked user's changes are tracked anyway, and AppDbContext rotates its concurrency stamp on save.
    public override Task<IdentityResult> UpdateAsync(User user, CancellationToken cancellationToken = default) =>
        Context.Entry(user).State == EntityState.Detached
            ? base.UpdateAsync(user, cancellationToken)
            : Task.FromResult(IdentityResult.Success);
}

public sealed class IPathRoleStore : RoleStore<IdentityRole<Guid>, AppDbContext, Guid>
{
    public IPathRoleStore(AppDbContext context, IdentityErrorDescriber? describer = null)
        : base(context, describer)
    {
        AutoSaveChanges = false;
    }
}

// Two changes to Identity's UserManager: the lockout reads the injected clock instead of DateTimeOffset.UtcNow, and
// the store calls get the request's cancellation token (UserManager's methods take none).
public sealed class IPathUserManager(
    IUserStore<User> store,
    IOptions<IdentityOptions> optionsAccessor,
    IPasswordHasher<User> passwordHasher,
    IEnumerable<IUserValidator<User>> userValidators,
    IEnumerable<IPasswordValidator<User>> passwordValidators,
    ILookupNormalizer keyNormalizer,
    IdentityErrorDescriber errors,
    IServiceProvider services,
    ILogger<UserManager<User>> logger,
    TimeProvider time,
    IRequestCancellation request)
    : UserManager<User>(store, optionsAccessor, passwordHasher, userValidators, passwordValidators, keyNormalizer, errors, services, logger)
{
    protected override CancellationToken CancellationToken => request.Token;

    public override async Task<bool> IsLockedOutAsync(User user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return await GetLockoutEnabledAsync(user) && await GetLockoutEndDateAsync(user) >= time.GetUtcNow();
    }

    // As the base, with the injected clock: count the failure; at the limit, lock out and start counting afresh.
    public override async Task<IdentityResult> AccessFailedAsync(User user)
    {
        ArgumentNullException.ThrowIfNull(user);
        var lockout = (IUserLockoutStore<User>)Store;
        if (await lockout.IncrementAccessFailedCountAsync(user, CancellationToken) >= Options.Lockout.MaxFailedAccessAttempts)
        {
            await lockout.SetLockoutEndDateAsync(user, time.GetUtcNow() + Options.Lockout.DefaultLockoutTimeSpan, CancellationToken);
            await lockout.ResetAccessFailedCountAsync(user, CancellationToken);
        }

        return await UpdateUserAsync(user);
    }
}
