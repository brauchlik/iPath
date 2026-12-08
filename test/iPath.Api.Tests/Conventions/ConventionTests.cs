using System.Reflection;
using System.Text.RegularExpressions;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Application.Communities;
using iPath.Domain.Audit;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Jobs;
using iPath.Infrastructure.Identity;
using iPath.Infrastructure.Jobs;
using iPath.Infrastructure.Messaging;
using iPath.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace iPath.Api.Tests.Conventions;

// Checks on the committed generated code: the drift check proves it matches the configuration, these prove the
// configuration says what the ground rules say.
public sealed class ConventionTests
{
    // S1 review m2: read-only mode lets every GET through, so a GET must only ever send a query. Found by reading the endpoint files (the messages
    // are named in each MapGet block); a known exception is pinned by name and says why.
    [Fact(Timeout = TestTimeouts.Flow)]
    public void EveryGetEndpoint_SendsAnIQuery_ExceptThePinnedOnes()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "iPath.slnx")))
        {
            root = root.Parent;
        }

        var types = typeof(CreateCommunity).Assembly.GetTypes().Where(t => t.Name != null).GroupBy(t => t.Name).ToDictionary(g => g.Key, g => g.First());
        var notQueries = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root!.FullName, "src", "iPath.Api"), "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains("Generated", StringComparison.Ordinal)))
        {
            var text = File.ReadAllText(file);
            var blocks = Regex.Split(text, @"(?=\.Map(?:Get|Post|Put|Delete|Methods)\()");
            foreach (var block in blocks.Where(b => b.StartsWith(".MapGet(", StringComparison.Ordinal)))
            {
                foreach (Match m in Regex.Matches(block, @"InvokeAsync<[^\r\n]*?>\(\s*new (\w+)\("))
                {
                    var name = m.Groups[1].Value;
                    if (types.TryGetValue(name, out var type) && !type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IQuery<>)))
                    {
                        notQueries.Add($"{Path.GetFileName(file)}: {name}");
                    }
                }
            }
        }

        // The Google callback is a GET by the protocol (the provider redirects the browser here); it signs in, which links the account and records
        // the sign-in. Sign-in stays open while read-only, so this one is accepted by name.
        notQueries.Should().BeEquivalentTo(["ExternalLoginEndpoints.cs: ExternalSignIn"]);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void ApplicationAssembly_ReferencesNoWolverinePackage()
    {
        var references = typeof(CreateCommunity).Assembly.GetReferencedAssemblies().Select(a => a.Name);

        references.Should().NotContain(name => name!.StartsWith("Wolverine", StringComparison.Ordinal));
    }

    // Placement: the account is Identity's user, so Application may use Identity's core (UserManager, IdentityUser), but
    // nothing of the web host: no HttpContext, no cookies, no SignInManager. Those stay in Api.
    [Fact(Timeout = TestTimeouts.Flow)]
    public void ApplicationAssembly_ReferencesNoAspNetCoreAssembly()
    {
        var references = typeof(CreateCommunity).Assembly.GetReferencedAssemblies().Select(a => a.Name!).ToList();

        references.Should().Contain("Microsoft.Extensions.Identity.Core", "the use cases work with UserManager");
        references.Should().NotContain(name => name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void DomainAssembly_ReferencesNoIdentityEfOrAspNetCore()
    {
        var references = typeof(Community).Assembly.GetReferencedAssemblies().Select(a => a.Name!);

        references.Should().NotContain(name =>
            name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal)
            || name.StartsWith("Microsoft.Extensions.Identity", StringComparison.Ordinal)
            || name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
            || name.StartsWith("Wolverine", StringComparison.Ordinal));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void GeneratedCommandHandler_DiscardsChangesOnFailureBeforeSaving()
    {
        var code = GeneratedHandler("CreateCommunityHandler");

        var guard = code.IndexOf(nameof(ResultTransactionGuard.DiscardChangesOnFailure), StringComparison.Ordinal);
        var save = code.IndexOf(".SaveChangesAsync(", StringComparison.Ordinal);
        guard.Should().BePositive();
        guard.Should().BeLessThan(save);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void GeneratedQueryHandler_RunsWithoutTransaction()
    {
        var code = GeneratedHandler("GetCommunityHandler");

        code.Should().NotContain("BeginTransactionAsync").And.NotContain("SaveChangesAsync");
    }

    // Wolverine's EF Core outbox needs its message store; without one, a handler enlisted in it fails on every call.
    [Fact(Timeout = TestTimeouts.Flow)]
    public void GeneratedHandlers_NeverEnlistInWolverineOutbox()
    {
        var handlers = Directory.GetFiles(Path.Combine(RepositoryPaths.GeneratedCode, "WolverineHandlers"), "*.cs");

        handlers.Should().NotBeEmpty();
        handlers.Select(File.ReadAllText).Should().NotContain(code => code.Contains("EfCoreEnvelopeTransaction") || code.Contains("EnlistInOutbox"));
    }

    // A cascaded message would be dispatched before the middleware commits; post-commit notifications come from
    // AppDbContext. So a command handler returns a Result or nothing, never a message.
    [Fact(Timeout = TestTimeouts.Flow)]
    public void CommandHandlers_ReturnOnlyAResultOrNothing()
    {
        var handlers = typeof(CreateCommunity).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: true, IsSealed: true } && t.Name.EndsWith("Handler", StringComparison.Ordinal))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(m => m.Name is "Handle" or "HandleAsync" && !IsQuery(m.GetParameters()[0].ParameterType))
            .ToList();

        handlers.Should().NotBeEmpty();
        handlers.Should().OnlyContain(m => IsResultOrNothing(m.ReturnType), "command handlers must not return messages");
    }

    // A5: one authorization service, asked by every handler, including the owner's own account (/me, profile, password),
    // so a ban or an admin lock stops a session at once. The exceptions are pinned here: the anonymous account flows and
    // the entry page (nobody is signed in) and the sample mail (no endpoint); A6 adds the two anonymous pages for
    // registration (the current general terms, the front-page registration), and the lookup the anonymous confirm-email
    // endpoint uses to take the communities' turns (its answer never leaves the server); D1 the per-address sign-in
    // limit (anonymous, before the login); EMAIL3 the link that confirms a new address (anonymous like confirm-email: the token is the proof). The authorizer refuses a banned account (User.ActRefusal), so this is also
    // the one ban check on every write of a live session. A new handler must either ask
    // the authorizer or be added here on purpose.
    [Fact(Timeout = TestTimeouts.Flow)]
    public void Handlers_ExceptThePinnedOnes_AskTheAuthorizer()
    {
        var withoutAuthorizer = typeof(CreateCommunity).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: true, IsSealed: true } && t.Name.EndsWith("Handler", StringComparison.Ordinal))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => m.Name is "Handle" or "HandleAsync"))
            .Where(m => m.GetParameters().All(p => p.ParameterType != typeof(IAuthorizer)))
            .Select(m => m.DeclaringType!.Name)
            .ToList();

        withoutAuthorizer.Should().BeEquivalentTo(
            "RegisterAccountHandler",
            "ConfirmEmailHandler",
            "ConfirmEmailChangeHandler",
            "GetPendingApplicationCommunitiesHandler",
            "ResendConfirmationHandler",
            "LogInHandler",
            "CheckLoginHandler",
            "GetPasswordRulesHandler",
            "CompleteLegacyPasswordChangeHandler",
            "RequestPasswordResetHandler",
            "ResetPasswordHandler",
            "ExternalSignInHandler",
            "CompleteExternalRegistrationHandler",
            "GetEntryPageHandler",
            "GetSystemStatusHandler",
            "GetCurrentTermsHandler",
            "GetRegistrationPageHandler",
            "SendTestMailHandler",
            "ThrottleSignInHandler",
            "RecordSignInFailureHandler",

            // SIGNIN1: the audit entries of a sign-in, written by the sign-in endpoints themselves (never bound from a request body).
            "RecordSignedInHandler",
            "RecordSignInFailedHandler",

            // CT1: a page is public text (imprint, privacy, the front page); nobody's rights are asked. The news handlers are not here: they ask the
            // authorizer who is reading, because what a reader sees depends on it.
            "GetPageHandler",

            // MOB1: the app has no session when it pairs (the code, created by a signed-in account and bound to it, is the proof; the handler
            // checks that account with User.ActRefusal) and when it asks for the version (nothing about anyone).
            "RedeemPairingCodeHandler",
            "GetApiVersionHandler",

            // CR1: the member routes of a room serve guests, who have no account to ask the authorizer about; RoomCallers asks it for
            // an account (can act, terms) before these run, and the store decides membership. CheckRoomsHandler is the heartbeat's.
            "JoinRoomHandler",
            "GetRoomCaseViewHandler",
            "GetRoomImageHandler",
            "GetRoomThumbnailHandler",
            "GetRoomDziHandler",
            "GetRoomDziTileHandler",
            "CheckRoomsHandler");
    }

    // ExecuteUpdate/ExecuteDelete write past SaveChanges: no audit entries, no audit fields, no result guard.
    [Fact(Timeout = TestTimeouts.Flow)]
    public void ApplicationSource_NeverUsesExecuteUpdateOrExecuteDelete()
    {
        var sources = Directory.EnumerateFiles(Path.Combine(RepositoryPaths.Root, "src", "iPath.Application"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToList();

        sources.Should().NotBeEmpty();
        sources.Where(f => Regex.IsMatch(File.ReadAllText(f), @"\bExecute(Update|Delete)(Async)?\b"))
            .Should().BeEmpty();
    }

    // Jobs are queued through their own abstraction and changed only by the worker; audit entries only come from
    // domain events. Handlers get no writable set of either.
    [Fact(Timeout = TestTimeouts.Flow)]
    public void AppDbContextAbstraction_ExposesNoWritableSetOfJobsOrAuditEntries()
    {
        var writableSets = typeof(IAppDbContext).GetProperties()
            .Where(p => p.PropertyType.IsGenericType && p.PropertyType.GetGenericTypeDefinition() == typeof(DbSet<>))
            .Select(p => p.PropertyType.GetGenericArguments()[0]);

        writableSets.Should().NotContain(t => t.IsAssignableTo(typeof(Job)) || t == typeof(AuditLogEntry));
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task DiscardChangesOnFailure_PendingInsert_SavesOnlyOnSuccess(bool failure, int expectedRows)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseIPathDatabase(DatabaseProvider.Sqlite, "Data Source=:memory:");
        options.UseSqlite(connection);
        var user = Substitute.For<ICurrentUser>();
        user.UserId.Returns("test");
        await using var db = new AppDbContext(options.Options, new OperationClock(TimeProvider.System), user, new ProvenAccount(), JobWakeUp.None);
        await db.Database.EnsureCreatedAsync(ct);
        db.Communities.Add(Community.Create(Guid.CreateVersion7(), TestCommunities.Values("Pathology"), TimeProvider.System.GetUtcNow()).Value);
        Result<int, Error> result = failure ? Error.Conflict("Test.Conflict", "Conflict.") : 1;

        ResultTransactionGuard.DiscardChangesOnFailure(result, db);
        await db.SaveChangesAsync(ct);

        (await db.Communities.CountAsync(ct)).Should().Be(expectedRows);
    }

    // Ground rule (A4): every test has a hard timeout, so a hang fails within minutes instead of blocking the run.
    [Fact(Timeout = TestTimeouts.Flow)]
    public void TestMethods_InThisAssembly_AllHaveATimeout() =>
        typeof(ConventionTests).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Select(m => (Method: m, Fact: m.GetCustomAttribute<FactAttribute>()))
            .Where(m => m.Fact is not null)
            .Should().NotBeEmpty().And.OnlyContain(m => m.Fact!.Timeout > 0);

    private static bool IsQuery(Type messageType) =>
        messageType.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IQuery<>));

    private static bool IsResultOrNothing(Type returnType)
    {
        if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() is var open && (open == typeof(Task<>) || open == typeof(ValueTask<>)))
        {
            returnType = returnType.GetGenericArguments()[0];
        }

        return returnType == typeof(void) || returnType == typeof(Task) || returnType == typeof(ValueTask)
            || (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Result<,>));
    }

    private static string GeneratedHandler(string prefix)
    {
        var handlers = Path.Combine(RepositoryPaths.GeneratedCode, "WolverineHandlers");
        return File.ReadAllText(Directory.GetFiles(handlers, $"{prefix}*.cs").Single());
    }
}
