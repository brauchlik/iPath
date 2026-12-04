using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace SlideConverter;

/// <summary>
/// Keeps the upload link between runs, only while an upload is open (decision of 4 Dec 2026: storing is fine, risk accepted: the
/// link can only add files to one case and ends after 24 hours). Behind an interface so tests use a fake.
/// </summary>
public interface ILinkStore
{
    string? Load();
    void Save(string link);
    void Delete();

    /// <summary>Which kind of store this is ("Windows DPAPI", "Secret Service", "file, owner only"), for the report and the settings page.</summary>
    string Kind { get; }
}

/// <summary>Windows: DPAPI, bound to the current user, with an entropy value of our own. A copy of the file on another account is useless.</summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiLinkStore(string path) : ILinkStore
{
    private static readonly byte[] Entropy = "iPathSlideConverter.UploadLink.v1"u8.ToArray();

    public string Kind => "Windows DPAPI";

    public string? Load()
    {
        try
        {
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception e) when (e is IOException or CryptographicException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Save(string link)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, ProtectedData.Protect(Encoding.UTF8.GetBytes(link), Entropy, DataProtectionScope.CurrentUser));
    }

    public void Delete() => LinkFiles.Delete(path);
}

/// <summary>Linux without a keyring: a file only the owner can read (mode 0600), not encrypted.</summary>
public sealed class FileLinkStore(string path) : ILinkStore
{
    public string Kind => "file, owner only";

    public string? Load()
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8).Trim() : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Save(string link)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // A temporary file, created with its final mode, then renamed: a half-written link is never there to be read.
        var temp = path + ".tmp";
        PrivateFiles.WriteAllText(temp, link);
        File.Move(temp, path, overwrite: true);
    }

    public void Delete() => LinkFiles.Delete(path);
}

/// <summary>Linux with the Secret Service (GNOME Keyring, KWallet) through the "secret-tool" program: nothing secret on disk.</summary>
public sealed class SecretToolLinkStore : ILinkStore
{
    private static readonly string[] Attributes = ["app", "ipath-slide-converter", "kind", "upload-link"];

    public string Kind => "Secret Service";

    /// <summary>
    /// Is there a working keyring? A real round trip with a dummy value: store it, read it back, remove it. (Exit code 1 of a
    /// plain lookup also means "no service", so it proves nothing.)
    /// </summary>
    public static bool IsAvailable()
    {
        try
        {
            string[] probe = ["app", "ipath-slide-converter", "kind", "probe"];
            var (stored, _) = Run(["store", "--label=iPath Slide Converter probe", .. probe], "probe");
            if (stored != 0)
            {
                return false;
            }
            var (found, text) = Run(["lookup", .. probe], null);
            Run(["clear", .. probe], null);
            return found == 0 && text.Trim() == "probe";
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or TimeoutException)
        {
            return false;
        }
    }

    public string? Load()
    {
        try
        {
            var (code, text) = Run(["lookup", .. Attributes], null);
            return code == 0 && text.Trim() is { Length: > 0 } link ? link : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or TimeoutException)
        {
            return null;
        }
    }

    public void Save(string link)
    {
        // The link goes in through standard input, never as an argument (arguments are visible to other users).
        var (code, _) = Run(["store", "--label=iPath Slide Converter upload link", .. Attributes], link);
        if (code != 0)
        {
            throw new IOException("The secret store did not accept the link.");
        }
    }

    public void Delete()
    {
        try
        {
            Run(["clear", .. Attributes], null);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or TimeoutException)
        {
        }
    }

    private static (int Code, string Output) Run(string[] args, string? input)
    {
        var info = new ProcessStartInfo("secret-tool")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args)
        {
            info.ArgumentList.Add(a);
        }
        using var process = Process.Start(info) ?? throw new InvalidOperationException("secret-tool did not start");
        if (input is not null)
        {
            process.StandardInput.Write(input);
        }
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        _ = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(5000))
        {
            try
            {
                process.Kill();
            }
            catch (InvalidOperationException)
            {
            }
            throw new TimeoutException("secret-tool did not answer");
        }
        return (process.ExitCode, output.GetAwaiter().GetResult());
    }
}

/// <summary>The keyring first; if saving there fails later (locked, service gone), the owner-only file takes over. Reading and deleting look in both.</summary>
public sealed class FallbackLinkStore(ILinkStore primary, ILinkStore fallback) : ILinkStore
{
    private bool _usingFallback;

    public string Kind => _usingFallback ? fallback.Kind : primary.Kind;

    public string? Load() => primary.Load() ?? fallback.Load();

    public void Save(string link)
    {
        try
        {
            primary.Save(link);
            _usingFallback = false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _usingFallback = true;
            fallback.Save(link);
        }
    }

    public void Delete()
    {
        primary.Delete();
        fallback.Delete();
    }
}

public static class LinkStores
{
    public static ILinkStore Create(AppPaths paths)
    {
        if (OperatingSystem.IsWindows())
        {
            return new DpapiLinkStore(paths.LinkFile);
        }
        var file = new FileLinkStore(paths.LinkFile);
        return SecretToolLinkStore.IsAvailable() ? new FallbackLinkStore(new SecretToolLinkStore(), file) : file;
    }
}

/// <summary>Files that hold something private (the open uploads, the link) are created owner-only (0600) on Linux, in a folder that is 0700.</summary>
public static class PrivateFiles
{
    public static void WriteAllText(string path, string text)
    {
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(path, text, Encoding.UTF8);
            return;
        }
        using var stream = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.Create,
            Access = FileAccess.Write,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        });
        stream.Write(Encoding.UTF8.GetBytes(text));
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    public static void EnsurePrivateDirectory(string directory)
    {
        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}

internal static class LinkFiles
{
    public static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
