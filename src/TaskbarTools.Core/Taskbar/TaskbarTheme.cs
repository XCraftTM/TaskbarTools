using Microsoft.Win32;

namespace TaskbarTools.Core.Taskbar;

/// <summary>
/// Die Taskbar folgt dem <b>System</b>-Farbmodus (SystemUsesLightTheme), nicht dem App-Farbmodus.
/// Widgets in der Taskbar müssen sich daher danach richten.
/// </summary>
public static class TaskbarTheme
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public static bool IsLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue("SystemUsesLightTheme") is int value && value != 0;
        }
        catch
        {
            return false;
        }
    }
}
