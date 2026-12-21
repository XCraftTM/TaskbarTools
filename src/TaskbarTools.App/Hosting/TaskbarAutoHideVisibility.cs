using TaskbarTools.Core.Taskbar;
using static TaskbarTools.App.Native.NativeMethods;

namespace TaskbarTools.App.Hosting;

/// <summary>
/// Hides widget child windows while their parent auto-hidden taskbar is collapsed to its 2 px trigger strip,
/// and shows them immediately as soon as Explorer starts sliding the taskbar out.
/// </summary>
/// <remarks>
/// Because widget windows are cross-process child windows sitting on top of <c>Shell_TrayWnd</c> /
/// <c>Shell_SecondaryTrayWnd</c>, a visible widget would otherwise intercept mouse hover on the 2 px screen-edge
/// strip and prevent Windows from unhiding the taskbar. Hooking <c>EVENT_OBJECT_LOCATIONCHANGE</c> on Explorer's
/// taskbar thread gives instant (&lt; 1 ms) notification with zero polling overhead.
/// </remarks>
internal sealed class TaskbarAutoHideVisibility : IDisposable
{
    private readonly Func<IEnumerable<WidgetWindow>> _getWindows;
    private readonly WinEventProc _hookProc;
    private readonly Dictionary<nint, bool> _collapsedByTaskbar = [];
    private nint _hook;
    private uint _hookedPid;
    private uint _hookedTid;
    private bool _disposed;

    public TaskbarAutoHideVisibility(Func<IEnumerable<WidgetWindow>> getWindows)
    {
        _getWindows = getWindows;
        _hookProc = OnLocationChanged;
    }

    /// <summary>Ensures the WinEvent hook is attached to Explorer's current taskbar thread (re-hooks after Explorer restarts).</summary>
    public void EnsureHook()
    {
        if (_disposed) return;
        var primary = FindWindow("Shell_TrayWnd", null);
        if (primary == 0) return;

        var tid = GetWindowThreadProcessId(primary, out var pid);
        if (tid == 0 || pid == 0) return;
        if (_hook != 0 && pid == _hookedPid && tid == _hookedTid) return;

        Unhook();
        _collapsedByTaskbar.Clear();
        _hook = SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE, 0, _hookProc, pid, tid, WINEVENT_OUTOFCONTEXT);
        if (_hook != 0)
        {
            _hookedPid = pid;
            _hookedTid = tid;
        }
    }

    /// <summary>Applies the current collapsed/visible state of the window's parent taskbar immediately.</summary>
    public void SyncWindow(WidgetWindow window)
    {
        if (_disposed || !window.IsAlive) return;
        var hwnd = window.Hwnd;
        if (hwnd == 0) return;
        var parent = GetParent(hwnd);
        if (parent == 0) return;

        var collapsed = TaskbarLocator.IsTaskbarCollapsed(parent);
        _collapsedByTaskbar[parent] = collapsed;
        ApplyVisibility(hwnd, collapsed);
    }

    /// <summary>Reconciles all widget windows with their parent taskbars (used as a safety net on timer ticks).</summary>
    public void SyncAll()
    {
        if (_disposed) return;
        EnsureHook();
        var checkedTaskbars = new Dictionary<nint, bool>();
        foreach (var window in _getWindows())
        {
            if (!window.IsAlive) continue;
            var hwnd = window.Hwnd;
            if (hwnd == 0) continue;
            var parent = GetParent(hwnd);
            if (parent == 0) continue;

            if (!checkedTaskbars.TryGetValue(parent, out var collapsed))
            {
                collapsed = TaskbarLocator.IsTaskbarCollapsed(parent);
                checkedTaskbars[parent] = collapsed;
                _collapsedByTaskbar[parent] = collapsed;
            }
            ApplyVisibility(hwnd, collapsed);
        }
    }

    private void OnLocationChanged(nint hook, uint eventType, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (_disposed || idObject != 0 || idChild != 0 || hwnd == 0) return;

        List<nint>? matchingWindows = null;
        foreach (var window in _getWindows())
        {
            if (!window.IsAlive) continue;
            var childHwnd = window.Hwnd;
            if (childHwnd != 0 && GetParent(childHwnd) == hwnd)
            {
                matchingWindows ??= [];
                matchingWindows.Add(childHwnd);
            }
        }
        if (matchingWindows is null) return;

        var collapsed = TaskbarLocator.IsTaskbarCollapsed(hwnd);
        if (_collapsedByTaskbar.TryGetValue(hwnd, out var wasCollapsed) && wasCollapsed == collapsed) return;

        _collapsedByTaskbar[hwnd] = collapsed;
        foreach (var childHwnd in matchingWindows) ApplyVisibility(childHwnd, collapsed);
    }

    private static void ApplyVisibility(nint hwnd, bool hide)
    {
        var visible = IsWindowVisible(hwnd);
        if (hide && visible) ShowWindow(hwnd, SW_HIDE);
        else if (!hide && !visible) ShowWindow(hwnd, SW_SHOWNOACTIVATE);
    }

    private void Unhook()
    {
        if (_hook == 0) return;
        UnhookWinEvent(_hook);
        _hook = 0;
        _hookedPid = 0;
        _hookedTid = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Unhook();
        _collapsedByTaskbar.Clear();
    }
}
