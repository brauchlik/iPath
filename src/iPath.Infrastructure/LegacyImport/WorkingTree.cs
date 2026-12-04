namespace iPath.Infrastructure.LegacyImport;

public static class WorkingTree
{
    public static bool Contains(string path)
    {
        for (var directory = new FileInfo(Path.GetFullPath(path)).Directory; directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, ".git")) || File.Exists(Path.Combine(directory.FullName, ".git")))
            {
                return true;
            }
        }

        return false;
    }
}
