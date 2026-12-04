using System.Security.AccessControl;
using System.Security.Principal;

namespace iPath.Similarity.Storage;

// Vectors and the spot-check page are derived case content: they never lie inside a git checkout or the Files root (the
// same overlap idea as FileSettings.RefuseWritableFoldersOnTheShare), and they are created readable by this user only.
public static class DataFolderGuard
{
    public static string DefaultFilesRoot { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "iPath", "files");

    public static void Check(string path, string? filesRoot)
    {
        var full = Resolved(path);
        if ((InsideCheckout(full) ?? InsideCheckout(Path.GetFullPath(path))) is { } checkout)
        {
            throw new InvalidOperationException($"'{full}' lies inside a git checkout ({checkout}); vectors and spot-check pages must live outside the repository.");
        }

        foreach (var root in new[] { DefaultFilesRoot, filesRoot }.Where(r => !string.IsNullOrWhiteSpace(r)))
        {
            var files = Resolved(root!);
            if (IsSameOrInside(full, files) || IsSameOrInside(files, full))
            {
                throw new InvalidOperationException($"'{full}' overlaps the Files root '{files}'; use a separate folder.");
            }
        }
    }

    // Only a folder created here is locked down; an existing one is left as the user set it up.
    public static void EnsureFolder(string folder)
    {
        if (Directory.Exists(folder))
        {
            return;
        }

        Directory.CreateDirectory(folder);
        RestrictToCurrentUser(folder, directory: true);
    }

    public static void RestrictToCurrentUser(string path, bool directory)
    {
        if (OperatingSystem.IsWindows())
        {
            var user = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("The current Windows user could not be determined.");
            if (directory)
            {
                var info = new DirectoryInfo(path);
                var security = new DirectorySecurity();
                security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                info.SetAccessControl(security);
            }
            else
            {
                var info = new FileInfo(path);
                var security = new FileSecurity();
                security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, AccessControlType.Allow));
                info.SetAccessControl(security);
            }
        }
        else
        {
            File.SetUnixFileMode(path, directory
                ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                : UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    public static bool IsSameOrInside(string path, string folder)
    {
        var inside = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var outer = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var prefix = outer + Path.DirectorySeparatorChar;
        return string.Equals(inside, outer, StringComparison.OrdinalIgnoreCase) || inside.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    // The data folder is a folder of ours: new, empty, or the one an earlier sidecar run left (it holds similarity.db). Anything else could be
    // a folder with other content that this process would then fill and lock down.
    public static void CheckDataFolder(string path, string? filesRoot)
    {
        Check(path, filesRoot);
        if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any() && !File.Exists(Path.Combine(path, "similarity.db")))
        {
            throw new InvalidOperationException($"'{Path.GetFullPath(path)}' exists and is not empty; use a new or empty folder (or the folder of an earlier sidecar run) for the vector file.");
        }
    }

    // A warning (no case data in it) for a folder that a sync client probably copies off this machine; null when none is recognised.
    public static string? CloudSyncWarning(string path)
    {
        string[] markers = ["OneDrive", "Dropbox", "Google Drive", "GoogleDrive", "iCloud", "Box", "Nextcloud", "pCloud", "MEGA", "Sync"];
        foreach (var part in Path.GetFullPath(path).Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            var hit = markers.FirstOrDefault(m => part.StartsWith(m, StringComparison.OrdinalIgnoreCase));
            if (hit is not null)
            {
                return $"Warning: the target folder looks cloud-synced ({hit}); the file would leave this machine.";
            }
        }

        return null;
    }

    public static bool IsLink(string path)
    {
        var info = new FileInfo(path);
        return info.Exists && (info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint));
    }

    private static string? InsideCheckout(string full)
    {
        for (var dir = new DirectoryInfo(full); dir is not null; dir = dir.Parent)
        {
            var git = Path.Combine(dir.FullName, ".git");
            if (Directory.Exists(git) || File.Exists(git))
            {
                return dir.FullName;
            }
        }

        return null;
    }

    // Every component of the path is resolved, so a link or junction anywhere above the folder is followed, not only one at the end.
    private static string Resolved(string path)
    {
        var full = Path.GetFullPath(path);
        var current = Path.GetPathRoot(full)!;
        foreach (var part in full[current.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            try
            {
                if (new DirectoryInfo(current).ResolveLinkTarget(returnFinalTarget: true) is { } target)
                {
                    current = target.FullName;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }

        return Path.TrimEndingDirectorySeparator(current);
    }
}
