using System.Runtime.InteropServices;
using TaskbarTools.Core.Diagnostics;
using static TaskbarTools.Core.Taskbar.TaskbarNative;

namespace TaskbarTools.Core.Taskbar;

/// <summary>
/// Hält die Taskbar(s) "immer im Vordergrund", wenn Explorer das fälschlich aufhebt.
/// </summary>
/// <remarks>
/// <para>
/// Hintergrund: Explorers "Rude Window Manager" nimmt der Taskbar <c>WS_EX_TOPMOST</c>, sobald er auf einem Monitor
/// eine Vollbild-App vermutet. Das geht schief bei unsichtbaren Vollbild-Overlays (layered + transparent, z. B. von
/// GPU-/Game-Overlays) und bei einer Race Condition beim Wiederherstellen minimierter Fenster (Chromium-Browser).
/// Dann landet die (automatisch ausgeblendete) Taskbar hinter normalen Fenstern.
/// </para>
/// <para>Ablauf bei jedem Vordergrundwechsel / Shell-Hook-Ereignis (entprellt) und zusätzlich alle 2 s:</para>
/// <list type="number">
/// <item>Hat eine Taskbar <c>WS_EX_TOPMOST</c> verloren und läuft auf dem Monitor <b>keine echte</b> Vollbild-App?</item>
/// <item>Stufe 1 (wie RudeWindowFixer): unsichtbare Vollbild-Overlays mit "NonRudeHWND" markieren und Explorer
/// per Shell-Hook-Nachricht neu rechnen lassen.</item>
/// <item>Stufe 2 (nach 250 ms, falls nötig): <c>SetWindowPos(HWND_TOPMOST)</c> auf die Taskbar.</item>
/// <item>Jede Korrektur wird mit dem vermutlichen Verursacher ins Log geschrieben.</item>
/// </list>
/// Muss auf einem Thread mit Nachrichtenschleife (UI-Thread) erstellt und gestartet werden.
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

    /// <summary>Anzahl Korrekturen seit dem Start.</summary>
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

        // Top-Level (unsichtbar), damit auch Broadcasts ankommen.
        _hwnd = CreateWindowEx(0, WindowClassName, "TaskbarTools Guard", 0, 0, 0, 0, 0, 0, 0, _hInstance, 0);
        if (_hwnd == 0)
        {
            Log.Error($"Taskbar-Wächter: Fenster konnte nicht erstellt werden (Fehler {Marshal.GetLastWin32Error()}).");
            return;
        }

        _shellHookMessage = RegisterWindowMessage("SHELLHOOK");
        if (!RegisterShellHookWindow(_hwnd)) Log.Warn("Taskbar-Wächter: Shell-Hook nicht verfügbar, nur Vordergrund-Events.");
        _winEventHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, 0, _winEventProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        SetTimer(_hwnd, PeriodicTimerId, PeriodicMs, 0);

        Log.Info("Taskbar-Wächter gestartet.");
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
        Log.Info("Taskbar-Wächter gestoppt.");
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
            Log.Error("Taskbar-Wächter: Fehler", ex);
        }

        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private void OnWinEvent(nint hook, uint eventType, nint hwnd, int idObject, int idChild, uint thread, uint time) => ScheduleCheck();

    /// <summary>Entprellt: Viele Ereignisse kurz hintereinander führen zu einer Prüfung.</summary>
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

            // Stufe 1: Explorer selbst korrigieren lassen.
            var marked = MarkInvisibleOverlays(monitor);
            Broadcast(HSHELL_MONITORCHANGED, 0);

            Log.Info($"Taskbar ({monitor}) lag nicht mehr im Vordergrund. Diagnose:{Environment.NewLine}{Diagnose(monitor, marked)}");
            _pendingVerify.Add(taskbar);
        }

        if (_pendingVerify.Count > 0) SetTimer(_hwnd, VerifyTimerId, VerifyMs, 0);
    }

    private void Verify()
    {
        foreach (var taskbar in _pendingVerify.ToList())
        {
            _pendingVerify.Remove(taskbar);
            if (IsTopmost(taskbar))
            {
                RecordCorrection("Explorer hat neu gerechnet");
                continue;
            }

            if (IsLegitFullscreen(MonitorRect(taskbar))) continue;

            // Stufe 2: erzwingen.
            SetWindowPos(taskbar, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
            RecordCorrection(IsTopmost(taskbar) ? "erzwungen (SetWindowPos)" : "FEHLGESCHLAGEN – Taskbar ließ sich nicht nach vorne holen");
        }
    }

    private void RecordCorrection(string how)
    {
        CorrectionCount++;
        LastCorrection = DateTime.Now;
        Log.Info($"Taskbar-Korrektur #{CorrectionCount}: {how}.");
    }

    /// <summary>Schutz gegen ein Hin und Her mit Explorer.</summary>
    private bool AllowCorrection()
    {
        var now = DateTime.UtcNow;
        while (_recentCorrections.Count > 0 && now - _recentCorrections.Peek() > TimeSpan.FromMinutes(1)) _recentCorrections.Dequeue();
        if (_recentCorrections.Count >= MaxCorrectionsPerMinute)
        {
            if (now - _lastThrottleLog > TimeSpan.FromMinutes(1))
            {
                _lastThrottleLog = now;
                Log.Warn($"Taskbar-Wächter: mehr als {MaxCorrectionsPerMinute} Korrekturen pro Minute – pausiere kurz (Explorer setzt immer wieder zurück).");
            }
            return false;
        }
        _recentCorrections.Enqueue(now);
        return true;
    }

    /// <summary>
    /// Echte Vollbild-Apps (Spiel, Video im Vollbild, Präsentation): Dann gehört die Taskbar zu Recht nach hinten.
    /// </summary>
    private bool IsLegitFullscreen(RECT monitor)
    {
        if (SHQueryUserNotificationState(out var state) == 0
            && state is QueryUserNotificationState.Busy or QueryUserNotificationState.RunningD3DFullScreen or QueryUserNotificationState.PresentationMode)
        {
            return true;
        }

        var foreground = GetForegroundWindow();
        if (foreground == 0) return false;
        if (ClassName(foreground) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;

        var excluded = _excludedProcesses();
        if (excluded.Count > 0 && excluded.Contains(ProcessName(foreground), StringComparer.OrdinalIgnoreCase)) return true;

        if (!GetWindowRect(foreground, out var rect) || !rect.Intersects(monitor)) return false;

        // Ein maximiertes Fenster hat Titelleiste/Rahmen; echtes Vollbild ist rahmenlos und deckt den Monitor ganz ab.
        var style = Style(foreground);
        var hasFrame = (style & WS_CAPTION) == WS_CAPTION || (style & WS_THICKFRAME) != 0;
        return !hasFrame && rect.Covers(monitor);
    }

    /// <summary>
    /// Markiert sichtbare, unsichtbar-durchklickbare Vollbild-Overlays als "NonRudeHWND" und meldet Explorer,
    /// dass sie kein Vollbild mehr sind. Gibt die Beschreibungen der markierten Fenster zurück.
    /// </summary>
    private static List<string> MarkInvisibleOverlays(RECT monitor)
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

    private static void Broadcast(int shellCode, nint lParam)
    {
        var recipients = BSM_APPLICATIONS;
        BroadcastSystemMessage(BSF_POSTMESSAGE | BSF_IGNORECURRENTTASK, ref recipients, RegisterWindowMessage("SHELLHOOK"), shellCode, lParam);
    }

    private static string Diagnose(RECT monitor, List<string> markedOverlays)
    {
        var lines = new List<string> { $"  Vordergrund: {Describe(GetForegroundWindow())}" };

        // Oberstes sichtbares Fenster auf diesem Monitor (Z-Reihenfolge von oben).
        for (var hwnd = GetTopWindow(0); hwnd != 0; hwnd = GetWindow(hwnd, GW_HWNDNEXT))
        {
            if (!IsWindowVisible(hwnd) || IsCloaked(hwnd)) continue;
            if (ClassName(hwnd) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") continue;
            if (!GetWindowRect(hwnd, out var rect) || !rect.Intersects(monitor) || rect.Width == 0 || rect.Height == 0) continue;
            lines.Add($"  Oberstes Fenster: {Describe(hwnd)}");
            break;
        }

        lines.Add(markedOverlays.Count == 0
            ? "  Unsichtbare Vollbild-Overlays: keine (vermutlich Timing-Fehler beim Aktivieren)"
            : $"  Unsichtbare Vollbild-Overlays markiert: {string.Join(" | ", markedOverlays)}");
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
