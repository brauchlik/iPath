using System.Text.Json;
using System.Text.RegularExpressions;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using iPath.Infrastructure.Development;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Admin;

public sealed partial class SeedCommandTests
{
    // The flag is the first guard: absent, empty or false, in every environment, the command refuses before it opens the database.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(null, "Development")]
    [InlineData("false", "Development")]
    [InlineData("", "Production")]
    public async Task SeedDemo_NotEnabled_Exit1AndNothingWritten(string? enabled, string environment)
    {
        var settings = enabled is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["Demo__Enabled"] = enabled };

        var (exit, output) = await RunDemoAsync(environment, settings);

        exit.Should().Be(1, output);
        output.Should().Contain("Demo:Enabled");
        await using var db = Context();
        (await db.Users.CountAsync(Ct)).Should().Be(0);
        (await db.Communities.CountAsync(Ct)).Should().Be(0);
    }

    // The generated passwords of viewer and author are printed once, on the console, and nowhere else in the output; the second run prints none.
    // demo-admin's password is not one of them.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SeedDemo_EnabledTwice_FirstPrintsEachPasswordOnceSecondChangesNothing()
    {
        var (exit, output) = await RunDemoAsync("Production", Enabled());

        exit.Should().Be(0, output);
        var passwords = SignInLine().Matches(output).Select(m => m.Groups[2].Value).ToList();
        passwords.Should().HaveCount(2);
        SignInLine().Matches(output).Select(m => m.Groups[1].Value).Should().BeEquivalentTo(DemoContent.ViewerUserName, DemoContent.AuthorUserName);
        foreach (var password in passwords)
        {
            Regex.Count(output, Regex.Escape(password)).Should().Be(1, "the password is printed once and never logged");
        }

        await using var db = Context();
        (await db.Cases.CountAsync(Ct)).Should().Be(DemoContent.Cases.Length);
        var before = (await db.Users.CountAsync(Ct), await db.Cases.CountAsync(Ct), await db.AuditLog.CountAsync(Ct));

        var (secondExit, secondOutput) = await RunDemoAsync("Production", Enabled());

        secondExit.Should().Be(0, secondOutput);
        secondOutput.Should().Contain("Nothing to do");
        SignInLine().Matches(secondOutput).Should().BeEmpty();
        foreach (var password in passwords)
        {
            secondOutput.Should().NotContain(password);
        }

        await using var after = Context();
        (await after.Users.CountAsync(Ct), await after.Cases.CountAsync(Ct), await after.AuditLog.CountAsync(Ct)).Should().Be(before);
    }

    // Without the option the admin's password is printed nowhere: no word of the whole output verifies against the stored hash.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SeedDemo_WithoutTheAdminOption_AdminPasswordIsPrintedNowhere()
    {
        var run = await RunSplitAsync(["seed-demo"], "Production", DemoBaseUrl, Enabled(Supplied), null);

        run.Exit.Should().Be(0, run.Stderr);
        var admin = await AdminAsync();
        var words = Regex.Split(run.Stdout + run.Stderr, @"\s+").Where(w => w.Length >= 8).Distinct().ToList();
        words.Should().NotBeEmpty();
        words.Where(w => Verifies(admin, w)).Should().BeEmpty();
        (run.Stdout + run.Stderr).Should().Contain("cannot sign in");
    }

    // The option: stdout is exactly the one line, the password, which opens demo-admin's account; stderr holds the rest and not the password.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SeedDemo_WithTheAdminOption_StdoutIsOnlyTheAdminPasswordAndStderrNeverHasIt()
    {
        var run = await RunSplitAsync(["seed-demo", "--admin-password-to-stdout"], "Production", DemoBaseUrl, Enabled(Supplied), null);

        run.Exit.Should().Be(0, run.Stderr);
        run.Stdout.Should().MatchRegex(@"^\S{10,}\n$");
        var password = run.Stdout.TrimEnd('\n');
        Verifies(await AdminAsync(), password).Should().BeTrue();
        Verifies(await UserAsync(DemoContent.ViewerUserName), password).Should().BeFalse("the supplied Demo:Password is not the admin's");
        run.Stderr.Should().NotContain(password).And.Contain("Created:");
        (await UserAsync(DemoContent.ViewerUserName)).Should().Match<User>(u => Verifies(u, Supplied));
        (await UserAsync(DemoContent.AuthorUserName)).Should().Match<User>(u => Verifies(u, Supplied));
    }

    // A generated viewer and author password goes to stderr in this mode, so stdout stays the one line.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SeedDemo_WithTheAdminOptionAndGeneratedPasswords_StdoutStillHasOneLine()
    {
        var run = await RunSplitAsync(["seed-demo", "--admin-password-to-stdout"], "Production", DemoBaseUrl, Enabled(), null);

        run.Exit.Should().Be(0, run.Stderr);
        run.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Should().ContainSingle();
        SignInLine().Matches(run.Stderr).Should().HaveCount(2);
        SignInLine().Matches(run.Stdout).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SeedDemo_WithTheAdminOptionTwice_SecondRunPrintsNothingOnStdoutAndKeepsThePassword()
    {
        var first = await RunSplitAsync(["seed-demo", "--admin-password-to-stdout"], "Production", DemoBaseUrl, Enabled(Supplied), null);
        var hash = (await AdminAsync()).PasswordHash;

        var second = await RunSplitAsync(["seed-demo", "--admin-password-to-stdout"], "Production", DemoBaseUrl, Enabled(Supplied), null);

        first.Exit.Should().Be(0, first.Stderr);
        second.Exit.Should().Be(0, second.Stderr);
        second.Stdout.Should().BeEmpty();
        second.Stderr.Should().Contain("Nothing to do");
        (await AdminAsync()).PasswordHash.Should().Be(hash);
    }

    // A refusal hands out nothing: stdout stays empty, whatever the option says.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SeedDemo_WithTheAdminOptionButRefused_ExitsWith1AndStdoutIsEmpty(bool enabled)
    {
        await using (var db = Context())
        {
            await db.Database.MigrateAsync(Ct);
            db.Users.Add(User.Import(Guid.CreateVersion7(), "legacy", "legacy@example.test", true, AccountStatus.Active, null, "wrapped", DateTimeOffset.UtcNow));
            await db.SaveChangesAsync(Ct);
        }

        var run = await RunSplitAsync(["seed-demo", "--admin-password-to-stdout"], "Production", DemoBaseUrl, enabled ? Enabled(Supplied) : new Dictionary<string, string>(), null);

        run.Exit.Should().Be(1);
        run.Stdout.Should().BeEmpty();
        run.Stderr.Should().NotBeEmpty();
    }

    private async Task<User> AdminAsync() => await UserAsync(DemoContent.AdminUserName);

    private async Task<User> UserAsync(string userName)
    {
        await using var db = Context();
        return await db.Users.AsNoTracking().SingleAsync(u => u.UserName == userName, Ct);
    }

    private static bool Verifies(User user, string password) =>
        new PasswordHasher<User>().VerifyHashedPassword(user, user.PasswordHash!, password) != PasswordVerificationResult.Failed;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SeedDemo_PasswordFromEnvironment_IsNeverPrinted()
    {
        var (exit, output) = await RunDemoAsync("Production", Enabled(Supplied));

        exit.Should().Be(0, output);
        output.Should().NotContain(Supplied);
        SignInLine().Matches(output).Should().BeEmpty();
    }

    // No shipped file switches the flag on: the appsettings files, and everything under deploy/ (env files, units,
    // container and IIS settings), in either spelling, nested or flat.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Shipped_ConfigurationFiles_NeverEnableDemo()
    {
        var files = Directory.GetFiles(Path.Combine(RepositoryPaths.Root, "src", "iPath.Api"), "appsettings*.json").ToList();
        var deploy = Path.Combine(RepositoryPaths.Root, "deploy");
        if (Directory.Exists(deploy))
        {
            files.AddRange(Directory.GetFiles(deploy, "*", SearchOption.AllDirectories));
        }

        foreach (var file in files)
        {
            var text = await File.ReadAllTextAsync(file, Ct);
            EnabledSetting().IsMatch(text).Should().BeFalse($"{file} must not turn the demo seed on");
            if (file.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                using var settings = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                settings.RootElement.TryGetProperty("Demo", out var demo).Should().BeFalse($"{file} has a Demo section");
                settings.RootElement.TryGetProperty("Demo:Enabled", out _).Should().BeFalse(file);
            }
        }
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Demo__Enabled=true", true)]
    [InlineData("Environment=\"Demo__Enabled=True\"", true)]
    [InlineData("\"Demo:Enabled\": true", true)]
    [InlineData("<environmentVariable name=\"DEMO__ENABLED\" value=\"1\" />", true)]
    [InlineData("Demo__Enabled=false", false)]
    [InlineData("# never set Demo__Enabled in production", false)]
    public void EnabledSetting_Spellings_MatchOnlyAnEnablingValue(string line, bool matches) =>
        EnabledSetting().IsMatch(line).Should().Be(matches);

    [GeneratedRegex(@"demo(__|:)enabled[^\n]{0,40}?\b(true|1|yes|on)\b", RegexOptions.IgnoreCase)]
    private static partial Regex EnabledSetting();

    [GeneratedRegex(@"^\s+(demo-\w+)\s+(\S+)\s*$", RegexOptions.Multiline)]
    private static partial Regex SignInLine();

    private const string Supplied = "Env-supplied-Pw-77!";

    private static Dictionary<string, string> Enabled(string? password = null)
    {
        var settings = new Dictionary<string, string> { ["Demo__Enabled"] = "true" };
        if (password is not null)
        {
            settings["Demo__Password"] = password;
        }

        return settings;
    }
}
