namespace iPath.Api.Admin;

// seed-demo --admin-password-to-stdout hands a secret out on stdout, so nothing else may write there: not the log sink, not the
// command discovery. The redirect has to happen before the host is built, hence Program calls this first.
public static class StdoutGuard
{
    public const string SeedDemoCommandName = "seed-demo";
    public const string AdminPasswordOption = "--admin-password-to-stdout";

    private static TextWriter? _original;

    public static TextWriter Original => _original ?? Console.Out;

    public static void RedirectIfRequested(string[] args)
    {
        if (args.Contains(SeedDemoCommandName, StringComparer.Ordinal) && args.Contains(AdminPasswordOption, StringComparer.Ordinal))
        {
            _original ??= Console.Out;
            Console.SetOut(Console.Error);
        }
    }
}
