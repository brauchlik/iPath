using System.Runtime.Versioning;
using Microsoft.Win32;

namespace SlideConverter.App;

/// <summary>The three values of the registration of the <c>ipath-wsi</c> link type, read and written in the current user's part of the registry (no administrator).</summary>
public interface IProtocolStore
{
    /// <summary>The command stored for opening such a link, or null when the link type is not registered.</summary>
    string? ReadCommand();

    void Write(string command);

    void Remove();
}

public enum RegistrationChange { None, Registered, Replaced, Removed }

/// <summary>
/// Makes the system open <c>ipath-wsi://</c> links with this program: <c>HKCU\Software\Classes\ipath-wsi</c> with the flag "URL Protocol" and
/// <c>shell\open\command</c> = <c>"&lt;exe&gt;" "%1"</c>. Only the current user's keys are written, and only the key of this link type; a key
/// is replaced whenever it is missing or points to another file: the setting is on by default, so a copy that starts with the setting on takes the
/// key over (an installed and a portable copy alternate this way; a key of that name belongs to this program only, nobody else uses the scheme).
/// Switching the setting off removes the key whoever's copy it points to; an uninstall removes it only when it points to the uninstalled copy.
/// </summary>
public sealed class ProtocolRegistration(IProtocolStore store, Action<string> log)
{
    public static string CommandFor(string exePath) => $"\"{exePath}\" \"%1\"";

    /// <summary>Is the link type registered for exactly this program file?</summary>
    public bool Points(string exePath) => string.Equals(store.ReadCommand(), CommandFor(exePath), StringComparison.OrdinalIgnoreCase);

    /// <summary>Registers this program when the link type is missing or points to another file.</summary>
    public RegistrationChange Ensure(string exePath)
    {
        var now = store.ReadCommand();
        if (string.Equals(now, CommandFor(exePath), StringComparison.OrdinalIgnoreCase))
        {
            return RegistrationChange.None;
        }
        try
        {
            store.Write(CommandFor(exePath));
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            log("url handler registration failed");
            return RegistrationChange.None;
        }
        log("url handler registered");
        return now is null ? RegistrationChange.Registered : RegistrationChange.Replaced;
    }

    /// <summary>Removes the registration whatever file it points to (the person switched the links off); a deleted portable copy leaves its key behind, this is how it goes.</summary>
    public RegistrationChange Remove()
    {
        if (store.ReadCommand() is null)
        {
            return RegistrationChange.None;
        }
        try
        {
            store.Remove();
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            log("url handler registration failed");
            return RegistrationChange.None;
        }
        log("url handler removed");
        return RegistrationChange.Removed;
    }

    /// <summary>Removes the registration, but only when it is this program's (an uninstall must not break another copy's key).</summary>
    public RegistrationChange RemoveIfOurs(string exePath)
    {
        if (!Points(exePath))
        {
            return RegistrationChange.None;
        }
        try
        {
            store.Remove();
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            log("url handler registration failed");
            return RegistrationChange.None;
        }
        log("url handler removed");
        return RegistrationChange.Removed;
    }
}

[SupportedOSPlatform("windows")]
public sealed class WindowsProtocolStore : IProtocolStore
{
    private const string KeyPath = @"Software\Classes\" + BrowserLinkParser.Scheme;

    public string? ReadCommand()
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath + @"\shell\open\command");
        return key?.GetValue(null) as string;
    }

    public void Write(string command)
    {
        using var root = Registry.CurrentUser.CreateSubKey(KeyPath);
        root.SetValue(null, "URL:iPath Slide Converter");
        root.SetValue("URL Protocol", "");
        using var cmd = root.CreateSubKey(@"shell\open\command");
        cmd.SetValue(null, command);
    }

    public void Remove() => Registry.CurrentUser.DeleteSubKeyTree(KeyPath, throwOnMissingSubKey: false);
}
