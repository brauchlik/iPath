using iPath.Infrastructure;
using iPath.Infrastructure.Identity;
using JasperFx.CommandLine;

namespace iPath.Api.Admin;

public sealed class CreateAdminInput : NetCoreInput
{
    [Description("The email address of the new admin")]
    public string Email { get; set; } = string.Empty;

    [Description("The user name of the new admin")]
    public string UserName { get; set; } = string.Empty;

    [Description("Generate the password and show it once, instead of asking for it")]
    public bool GeneratePasswordFlag { get; set; }

    [Description("Create the admin although a system admin exists already (recovery)")]
    public bool ForceFlag { get; set; }

    [Description("Who runs it, for the audit entries; defaults to the operating system user")]
    public string? ByFlag { get; set; }
}

// The first admin of a fresh installation, run once on the server (no default account exists in Production; seed-dev is
// Development only). The password is never an argument: typed twice, hidden (read from redirected input in scripts and
// tests), or generated and shown once. The account must choose its own password at the first sign-in. No mail is needed.
//   dotnet iPath.Api.dll create-admin <email> <user-name> [--generate-password] [--force] [--by <name>]
// Exit code 0: created. 1: refused (an admin exists, address or user name taken or invalid, password refused).
[Description("Creates the first system admin from the server's shell (audited as system/CLI)", Name = "create-admin")]
public sealed class CreateAdminCommand : JasperFxAsyncCommand<CreateAdminInput>
{
    public override async Task<bool> Execute(CreateAdminInput input)
    {
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };

        string? password = null;
        if (!input.GeneratePasswordFlag)
        {
            password = HiddenPrompt.Read("Password: ");
            var repeated = HiddenPrompt.Read("Repeat it: ");
            if (string.IsNullOrEmpty(password) || password != repeated)
            {
                Console.WriteLine("The two passwords are empty or differ; nothing changed.");
                return false;
            }
        }

        using var host = input.BuildHost();
        await host.Services.PrepareDatabaseAsync(cancel.Token);
        await using var scope = host.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<AdminCreation>()
            .CreateAsync(new AdminCreationRequest(input.Email, input.UserName, password, input.ByFlag ?? Environment.UserName, input.ForceFlag), cancel.Token);

        Console.WriteLine(result.Outcome switch
        {
            AdminCreationOutcome.Created => "Admin created. The account must choose a new password at the first sign-in.",
            AdminCreationOutcome.AdminExists => "A system admin exists already; nothing changed. Add --force to create another one.",
            AdminCreationOutcome.InvalidEmail => "The email address is not valid; nothing changed.",
            AdminCreationOutcome.InvalidUserName => "The user name is not valid; nothing changed.",
            AdminCreationOutcome.EmailTaken => "An account with this email address exists already; nothing changed.",
            AdminCreationOutcome.UserNameTaken => "An account with this user name exists already; nothing changed.",
            AdminCreationOutcome.WeakPassword => $"The password breaks the rules; nothing changed:{Environment.NewLine}  {string.Join($"{Environment.NewLine}  ", result.Broken)}",
            _ => "The database was changed at the same time; nothing changed. Run the command again.",
        });
        if (result.GeneratedPassword is { } generated)
        {
            Console.WriteLine($"Generated password (shown once, not stored): {generated}");
        }

        return result.Outcome == AdminCreationOutcome.Created;
    }
}
