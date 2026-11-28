using static TaskbarTools.Core.Taskbar.TaskbarNative;

namespace TaskbarTools.Core.Taskbar;

/// <summary>Finds the taskbars on all monitors.</summary>
public static class TaskbarLocator
{
    /// <summary>
    /// Number of taskbars (primary monitor + secondary monitors with their own taskbar).
    /// Deskband11Lib numbers them as 0 = primary monitor, 1… = secondary monitors from left to right.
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

    /// <summary>
    /// Whether the taskbar sits on the left or right edge (possible since Windows 11 26H2).
    /// Read from the primary taskbar's shape, which also works while it is auto-hidden.
    /// </summary>
    public static bool IsTaskbarVertical()
    {
        var hwnd = FindWindow("Shell_TrayWnd", null);
        return hwnd != 0 && GetWindowRect(hwnd, out var rect) && rect.Bottom - rect.Top > rect.Right - rect.Left;
    }
}
