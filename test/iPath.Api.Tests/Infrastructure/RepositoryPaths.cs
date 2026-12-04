namespace iPath.Api.Tests.Infrastructure;

public static class RepositoryPaths
{
    public static string Root
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "iPath.slnx")))
            {
                directory = directory.Parent;
            }

            return directory?.FullName ?? throw new InvalidOperationException("Repository root (iPath.slnx) not found.");
        }
    }

    public static string GeneratedCode => Path.Combine(Root, "src", "iPath.Api", "Internal", "Generated");
}
