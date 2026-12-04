using System.Runtime.InteropServices;

namespace iPath.Similarity.Storage;

// The sqlite-vec library is loaded by absolute path from the application folder, never by a name the loader would search for,
// and the sidecar does not start when it is missing.
public static class NativeExtension
{
    public static string VecPath(string? baseDirectory = null)
    {
        var root = baseDirectory ?? AppContext.BaseDirectory;
        var (rid, file) = OperatingSystem.IsWindows() ? ("win", "vec0.dll") : OperatingSystem.IsMacOS() ? ("osx", "vec0.dylib") : ("linux", "vec0.so");
        var arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        var path = Path.Combine(root, "runtimes", $"{rid}-{arch}", "native", file);
        if (!File.Exists(path))
        {
            throw new InvalidOperationException($"The sqlite-vec library was not found at '{path}'; the sidecar does not start without it.");
        }

        return path;
    }
}
