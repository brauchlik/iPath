using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using iPath.Api.Admin;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration.UserSecrets;

namespace iPath.Api.Tests.Admin;

public sealed partial class SeedCommandTests
{
    // Whatever else is configured: the Seed values are set, and the command still refuses before it writes anything.
    // Both environment variables carry the same name here; a name switched on a server (-e, DOTNET_ENVIRONMENT) is
    // what the loopback guard and the unpublished appsettings.Development.json are for.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("Testing")]
    public async Task SeedDev_OutsideDevelopment_Exit1AndNothingWritten(string environment)
    {
        var (exit, output) = await RunDevAsync(environment, new Dictionary<string, string>
        {
            ["Seed__Admin__Email"] = Mailpit.Recipient("seed"),
            ["Seed__Admin__UserName"] = TestAccounts.NewUserName("seed"),
            ["Seed__Admin__Password"] = TestAccounts.Password,
        });

        exit.Should().Be(1, output);
        output.Should().Contain($"seed-dev runs only in the Development environment, not in '{environment}'; nothing changed.");
        await using var db = Context();
        (await db.Users.CountAsync(Ct)).Should().Be(0);
        (await db.Communities.CountAsync(Ct)).Should().Be(0);
        (await db.TermsVersions.CountAsync(Ct)).Should().Be(0);
    }

    // The defaults of appsettings.Development.json: an admin whose password the console never shows.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SeedDev_Development_Exit0PrintsWhatItCreatedWithoutThePassword()
    {
        var defaults = DevelopmentDefaults();

        var (exit, output) = await RunDevAsync("Development");

        exit.Should().Be(0, output);
        output.Should().Contain("Created:").And.Contain(defaults.UserName).And.Contain("Community \"iPath\" (slug ipath)");
        output.Should().NotContain(defaults.Password);
        defaults.Email.Should().EndWith(".localhost", "mail to the development admin stays local");
        await using var db = Context();
        (await db.Users.Select(u => u.Email).ToListAsync(Ct)).Should().Contain(defaults.Email);
    }

    // The second guard: in Development, too, the command refuses unless the UI's public address is this machine.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("https://ipath.example.org/")]
    [InlineData("http://localhost.example.org/")]
    [InlineData("http://localhost@ipath.example.org/")]
    public async Task SeedDev_PublicBaseUrlNotLoopback_Exit1AndNothingWritten(string publicBaseUrl)
    {
        var (exit, output) = await RunDevAsync("Development", new Dictionary<string, string> { ["App__PublicBaseUrl"] = publicBaseUrl });

        exit.Should().Be(1, output);
        output.Should().Contain("seed-dev runs only when App:PublicBaseUrl is a loopback address (localhost, *.localhost, 127.0.0.1, [::1]); nothing changed.");
        await using var db = Context();
        (await db.Users.CountAsync(Ct)).Should().Be(0);
        (await db.Communities.CountAsync(Ct)).Should().Be(0);
        (await db.TermsVersions.CountAsync(Ct)).Should().Be(0);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("http://localhost:5173/", true)]
    [InlineData("https://LOCALHOST/", true)]
    [InlineData("http://ipath.localhost:5080/", true)]
    [InlineData("http://127.0.0.1:5080/", true)]
    [InlineData("http://[::1]:5080/", true)]
    [InlineData("https://ipath.example.org/", false)]
    [InlineData("http://localhost.example.org/", false)]
    [InlineData("http://localhost@ipath.example.org/", false)]
    [InlineData("http://127.0.0.1.example.org/", false)]
    [InlineData("ftp://localhost/", false)]
    [InlineData("localhost", false)]
    [InlineData(null, false)]
    public void IsLoopback_PublicBaseUrl_TrueOnlyForThisMachine(string? publicBaseUrl, bool expected) =>
        SeedDevCommand.IsLoopback(publicBaseUrl).Should().Be(expected);

    // Fix 5 (review): --legacy-users sits behind the same two guards as the rest of seed-dev.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Production", LoopbackBaseUrl, "seed-dev runs only in the Development environment")]
    [InlineData("Development", "https://ipath.example.org/", "seed-dev runs only when App:PublicBaseUrl is a loopback address")]
    public async Task SeedDevLegacyUsers_EitherGuardFails_Exit1AndNothingWritten(string environment, string publicBaseUrl, string refusal)
    {
        var (exit, output) = await RunDevAsync(
            environment,
            new Dictionary<string, string> { ["App__PublicBaseUrl"] = publicBaseUrl },
            null,
            "--legacy-users",
            "2");

        exit.Should().Be(1, output);
        output.Should().Contain(refusal);
        await using var db = Context();
        (await db.Users.CountAsync(Ct)).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SeedDevLegacyUsers_Development_Exit0AndTheAccountsCreated()
    {
        var (exit, output) = await RunDevAsync("Development", null, null, "--legacy-users", "2");

        exit.Should().Be(0, output);
        output.Should().Contain("legacy.2@old-ipath.localhost").And.NotContain("simple1");
        await using var db = Context();
        (await db.Users.CountAsync(u => u.ImportedOn != null, Ct)).Should().Be(2);
    }

    // A developer who overrides the seed in their shell or user secrets does not change what these tests see.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SeedDev_DeveloperShellAndUserSecretsOverrideSeed_ChildSeesNeither()
    {
        var developerHome = Directory.CreateTempSubdirectory("ipath-seed-dev-").FullName;
        try
        {
            var secretsId = typeof(SeedDevCommand).Assembly.GetCustomAttribute<UserSecretsIdAttribute>()!.UserSecretsId;
            foreach (var folder in new[] { Path.Combine(developerHome, "Microsoft", "UserSecrets", secretsId), Path.Combine(developerHome, ".microsoft", "usersecrets", secretsId) })
            {
                Directory.CreateDirectory(folder);
                await File.WriteAllTextAsync(Path.Combine(folder, "secrets.json"), "{ \"Seed:Admin:UserName\": \"secret name\" }", Ct);
            }

            var developer = CurrentEnvironment();
            developer["APPDATA"] = developerHome;
            developer["HOME"] = developerHome;
            developer["Seed__Admin__Password"] = "short";

            var (exit, output) = await RunDevAsync("Development", developerEnvironment: developer);

            exit.Should().Be(0, output);
            var defaults = DevelopmentDefaults();
            await using var db = Context();
            (await db.Users.SingleAsync(u => u.Email == defaults.Email, Ct)).UserName.Should().Be(defaults.UserName);
        }
        finally
        {
            Directory.Delete(developerHome, recursive: true);
        }
    }

    // appsettings.Development.json holds the development password: a published install must not have it, so seed-dev
    // fails closed there. Asked of MSBuild's evaluation of the project, as publish sees it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Publish_AppsettingsDevelopment_NeverCopied()
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in new[] { "msbuild", Path.Combine(RepositoryPaths.Root, "src", "iPath.Api", "iPath.Api.csproj"), "-getItem:Content", "-p:Configuration=Release", "-nologo" })
        {
            start.ArgumentList.Add(argument);
        }

        // The test runner may have been started by MSBuild; its variables would point the evaluation elsewhere.
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("MSBuild", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            start.Environment.Remove(key);
        }

        var run = await WaitAsync(start);
        var (exit, output) = (run.Exit, run.Stdout + run.Stderr);

        exit.Should().Be(0, output);
        using var items = JsonDocument.Parse(output);
        items.RootElement.GetProperty("Items").GetProperty("Content").EnumerateArray()
            .Single(item => item.GetProperty("Identity").GetString() == "appsettings.Development.json")
            .GetProperty("CopyToPublishDirectory").GetString().Should().Be("Never");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SeedDev_SecondRun_Exit0AndNothingToDo()
    {
        (await RunDevAsync("Development")).Exit.Should().Be(0);

        var (exit, output) = await RunDevAsync("Development");

        exit.Should().Be(0, output);
        output.Should().Contain("Nothing to do: the database is seeded already.").And.NotContain("Created:");
    }

    // A conflict the seed cannot resolve (here: a password that breaks the rules) is exit code 1.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SeedDev_AdminCannotBeCreated_Exit1()
    {
        var (exit, output) = await RunDevAsync("Development", new Dictionary<string, string> { ["Seed__Admin__Password"] = "short" });

        exit.Should().Be(1, output);
        output.Should().Contain("Seed:Admin:Password does not meet the password rules; nothing changed.");
    }

    // appsettings.json, the file every environment reads, has no Seed defaults.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Appsettings_AllEnvironments_HaveNoSeedSection()
    {
        using var settings = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(RepositoryPaths.Root, "src", "iPath.Api", "appsettings.json"), Ct));

        settings.RootElement.TryGetProperty("Seed", out _).Should().BeFalse();
    }

    private static (string Email, string UserName, string Password) DevelopmentDefaults()
    {
        using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(HostOutput, "appsettings.Development.json")));
        var admin = settings.RootElement.GetProperty("Seed").GetProperty("Admin");
        return (admin.GetProperty("Email").GetString()!, admin.GetProperty("UserName").GetString()!, admin.GetProperty("Password").GetString()!);
    }
}
