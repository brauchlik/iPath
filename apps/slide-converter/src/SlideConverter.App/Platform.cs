using System.Diagnostics;
using System.Runtime.Versioning;

namespace SlideConverter.App;

/// <summary>What the page may ask the computer to do: file dialogs and showing a file in the file manager.</summary>
public interface IDialogs
{
    IReadOnlyList<string> ChooseSlides(string? startFolder);
    string? ChooseFolder(string title, string? startFolder);
    string? ChoosePackage();
}

public static class Opener
{
    public static void ShowInFolder(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            return;
        }
        if (OperatingSystem.IsWindows())
        {
            Start("explorer.exe", $"/select,\"{path}\"");
        }
        else if (OperatingSystem.IsMacOS())
        {
            Start("open", $"-R \"{path}\"");
        }
        else
        {
            Start("xdg-open", $"\"{(Directory.Exists(path) ? path : Path.GetDirectoryName(path))}\"");
        }
    }

    public static void OpenLink(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            return;
        }
        if (OperatingSystem.IsWindows())
        {
            Start("explorer.exe", $"\"{uri.AbsoluteUri}\"");
        }
        else if (OperatingSystem.IsMacOS())
        {
            Start("open", $"\"{uri.AbsoluteUri}\"");
        }
        else
        {
            Start("xdg-open", $"\"{uri.AbsoluteUri}\"");
        }
    }

    /// <summary>Opens a file that exists with the system's default program (the licence list). The caller names the file; the page never does.</summary>
    public static void OpenFile(string path)
    {
        if (!File.Exists(path))
        {
            return;
        }
        if (OperatingSystem.IsWindows())
        {
            Start("explorer.exe", $"\"{path}\"");
        }
        else if (OperatingSystem.IsMacOS())
        {
            Start("open", $"\"{path}\"");
        }
        else
        {
            Start("xdg-open", $"\"{path}\"");
        }
    }

    private static void Start(string file, string arguments)
    {
        try
        {
            Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // No file manager or browser available: nothing to show, nothing to break.
        }
    }
}

/// <summary>WebView2 is the window's engine on Windows. Without it the window would stay white, so say so first (plan 7).</summary>
[SupportedOSPlatform("windows")]
public static class WebView2Check
{
    private const string ClientId = "{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";

    public static bool IsInstalled()
    {
        string[] keys =
        [
            $@"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{ClientId}",
            $@"SOFTWARE\Microsoft\EdgeUpdate\Clients\{ClientId}",
        ];
        foreach (var key in keys)
        {
            foreach (var hive in new[] { Microsoft.Win32.Registry.LocalMachine, Microsoft.Win32.Registry.CurrentUser })
            {
                using var k = hive.OpenSubKey(key);
                if (k?.GetValue("pv") is string v && v.Length > 0 && v != "0.0.0.0")
                {
                    return true;
                }
            }
        }
        return false;
    }

    public static void ShowMissingMessage()
    {
        _ = MessageBoxW(IntPtr.Zero,
            "The converter needs the Microsoft Edge WebView2 Runtime, which is not installed on this PC.\n\n"
            + "Press OK to open the download page, install it, then start the converter again.",
            "iPath Slide Converter", 0x00000030);
        Opener.OpenLink("https://go.microsoft.com/fwlink/p/?LinkId=2124703");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}

/// <summary>
/// The system clipboard, read and cleared by the program (decision of 4 Dec 2026). Windows: the native clipboard calls. Linux:
/// wl-paste/wl-copy (Wayland) or xclip / xsel (X11) when installed; without them there is no clipboard button and the user
/// pastes into the field. Only a short text is ever read (an upload link is under 400 characters).
/// </summary>
public sealed class SystemClipboard : IClipboard
{
    private const int MaxChars = 1024;

    public string? ReadText()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                return WindowsClipboard.Read(MaxChars);
            }
            if (OperatingSystem.IsLinux())
            {
                return LinuxClipboard.Read(MaxChars);
            }
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or TimeoutException)
        {
        }
        return null;
    }

    public void Clear()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                WindowsClipboard.Clear();
            }
            else if (OperatingSystem.IsLinux())
            {
                LinuxClipboard.Clear();
            }
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or TimeoutException)
        {
        }
    }
}

[SupportedOSPlatform("windows")]
internal static class WindowsClipboard
{
    private const uint CfUnicodeText = 13;

    public static string? Read(int maxChars)
    {
        if (!Open())
        {
            return null;
        }
        try
        {
            if (!IsClipboardFormatAvailable(CfUnicodeText))
            {
                return null;
            }
            var handle = GetClipboardData(CfUnicodeText);
            var size = handle == IntPtr.Zero ? 0 : GlobalSize(handle);
            if (size == 0 || size > (nuint)((maxChars + 1) * 2))
            {
                return null;
            }
            var pointer = GlobalLock(handle);
            if (pointer == IntPtr.Zero)
            {
                return null;
            }
            try
            {
                // Never read past the block the clipboard handed over, even if the text has no terminating zero.
                var text = System.Runtime.InteropServices.Marshal.PtrToStringUni(pointer, (int)(size / 2));
                var end = text.IndexOf('\0', StringComparison.Ordinal);
                return end >= 0 ? text[..end] : text;
            }
            finally
            {
                GlobalUnlock(handle);
            }
        }
        finally
        {
            CloseClipboard();
        }
    }

    public static void Clear()
    {
        if (!Open())
        {
            return;
        }
        try
        {
            EmptyClipboard();
        }
        finally
        {
            CloseClipboard();
        }
    }

    /// <summary>Another program may hold the clipboard for a moment: try a few times.</summary>
    private static bool Open()
    {
        for (var i = 0; i < 5; i++)
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                return true;
            }
            Thread.Sleep(40);
        }
        return false;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr newOwner);

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetClipboardData(uint format);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr memory);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr memory);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern nuint GlobalSize(IntPtr memory);
}

[SupportedOSPlatform("linux")]
internal static class LinuxClipboard
{
    public static string? Read(int maxChars)
    {
        var wayland = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        (string, string[])[] tools = wayland
            ? [("wl-paste", ["--no-newline"]), ("xclip", ["-selection", "clipboard", "-o"]), ("xsel", ["-b", "-o"])]
            : [("xclip", ["-selection", "clipboard", "-o"]), ("xsel", ["-b", "-o"]), ("wl-paste", ["--no-newline"])];
        foreach (var (file, args) in tools)
        {
            if (Run(file, args, maxChars) is { } text)
            {
                return text;
            }
        }
        return null;
    }

    public static void Clear()
    {
        var wayland = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        (string, string[])[] tools = wayland
            ? [("wl-copy", ["--clear"]), ("xsel", ["-b", "-c"]), ("xclip", ["-selection", "clipboard", "-i"])]
            : [("xsel", ["-b", "-c"]), ("wl-copy", ["--clear"]), ("xclip", ["-selection", "clipboard", "-i"])];
        foreach (var (file, args) in tools)
        {
            if (Run(file, args, 16) is not null)
            {
                return;
            }
        }
    }

    /// <summary>Runs a clipboard tool with a short time limit. Null when it is not installed, fails or has nothing; a long output is cut.</summary>
    private static string? Run(string file, string[] args, int maxChars)
    {
        try
        {
            var info = new ProcessStartInfo(file)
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
            using var process = Process.Start(info);
            if (process is null)
            {
                return null;
            }
            process.StandardInput.Close();
            var buffer = new char[maxChars + 1];
            // A tool that hangs (no display, a stuck clipboard owner) must not hang the program: a time limit around the read too.
            var reading = Task.Run(() => process.StandardOutput.ReadBlock(buffer, 0, buffer.Length));
            if (!reading.Wait(1500))
            {
                process.Kill();
                return null;
            }
            var read = reading.Result;
            if (!process.WaitForExit(1500))
            {
                process.Kill();
            }
            return read > maxChars ? null : (process.HasExited && process.ExitCode != 0 ? null : new string(buffer, 0, read));
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }
}
