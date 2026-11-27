using Microsoft.Win32;
using TaskbarTools.Core.Diagnostics;

namespace TaskbarTools.Core;

/// <summary>Start mit Windows über HKCU\…\Run (kein Admin nötig).</summary>
public static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = AppPaths.AppName;

    /// <summary>Eingetragener Pfad oder null.</summary>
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

    /// <summary>Ob genau diese exe beim Anmelden gestartet wird.</summary>
    public static bool IsEnabledFor(string exePath) =>
        RegisteredPath is { } path && string.Equals(Path.GetFullPath(path), Path.GetFullPath(exePath), StringComparison.OrdinalIgnoreCase);

    public static void Enable(string exePath)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            key.SetValue(ValueName, $"\"{exePath}\"");
            Log.Info($"Autostart aktiviert: {exePath}");
        }
        catch (Exception ex)
        {
            Log.Error("Autostart konnte nicht aktiviert werden", ex);
        }
    }

    public static void Disable()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
            Log.Info("Autostart deaktiviert.");
        }
        catch (Exception ex)
        {
            Log.Error("Autostart konnte nicht deaktiviert werden", ex);
        }
    }
}
