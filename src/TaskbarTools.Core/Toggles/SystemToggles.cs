using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace TaskbarTools.Core.Toggles;

/// <summary>Automatically hide the taskbar – live via SHAppBarMessage, without restarting Explorer.</summary>
internal sealed class TaskbarAutoHideToggle : QuickToggle
{
    private const uint ABM_GETSTATE = 0x4;
    private const uint ABM_SETSTATE = 0xA;
    private const int ABS_AUTOHIDE = 0x1;

    public override QuickToggleKind Kind => QuickToggleKind.TaskbarAutoHide;

    public override string Name => "Auto-hide taskbar";

    public override string Description => "Automatically hide the taskbar";

    public override string Glyph => "";

    protected override Task<bool?> ReadAsync()
    {
        var data = NewData();
        var state = (int)SHAppBarMessage(ABM_GETSTATE, ref data);
        return Task.FromResult<bool?>((state & ABS_AUTOHIDE) != 0);
    }

    protected override Task<bool> WriteAsync(bool on)
    {
        var data = NewData();
        data.lParam = on ? ABS_AUTOHIDE : 0;
        SHAppBarMessage(ABM_SETSTATE, ref data);
        return Task.FromResult(true);
    }

    private static APPBARDATA NewData() => new()
    {
        cbSize = (uint)Marshal.SizeOf<APPBARDATA>(),
        hWnd = FindWindow("Shell_TrayWnd", null),
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA
    {
        public uint cbSize;
        public nint hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public nint lParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("shell32.dll")]
    private static extern nuint SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string? lpClassName, string? lpWindowName);
}

/// <summary>Dark mode for apps and Windows (taskbar, Start menu).</summary>
internal sealed class DarkModeToggle : QuickToggle
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public override QuickToggleKind Kind => QuickToggleKind.DarkMode;

    public override string Name => "Dark mode";

    public override string Description => "Apps and Windows in dark mode";

    public override string Glyph => "";

    protected override Task<bool?> ReadAsync()
    {
        using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
        return Task.FromResult<bool?>(key?.GetValue("AppsUseLightTheme") is int light ? light == 0 : null);
    }

    protected override Task<bool> WriteAsync(bool on)
    {
        using (var key = Registry.CurrentUser.CreateSubKey(PersonalizeKey))
        {
            key.SetValue("AppsUseLightTheme", on ? 0 : 1, RegistryValueKind.DWord);
            key.SetValue("SystemUsesLightTheme", on ? 0 : 1, RegistryValueKind.DWord);
        }
        ShellNotify.BroadcastSettingChange("ImmersiveColorSet");
        return Task.FromResult(true);
    }
}

/// <summary>Explorer: show hidden files or file extensions.</summary>
internal sealed class ExplorerViewToggle(QuickToggleKind kind) : QuickToggle
{
    private const string AdvancedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";

    public override QuickToggleKind Kind => kind;

    public override string Name => kind == QuickToggleKind.HiddenFiles ? "Hidden files" : "File extensions";

    public override string Description => kind == QuickToggleKind.HiddenFiles
        ? "Show hidden files and folders in Explorer"
        : "Show file extensions (.txt, .exe, …) in Explorer";

    public override string Glyph => kind == QuickToggleKind.HiddenFiles ? "" : "";

    protected override Task<bool?> ReadAsync()
    {
        using var key = Registry.CurrentUser.OpenSubKey(AdvancedKey);
        bool? result = kind == QuickToggleKind.HiddenFiles
            ? key?.GetValue("Hidden") is int hidden ? hidden == 1 : false
            : key?.GetValue("HideFileExt") is int hideExt ? hideExt == 0 : false;
        return Task.FromResult(result);
    }

    protected override Task<bool> WriteAsync(bool on)
    {
        using (var key = Registry.CurrentUser.CreateSubKey(AdvancedKey))
        {
            if (kind == QuickToggleKind.HiddenFiles) key.SetValue("Hidden", on ? 1 : 2, RegistryValueKind.DWord);
            else key.SetValue("HideFileExt", on ? 0 : 1, RegistryValueKind.DWord);
        }
        ShellNotify.RefreshExplorerWindows();
        return Task.FromResult(true);
    }
}

/// <summary>Keep awake: no sleep and no display timeout while TaskbarTools is running.</summary>
internal sealed class KeepAwakeToggle : QuickToggle, IDisposable
{
    private const uint ES_CONTINUOUS = 0x80000000;
    private const uint ES_SYSTEM_REQUIRED = 0x00000001;
    private const uint ES_DISPLAY_REQUIRED = 0x00000002;

    private static readonly Lock s_lock = new();
    private static volatile bool s_active;
    private static volatile bool s_stop;
    private static Thread? s_thread;
    private static readonly AutoResetEvent s_signal = new(false);

    public override QuickToggleKind Kind => QuickToggleKind.KeepAwake;

    public override string Name => "Keep awake";

    public override string Description => "No sleep, display stays on";

    public override string Glyph => "";

    public override bool NeedsPolling => false;

    protected override Task<bool?> ReadAsync() => Task.FromResult<bool?>(s_active);

    /// <summary>
    /// SetThreadExecutionState applies per thread. A dedicated, permanently running thread holds the state,
    /// regardless of which thread the toggle is switched on.
    /// </summary>
    protected override Task<bool> WriteAsync(bool on)
    {
        lock (s_lock)
        {
            s_active = on;
            s_stop = false;
            if (s_thread is null || !s_thread.IsAlive)
            {
                s_thread = new Thread(() =>
                {
                    while (!s_stop)
                    {
                        SetThreadExecutionState(s_active ? ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED : ES_CONTINUOUS);
                        s_signal.WaitOne();
                    }
                    SetThreadExecutionState(ES_CONTINUOUS);
                })
                {
                    IsBackground = true,
                    Name = "KeepAwake",
                };
                s_thread.Start();
            }
            else
            {
                s_signal.Set();
            }
        }
        return Task.FromResult(true);
    }

    public void Dispose()
    {
        lock (s_lock)
        {
            s_active = false;
            s_stop = true;
            s_signal.Set();
        }
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);
}

/// <summary>Power plan "High performance" (or "Ultimate Performance") instead of "Balanced".</summary>
internal sealed class HighPerformanceToggle : QuickToggle
{
    private static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly Guid HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    private static readonly Guid UltimatePerformance = new("e9a42b02-d5df-448d-aa00-03f14749eb61");

    public override QuickToggleKind Kind => QuickToggleKind.HighPerformance;

    public override string Name => "High performance";

    public override string Description => "High performance power plan instead of Balanced";

    public override string Glyph => "";

    protected override Task<bool?> ReadAsync()
    {
        if (PowerGetActiveScheme(0, out var pointer) != 0) return Task.FromResult<bool?>(null);
        try
        {
            var active = Marshal.PtrToStructure<Guid>(pointer);
            return Task.FromResult<bool?>(active == HighPerformance || active == UltimatePerformance);
        }
        finally
        {
            LocalFree(pointer);
        }
    }

    protected override Task<bool> WriteAsync(bool on)
    {
        if (!on)
        {
            var balanced = Balanced;
            return Task.FromResult(PowerSetActiveScheme(0, ref balanced) == 0);
        }

        // Many systems hide "High performance"; in that case try "Ultimate Performance".
        var high = HighPerformance;
        if (PowerSetActiveScheme(0, ref high) == 0) return Task.FromResult(true);
        var ultimate = UltimatePerformance;
        return Task.FromResult(PowerSetActiveScheme(0, ref ultimate) == 0);
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(nint userRootPowerKey, out nint activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(nint userRootPowerKey, ref Guid schemeGuid);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint hMem);
}

/// <summary>Notifies Explorer and apps about changed settings.</summary>
internal static class ShellNotify
{
    private const uint WM_SETTINGCHANGE = 0x001A;
    private const uint WM_COMMAND = 0x0111;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private const int SHCNE_ASSOCCHANGED = 0x08000000;
    private const nint HWND_BROADCAST = 0xFFFF;

    /// <summary>"Refresh" command (F5) of the Explorer file view.</summary>
    private const int ExplorerRefreshCommand = 0x7103;

    public static void BroadcastSettingChange(string area) =>
        SendMessageTimeout(HWND_BROADCAST, WM_SETTINGCHANGE, 0, area, SMTO_ABORTIFHUNG, 200, out _);

    /// <summary>Make open Explorer windows and the desktop redraw.</summary>
    public static void RefreshExplorerWindows()
    {
        SHChangeNotify(SHCNE_ASSOCCHANGED, 0, 0, 0);
        BroadcastSettingChange("ShellState");
        EnumWindows((top, _) =>
        {
            EnumChildWindows(top, (child, _) =>
            {
                var sb = new System.Text.StringBuilder(64);
                GetClassName(child, sb, sb.Capacity);
                if (sb.ToString() == "SHELLDLL_DefView") PostMessage(child, WM_COMMAND, ExplorerRefreshCommand, 0);
                return true;
            }, 0);
            return true;
        }, 0);
    }

    private delegate bool EnumProc(nint hwnd, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeout(nint hWnd, uint msg, nint wParam, string lParam, uint flags, uint timeout, out nint result);

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int wEventId, uint uFlags, nint dwItem1, nint dwItem2);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc callback, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(nint parent, EnumProc callback, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint hWnd, System.Text.StringBuilder className, int maxCount);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(nint hWnd, uint msg, nint wParam, nint lParam);
}
