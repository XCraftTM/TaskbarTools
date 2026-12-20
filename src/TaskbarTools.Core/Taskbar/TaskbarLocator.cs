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
        nint secondary = 0;
        while ((secondary = FindWindowEx(0, secondary, "Shell_SecondaryTrayWnd", null)) != 0) count++;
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

    /// <summary>
    /// Returns whether an auto-hidden taskbar is currently slid off-screen (only a thin 2–4 px trigger strip
    /// peeks into the monitor). When true, widget child windows must stay hidden so Explorer receives mouse hover
    /// along the screen edge and slides the taskbar back up.
    /// </summary>
    public static bool IsTaskbarCollapsed(nint taskbarHwnd)
    {
        if (taskbarHwnd == 0 || !GetWindowRect(taskbarHwnd, out var rect)) return false;
        var monitor = MonitorRect(taskbarHwnd);
        return IsCollapsed(rect.Left, rect.Top, rect.Right, rect.Bottom, monitor.Left, monitor.Top, monitor.Right, monitor.Bottom);
    }

    public static bool IsCollapsed(int tbLeft, int tbTop, int tbRight, int tbBottom, int monLeft, int monTop, int monRight, int monBottom)
    {
        const int CollapsedThresholdPx = 6;
        var width = tbRight - tbLeft;
        var height = tbBottom - tbTop;
        if (width <= 0 || height <= 0) return false;

        var isVertical = height > width;
        var visibleThickness = isVertical
            ? Math.Max(0, Math.Min(tbRight, monRight) - Math.Max(tbLeft, monLeft))
            : Math.Max(0, Math.Min(tbBottom, monBottom) - Math.Max(tbTop, monTop));
        return visibleThickness <= CollapsedThresholdPx;
    }
}
