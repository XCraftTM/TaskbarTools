using static TaskbarTools.Core.Taskbar.TaskbarNative;

namespace TaskbarTools.Core.Taskbar;

/// <summary>Findet die Taskbars aller Monitore.</summary>
public static class TaskbarLocator
{
    /// <summary>
    /// Anzahl Taskbars (Hauptmonitor + Nebenmonitore mit eigener Taskbar).
    /// Deskband11Lib nummeriert sie als 0 = Hauptmonitor, 1… = Nebenmonitore von links nach rechts.
    /// </summary>
    public static int CountTaskbars()
    {
        var count = FindWindow("Shell_TrayWnd", null) != 0 ? 1 : 0;
        EnumWindows((hwnd, _) =>
        {
            if (ClassName(hwnd) == "Shell_SecondaryTrayWnd") count++;
            return true;
        }, 0);
        return Math.Max(1, count);
    }
}
