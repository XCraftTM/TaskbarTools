using System.Runtime.InteropServices;
using TaskbarTools.Core.Diagnostics;
using static TaskbarTools.Core.Taskbar.TaskbarNative;

namespace TaskbarTools.Core.Taskbar;

/// <summary>
/// Keeps the taskbar(s) "always on top" when Explorer wrongly drops that state.
/// </summary>
/// <remarks>
/// <para>
/// Background: Explorer's "Rude Window Manager" removes <c>WS_EX_TOPMOST</c> from the taskbar as soon as it suspects
/// a fullscreen app on a monitor. This goes wrong with invisible fullscreen overlays (layered + transparent, e.g. from
/// GPU/game overlays) and with a race condition when restoring minimized windows (Chromium browsers).
/// The (auto-hidden) taskbar then ends up behind normal windows.
/// </para>
/// <para>Sequence on every foreground change / shell hook event (debounced) and additionally every 2 s:</para>
/// <list type="number">
/// <item>Has a taskbar lost <c>WS_EX_TOPMOST</c> while <b>no real</b> fullscreen app is running on its monitor?</item>
/// <item>Stage 1 (like RudeWindowFixer): mark invisible fullscreen overlays with "NonRudeHWND" and make Explorer
/// recalculate via a shell hook message.</item>
/// <item>Stage 2 (after 250 ms, if needed): <c>SetWindowPos(HWND_TOPMOST)</c> on the taskbar.</item>
/// <item>Every correction is logged together with the likely culprit.</item>
/// </list>
/// Must be created and started on a thread with a message loop (UI thread).
/// </remarks>
public sealed class TaskbarZOrderGuard : IDisposable
{
    private const string WindowClassName = "TaskbarTools.TaskbarGuard";
    private const nuint DebounceTimerId = 1;
    private const nuint PeriodicTimerId = 2;
    private const nuint VerifyTimerId = 3;
    private const uint DebounceMs = 120;
    private const uint PeriodicMs = 2000;
    private const uint VerifyMs = 250;
    private const int MaxCorrectionsPerMinute = 20;

    private readonly WndProc _wndProc;
    private readonly WinEventProc _winEventProc;
    private readonly Queue<DateTime> _recentCorrections = new();
    private readonly HashSet<nint> _pendingVerify = [];
    private readonly Func<IReadOnlyCollection<string>> _excludedProcesses;
    private nint _hInstance;
    private nint _hwnd;
    private nint _winEventHook;
    private uint _shellHookMessage;
    private DateTime _lastThrottleLog;

    public TaskbarZOrderGuard(Func<IReadOnlyCollection<string>> excludedProcesses)
    {
        _excludedProcesses = excludedProcesses;
        _wndProc = WindowProc;
        _winEventProc = OnWinEvent;
    }

    public bool IsRunning => _hwnd != 0;

    /// <summary>Number of corrections since start.</summary>
    public int CorrectionCount { get; private set; }

    public DateTime? LastCorrection { get; private set; }

    public void Start()
    {
        if (IsRunning) return;

        _hInstance = GetModuleHandle(null);
        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = _hInstance,
            lpszClassName = WindowClassName,
        };
        RegisterClassEx(ref wc);

        // Top-level (invisible) so that broadcasts arrive too.
        _hwnd = CreateWindowEx(0, WindowClassName, "TaskbarTools Guard", 0, 0, 0, 0, 0, 0, 0, _hInstance, 0);
        if (_hwnd == 0)
        {
            Log.Error($"Taskbar guard: could not create window (error {Marshal.GetLastWin32Error()}).");
            return;
        }

        _shellHookMessage = RegisterWindowMessage("SHELLHOOK");
        if (!RegisterShellHookWindow(_hwnd)) Log.Warn("Taskbar guard: shell hook not available, using foreground events only.");
        _winEventHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, 0, _winEventProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        SetTimer(_hwnd, PeriodicTimerId, PeriodicMs, 0);

        Log.Info("Taskbar guard started.");
        Check();
    }

    public void Stop()
    {
        if (!IsRunning) return;
        if (_winEventHook != 0) UnhookWinEvent(_winEventHook);
        _winEventHook = 0;
        DeregisterShellHookWindow(_hwnd);
        KillTimer(_hwnd, PeriodicTimerId);
        KillTimer(_hwnd, DebounceTimerId);
        KillTimer(_hwnd, VerifyTimerId);
        DestroyWindow(_hwnd);
        UnregisterClass(WindowClassName, _hInstance);
        _hwnd = 0;
        _pendingVerify.Clear();
        Log.Info("Taskbar guard stopped.");
    }

    private nint WindowProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        try
        {
            if (msg == _shellHookMessage && _shellHookMessage != 0)
            {
                ScheduleCheck();
                return 0;
            }

            if (msg == WM_TIMER)
            {
                switch ((nuint)wParam)
                {
                    case DebounceTimerId:
                        KillTimer(hWnd, DebounceTimerId);
                        Check();
                        break;
                    case PeriodicTimerId:
                        Check();
                        break;
                    case VerifyTimerId:
                        KillTimer(hWnd, VerifyTimerId);
                        Verify();
                        break;
                }
                return 0;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Taskbar guard: error", ex);
        }

        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private void OnWinEvent(nint hook, uint eventType, nint hwnd, int idObject, int idChild, uint thread, uint time) => ScheduleCheck();

    /// <summary>Debounced: many events in quick succession result in a single check.</summary>
    private void ScheduleCheck()
    {
        if (_hwnd != 0) SetTimer(_hwnd, DebounceTimerId, DebounceMs, 0);
    }

    private void Check()
    {
        foreach (var taskbar in FindTaskbars())
        {
            if (IsTopmost(taskbar) || _pendingVerify.Contains(taskbar)) continue;

            var monitor = MonitorRect(taskbar);
            if (IsLegitFullscreen(monitor)) continue;
            if (!AllowCorrection()) continue;

            // Stage 1: let Explorer correct it itself.
            var marked = MarkInvisibleOverlays(monitor);
            Broadcast(HSHELL_MONITORCHANGED, 0);

            Log.Info($"Taskbar ({monitor}) was no longer on top. Diagnostics:{Environment.NewLine}{Diagnose(monitor, marked)}");
            _pendingVerify.Add(taskbar);
        }

        if (_pendingVerify.Count > 0) SetTimer(_hwnd, VerifyTimerId, VerifyMs, 0);
    }

    private void Verify()
    {
        foreach (var taskbar in _pendingVerify.ToList())
        {
            _pendingVerify.Remove(taskbar);
            if (!IsWindow(taskbar)) continue;
            if (IsTopmost(taskbar))
            {
                RecordCorrection("Explorer recalculated");
                continue;
            }

            if (IsLegitFullscreen(MonitorRect(taskbar))) continue;

            // Stage 2: force it.
            SetWindowPos(taskbar, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
            RecordCorrection(IsTopmost(taskbar) ? "forced (SetWindowPos)" : "FAILED – could not bring the taskbar to the front");
        }
    }

    private void RecordCorrection(string how)
    {
        CorrectionCount++;
        LastCorrection = DateTime.Now;
        Log.Info($"Taskbar correction #{CorrectionCount}: {how}.");
    }

    /// <summary>Protection against a tug-of-war with Explorer.</summary>
    private bool AllowCorrection()
    {
        var now = DateTime.UtcNow;
        while (_recentCorrections.Count > 0 && now - _recentCorrections.Peek() > TimeSpan.FromMinutes(1)) _recentCorrections.Dequeue();
        if (_recentCorrections.Count >= MaxCorrectionsPerMinute)
        {
            if (now - _lastThrottleLog > TimeSpan.FromMinutes(1))
            {
                _lastThrottleLog = now;
                Log.Warn($"Taskbar guard: more than {MaxCorrectionsPerMinute} corrections per minute – pausing briefly (Explorer keeps resetting).");
            }
            return false;
        }
        _recentCorrections.Enqueue(now);
        return true;
    }

    /// <summary>
    /// Real fullscreen apps (game, fullscreen video, presentation): then the taskbar rightly belongs in the background.
    /// </summary>
    private bool IsLegitFullscreen(RECT monitor)
    {
        // Only treat true D3D fullscreen and presentation mode as system-wide fullscreen.
        // QUNS_BUSY is driven by Explorer's own Rude Window Manager – the exact component that
        // wrongly flags invisible overlays/Chromium windows and drops WS_EX_TOPMOST from the taskbar.
        // Borderless fullscreen windows/videos are still detected per-monitor below.
        if (SHQueryUserNotificationState(out var state) == 0
            && state is QueryUserNotificationState.RunningD3DFullScreen or QueryUserNotificationState.PresentationMode)
        {
            return true;
        }

        var foreground = GetForegroundWindow();
        if (foreground == 0) return false;
        if (ClassName(foreground) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;

        var excluded = _excludedProcesses();
        if (excluded.Count > 0 && excluded.Contains(ProcessName(foreground), StringComparer.OrdinalIgnoreCase)) return true;

        if (!GetWindowRect(foreground, out var rect) || !rect.Intersects(monitor)) return false;

        // A maximized window has a title bar/frame; real fullscreen is frameless and covers the whole monitor.
        var style = Style(foreground);
        var hasFrame = (style & WS_CAPTION) == WS_CAPTION || (style & WS_THICKFRAME) != 0;
        return !hasFrame && rect.Covers(monitor);
    }

    /// <summary>
    /// Marks visible but see-through, click-through fullscreen overlays as "NonRudeHWND" and tells Explorer
    /// that they are no longer fullscreen. Returns the descriptions of the marked windows.
    /// </summary>
    private List<string> MarkInvisibleOverlays(RECT monitor)
    {
        var marked = new List<string>();
        var candidates = new List<nint>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || IsCloaked(hwnd)) return true;
            var ex = ExStyle(hwnd);
            if ((ex & WS_EX_LAYERED) == 0 || (ex & (WS_EX_TRANSPARENT | WS_EX_NOACTIVATE)) == 0) return true;
            if (GetProp(hwnd, NonRudeProperty) != 0) return true;
            if (GetWindowRect(hwnd, out var rect) && rect.Covers(monitor)) candidates.Add(hwnd);
            return true;
        }, 0);

        foreach (var hwnd in candidates)
        {
            marked.Add(Describe(hwnd));
            SetProp(hwnd, NonRudeProperty, -1);
            Broadcast(HSHELL_UNDOCUMENTED_FULLSCREEN_EXIT, hwnd);
        }
        return marked;
    }

    private void Broadcast(int shellCode, nint lParam)
    {
        var msg = _shellHookMessage != 0 ? _shellHookMessage : RegisterWindowMessage("SHELLHOOK");
        var recipients = BSM_APPLICATIONS;
        BroadcastSystemMessage(BSF_POSTMESSAGE | BSF_IGNORECURRENTTASK, ref recipients, msg, shellCode, lParam);
    }

    private static string Diagnose(RECT monitor, List<string> markedOverlays)
    {
        var lines = new List<string> { $"  Foreground: {Describe(GetForegroundWindow())}" };

        // Topmost visible window on this monitor (z-order from the top).
        for (var hwnd = GetTopWindow(0); hwnd != 0; hwnd = GetWindow(hwnd, GW_HWNDNEXT))
        {
            if (!IsWindowVisible(hwnd) || IsCloaked(hwnd)) continue;
            if (ClassName(hwnd) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") continue;
            if (!GetWindowRect(hwnd, out var rect) || !rect.Intersects(monitor) || rect.Width == 0 || rect.Height == 0) continue;
            lines.Add($"  Top window: {Describe(hwnd)}");
            break;
        }

        lines.Add(markedOverlays.Count == 0
            ? "  Invisible fullscreen overlays: none (probably a timing bug during activation)"
            : $"  Invisible fullscreen overlays marked: {string.Join(" | ", markedOverlays)}");
        return string.Join(Environment.NewLine, lines);
    }

    private static List<nint> FindTaskbars()
    {
        var taskbars = new List<nint>();
        var primary = FindWindow("Shell_TrayWnd", null);
        if (primary != 0) taskbars.Add(primary);
        EnumWindows((hwnd, _) =>
        {
            if (ClassName(hwnd) == "Shell_SecondaryTrayWnd") taskbars.Add(hwnd);
            return true;
        }, 0);
        return taskbars;
    }

    public void Dispose() => Stop();
}
