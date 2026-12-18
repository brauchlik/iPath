using iPath.Infrastructure;
using iPath.Infrastructure.Identity;
using JasperFx.CommandLine;

namespace iPath.Api.Admin;

public sealed class GrantRoleInput : NetCoreInput
{
    [Description("The email address of the account")]
    public string Email { get; set; } = string.Empty;

    [Description("Admin, Developer or QuestionnaireAdmin")]
    public string Role { get; set; } = string.Empty;

    [Description("Who grants it, for the audit entry; defaults to the operating system user")]
    public string? ByFlag { get; set; }

    [Description("Grant even to an account that cannot sign in (banned, disabled, unconfirmed address, locked)")]
    public bool ForceFlag { get; set; }
}

// The bootstrap for a fresh installation: nobody can appoint the first system admin through the API, so the operator
// grants the role from the server's shell. Legacy id 1 never becomes admin by itself (A4 decision Q4).
//   dotnet run --project src/iPath.Api -- grant-role someone@example.org Admin [--by <name>] [--force]
// Exit code 0: granted, or the account already has the role. 1: anything else, with the reason on the console.
[Description("Grants the global role Admin, Developer or QuestionnaireAdmin to an account (audited as system/CLI)", Name = "grant-role")]
public sealed class GrantRoleCommand : JasperFxAsyncCommand<GrantRoleInput>
{
    public override async Task<bool> Execute(GrantRoleInput input)
    {
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };

        using var host = input.BuildHost();
        await host.Services.PrepareDatabaseAsync(cancel.Token);
        await using var scope = host.Services.CreateAsyncScope();
        var outcome = await scope.ServiceProvider.GetRequiredService<RoleBootstrap>()
            .GrantAsync(new RoleBootstrapRequest(input.Email, input.Role, input.ByFlag ?? Environment.UserName, input.ForceFlag), cancel.Token);

        // Straight to the console: the operator typed the address, the logs never get it.
        Console.WriteLine(outcome switch
        {
            RoleBootstrapOutcome.Granted => $"Granted {input.Role}.",
            RoleBootstrapOutcome.AlreadyInRole => $"The account already has the role {input.Role}; nothing changed.",
            RoleBootstrapOutcome.UnknownRole => "Unknown role: use Admin, Developer or QuestionnaireAdmin.",
            RoleBootstrapOutcome.CannotSignIn =>
                "The account cannot sign in (banned, disabled, locked, or its address is unconfirmed); nothing changed. Add --force to grant anyway.",
            RoleBootstrapOutcome.ConcurrentChange => "The account was changed at the same time on every attempt; nothing changed. Run the command again.",
            _ => "No account has this email address.",
        });
        return outcome is RoleBootstrapOutcome.Granted or RoleBootstrapOutcome.AlreadyInRole;
    }
}
