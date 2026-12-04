using System.Diagnostics;
using iPath.Infrastructure.Persistence;

namespace iPath.Api.Tests.Infrastructure;

// The API host as an operator starts it for a command: a process of the host's own build output (in the test output,
// JasperFx's command discovery would load the test assemblies), the Production environment, standard input redirected.
public static class CliHost
{
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(90);

    public static async Task<(int Exit, string Output)> RunAsync(
        DatabaseProvider provider,
        string connectionString,
        string? input,
        string[] args,
        bool includeMail,
        CancellationToken ct)
    {
        var testOutput = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var hostOutput = Path.Combine(RepositoryPaths.Root, "src", "iPath.Api", "bin", testOutput.Parent!.Name, testOutput.Name);
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = hostOutput,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(Path.Combine(hostOutput, "iPath.Api.dll"));
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        start.Environment["DOTNET_ENVIRONMENT"] = "Production";
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment["Database__Provider"] = provider.ToString();
        start.Environment[$"ConnectionStrings__{provider}"] = connectionString;
        start.Environment["App__PublicBaseUrl"] = ApiFactory.PublicBaseUrl;
        if (includeMail)
        {
            start.Environment["Mail__SenderAddress"] = ApiFactory.SenderAddress;
        }

        using var process = Process.Start(start)!;
        await process.StandardInput.WriteAsync(input ?? string.Empty);
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(CommandTimeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        return (process.ExitCode, await stdout + await stderr);
    }
}
