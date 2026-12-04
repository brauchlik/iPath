using iPath.Application.Accounts;
using iPath.Domain.Accounts;

namespace iPath.Api.Tests.Accounts;

// The account's own takeover rules, without a host (pure domain logic of the Identity user).
public sealed class UserTakeoverTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact(Timeout = TestTimeouts.Flow)]
    public void ExpireTakeover_TakenOverAccount_ChangesNothing()
    {
        var user = Imported(AccountStatus.Active);
        user.TakeOver(TakeoverMethods.PasswordReset, Now);
        user.ClearDomainEvents();

        user.ExpireTakeover(Now.AddMonths(7));

        user.Should().BeEquivalentTo(new { Status = AccountStatus.Active, DomainEvents = Array.Empty<object>() });
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(AccountStatus.Active, AccountStatus.Disabled)]
    [InlineData(AccountStatus.Disabled, AccountStatus.Disabled)]
    [InlineData(AccountStatus.Banned, AccountStatus.Banned)]
    public void ExpireTakeover_NotTakenOver_HashGoneAndActiveDisabled(AccountStatus before, AccountStatus after)
    {
        var user = Imported(before);

        user.ExpireTakeover(Now);

        user.Should().BeEquivalentTo(new { Status = after, LegacyPasswordHash = (string?)null });
        user.DomainEvents.Should().ContainSingle().Which.Should().Be(new LegacyTakeoverExpired(user.Id, before == AccountStatus.Active, Now));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void TakeOver_SecondTime_KeepsTheFirstDateAndRaisesNoEvent()
    {
        var user = Imported(AccountStatus.Active);
        user.TakeOver(TakeoverMethods.LegacyPassword, Now);
        user.ClearDomainEvents();

        user.TakeOver("Google", Now.AddDays(1));

        user.Should().BeEquivalentTo(new { TakenOverOn = (DateTimeOffset?)Now, DomainEvents = Array.Empty<object>() });
    }

    // Fix 6: the re-import marker does not protect an account from the end of the takeover window.
    [Fact(Timeout = TestTimeouts.Flow)]
    public void ConfirmEmail_ImportedAccount_MarkedKeepOnReimportButStillExpires()
    {
        var user = User.Import(Guid.CreateVersion7(), "legacy", "legacy@example.test", false, AccountStatus.Active, null, "wrapped", Now.AddMonths(-7));

        user.ConfirmEmail(Now);
        user.ExpireTakeover(Now.AddDays(1));

        user.Should().BeEquivalentTo(new { KeepOnReimport = true, Status = AccountStatus.Disabled, LegacyPasswordHash = (string?)null });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void ConfirmEmail_AccountNotImported_NotMarked()
    {
        var user = User.Register(Guid.CreateVersion7(), "native", "native@example.test", RegistrationMethods.EmailAndPassword, false, Now);

        user.ConfirmEmail(Now);

        user.KeepOnReimport.Should().BeFalse();
    }

    // The CLI refuses a report path inside a git working tree, where it could be committed.
    [Fact(Timeout = TestTimeouts.Flow)]
    public void ImportCommand_ReportPathInsideTheRepository_Refused()
    {
        iPath.Api.LegacyImport.ImportLegacyUsersCommand.InsideWorkingTree(Path.Combine(RepositoryPaths.Root, "docs", "report.txt")).Should().BeTrue();
        iPath.Api.LegacyImport.ImportLegacyUsersCommand.InsideWorkingTree(Path.Combine(Path.GetTempPath(), $"ipath-{Guid.NewGuid():N}", "report.txt")).Should().BeFalse();
    }

    private static User Imported(AccountStatus status) =>
        User.Import(Guid.CreateVersion7(), "legacy", "legacy@example.test", true, status, null, "wrapped", Now.AddMonths(-7));
}
