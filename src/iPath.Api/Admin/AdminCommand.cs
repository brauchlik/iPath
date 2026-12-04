using System.Text;
using iPath.Infrastructure;
using iPath.Infrastructure.Accounts;
using JasperFx.CommandLine;

namespace iPath.Api.Admin;

public sealed class AdminInput : NetCoreInput
{
    [Description("unlock, unban, reset-password or reset-2fa")]
    public string Action { get; set; } = string.Empty;

    [Description("The account: its email address or its user name")]
    public string Account { get; set; } = string.Empty;

    [Description("Who runs it, for the audit entry; defaults to the operating system user")]
    public string? ByFlag { get; set; }
}

// D1, break glass: an operator with shell access on the server runs the Api binary with a command instead of the web
// server, against the same configuration and database. Shell access is the authorization; there is no network
// endpoint. Every change is audited as the system's, "via CLI", with the operator.
//   iPath.Api admin unlock <email-or-username>          the account lockout and every per-address block
//   iPath.Api admin unban <email-or-username>
//   iPath.Api admin reset-password <email-or-username>  asks for the new password twice, hidden; never an argument
//   iPath.Api admin reset-2fa <email-or-username>       clears the authenticator app and the recovery codes (ADMIN2FA1)
// Exit code 0: done, or nothing to do. 1: unknown account, unknown action, a refused password, or a conflict.
[Description("Break-glass account commands for the server's shell: unlock, unban, reset-password, reset-2fa (audited as system/CLI)", Name = "admin")]
public sealed class AdminCommand : JasperFxAsyncCommand<AdminInput>
{
    public const string Unlock = "unlock";
    public const string Unban = "unban";
    public const string ResetPassword = "reset-password";
    public const string ResetTwoFactor = "reset-2fa";

    public override async Task<bool> Execute(AdminInput input)
    {
        var action = input.Action.Trim().ToLowerInvariant();
        if (action is not (Unlock or Unban or ResetPassword or ResetTwoFactor))
        {
            Console.WriteLine($"Unknown action '{input.Action}': use {Unlock}, {Unban}, {ResetPassword} or {ResetTwoFactor}.");
            return false;
        }

        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };

        string? password = null;
        if (action == ResetPassword)
        {
            password = HiddenPrompt.Read("New password: ");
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
        var breakGlass = scope.ServiceProvider.GetRequiredService<BreakGlass>();
        var by = input.ByFlag ?? Environment.UserName;
        var result = action switch
        {
            Unlock => await breakGlass.UnlockAsync(input.Account, by, cancel.Token),
            Unban => await breakGlass.UnbanAsync(input.Account, by, cancel.Token),
            ResetTwoFactor => await breakGlass.ResetTwoFactorAsync(input.Account, by, cancel.Token),
            _ => await breakGlass.ResetPasswordAsync(input.Account, password!, by, cancel.Token),
        };

        // Straight to the console: the operator typed the account, the logs never get it, and nobody gets the password.
        Console.WriteLine(result.Outcome switch
        {
            BreakGlassOutcome.Done => action switch
            {
                Unlock => "Unlocked: the account lockout and every per-address block are lifted.",
                Unban => "Unbanned.",
                ResetTwoFactor => "Two-factor authentication is cleared: the account has no authenticator app and no recovery codes. The owner sets it up again in the profile.",
                _ => "Password set. The account's sessions have ended; the owner must choose a new password at the next sign-in.",
            },
            BreakGlassOutcome.NothingToDo => action == ResetTwoFactor ? "The account has no two-factor authentication; nothing changed." : "The account is not banned; nothing changed.",
            BreakGlassOutcome.WeakPassword => $"The password breaks the rules; nothing changed:{Environment.NewLine}  {string.Join($"{Environment.NewLine}  ", result.Broken)}",
            BreakGlassOutcome.ConcurrentChange => "The account was changed at the same time on every attempt; nothing changed. Run the command again.",
            _ => "No account has this email address or user name.",
        });
        return result.Outcome is BreakGlassOutcome.Done or BreakGlassOutcome.NothingToDo;
    }
}

// Reads a line without echoing it. Redirected input (a script, the tests) is read as it comes: there is nothing to hide
// on a terminal then.
internal static class HiddenPrompt
{
    public static string? Read(string label)
    {
        Console.Write(label);
        if (Console.IsInputRedirected)
        {
            var line = Console.In.ReadLine();
            Console.WriteLine();
            return line;
        }

        var typed = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                break;
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (typed.Length > 0)
                {
                    typed.Length--;
                }

                continue;
            }

            if (!char.IsControl(key.KeyChar))
            {
                typed.Append(key.KeyChar);
            }
        }

        Console.WriteLine();
        return typed.ToString();
    }
}
