using Microsoft.Win32;

namespace TaskbarTools.Core.Taskbar;

/// <summary>
/// The taskbar follows the <b>system</b> color mode (SystemUsesLightTheme), not the app color mode.
/// Widgets in the taskbar therefore have to follow it as well.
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
