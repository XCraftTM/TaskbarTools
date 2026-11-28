using Microsoft.Win32;
using TaskbarTools.Core.Diagnostics;

namespace TaskbarTools.Core;

/// <summary>Start with Windows via HKCU\…\Run (no admin rights required).</summary>
public static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = AppPaths.AppName;

    /// <summary>Registered path, or null.</summary>
    public static string? RegisteredPath
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return (key?.GetValue(ValueName) as string)?.Trim().Trim('"');
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>Whether exactly this exe is started at sign-in.</summary>
    public static bool IsEnabledFor(string exePath) =>
        RegisteredPath is { } path && string.Equals(Path.GetFullPath(path), Path.GetFullPath(exePath), StringComparison.OrdinalIgnoreCase);

    public static void Enable(string exePath)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            key.SetValue(ValueName, $"\"{exePath}\"");
            Log.Info($"Autostart enabled: {exePath}");
        }
        catch (Exception ex)
        {
            Log.Error("Could not enable autostart", ex);
        }
    }

    public static void Disable()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
            Log.Info("Autostart disabled.");
        }
        catch (Exception ex)
        {
            Log.Error("Could not disable autostart", ex);
        }
    }
}
