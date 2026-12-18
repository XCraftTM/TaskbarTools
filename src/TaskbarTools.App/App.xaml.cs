using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using TaskbarTools.App.Editor;
using TaskbarTools.App.Hosting;
using TaskbarTools.App.Native;
using TaskbarTools.App.Settings;
using TaskbarTools.App.Tray;
using TaskbarTools.App.Widgets;
using TaskbarTools.Core;
using TaskbarTools.Core.Adb;
using TaskbarTools.Core.Bluetooth;
using TaskbarTools.Core.Diagnostics;
using TaskbarTools.Core.Media;
using TaskbarTools.Core.Quest;
using TaskbarTools.Core.Settings;
using TaskbarTools.Core.Taskbar;
using TaskbarTools.Core.Toggles;
using WinUIEx;
using TrayIcon = TaskbarTools.App.Tray.TrayIcon;

namespace TaskbarTools.App;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\TaskbarTools.SingleInstance";
    private const string ShowSettingsEventName = @"Local\TaskbarTools.ShowSettings";
    private const string ExitEventName = @"Local\TaskbarTools.Exit";
    private const string ExitArgument = "--exit";

    private readonly SettingsStore _settings = new();
    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showSettingsEvent;
    private EventWaitHandle? _exitEvent;
    private RegisteredWaitHandle? _showSettingsWait;
    private RegisteredWaitHandle? _exitWait;
    private bool _shuttingDown;
    private TrayIcon? _trayIcon;
    private WidgetManager? _widgetManager;
    private WidgetServices? _services;
    private AdbClient? _adb;
    private TaskbarZOrderGuard? _taskbarGuard;
    private SettingsWindow? _settingsWindow;
    private WidgetEditorWindow? _editorWindow;
    private DispatcherQueue _dispatcher = null!;

    public App()
    {
        InitializeComponent();

        // Widget windows are closed and recreated when Explorer restarts, and there can be periods with no
        // visible widget at all. So the app must not exit when its last window closes.
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;

        UnhandledException += (_, e) =>
        {
            Log.Error("Unhandled exception (UI)", e.Exception);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Unhandled exception", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error("Unobserved task exception", e.Exception);
            e.SetObserved();
        };
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            await LaunchCoreAsync();
        }
        catch (Exception ex)
        {
            Log.Error("Fatal error during startup", ex);
        }
    }

    private async Task LaunchCoreAsync()
    {
        var arguments = Environment.GetCommandLineArgs();

        // Started elevated only to pause/resume Windows Update (quick toggle).
        if (arguments.Contains(WindowsUpdatePause.PauseArgument) || arguments.Contains(WindowsUpdatePause.ResumeArgument))
        {
            Environment.Exit(WindowsUpdatePause.Apply(pause: arguments.Contains(WindowsUpdatePause.PauseArgument)));
            return;
        }

        // "--exit": used by the installers to close the running instance cleanly before an update or uninstall.
        if (arguments.Contains(ExitArgument, StringComparer.OrdinalIgnoreCase))
        {
            if (EventWaitHandle.TryOpenExisting(ExitEventName, out var exitEvent))
            {
                exitEvent.Set();
                exitEvent.Dispose();
                WaitForOtherInstancesToExit(TimeSpan.FromSeconds(10));
            }
            Environment.Exit(0);
            return;
        }

        // "--enable-autostart": used by the install script. The entry must be written by TaskbarTools itself,
        // because a script running inside an MSIX app (e.g. a terminal from a Store app) writes HKCU
        // to a virtualized registry that Windows does not see at sign-in.
        if (arguments.Contains("--enable-autostart", StringComparer.OrdinalIgnoreCase) && Environment.ProcessPath is { } selfPath)
        {
            Autostart.Enable(selfPath);
        }

        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var createdNew);
        if (!createdNew)
        {
            // Second launch (e.g. double-clicking the exe): the running instance shows its settings.
            Log.Info("TaskbarTools is already running – opening the settings of the running instance.");
            if (EventWaitHandle.TryOpenExisting(ShowSettingsEventName, out var existing))
            {
                existing.Set();
                existing.Dispose();
            }
            Exit();
            return;
        }

        Log.Info($"TaskbarTools {typeof(App).Assembly.GetName().Version} starting ({Environment.ProcessPath}).");
        Log.Info(Autostart.RegisteredPath is { } autostartPath
            ? $"Autostart: {(Environment.ProcessPath is { } self && Autostart.IsEnabledFor(self) ? "enabled" : $"points to another copy ({autostartPath})")}"
            : "Autostart: not registered");
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        ListenForShowSettings();

        _trayIcon = new TrayIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"), "TaskbarTools", BuildTrayMenu);
        _trayIcon.ExitRequested += Shutdown;

        // Runs independently of the widgets so it stays active during a rebuild.
        _taskbarGuard = new TaskbarZOrderGuard(() => _settings.Current.TaskbarFixExcludedProcesses);
        if (_settings.Current.TaskbarFixEnabled) _taskbarGuard.Start();

        _services = CreateServices();
        _widgetManager = new WidgetManager(_services, ShowSettings, ShowEditor);
        var startWidgets = _widgetManager.StartAsync();
        await StartBackgroundServicesAsync();
        await startWidgets;
    }

    /// <summary>Shared services for all widgets (owned by the app, not by the widgets).</summary>
    private WidgetServices CreateServices()
    {
        QuestService? quest = null;
        var adbPath = AdbLocator.Find(_settings.Current.AdbPath);
        if (adbPath is null)
        {
            Log.Warn("adb.exe not found – Quest widget is disabled. (Install: winget install Google.PlatformTools)");
        }
        else
        {
            Log.Info($"adb: {adbPath}");
            _adb = new AdbClient(adbPath);
            quest = new QuestService(_adb, _settings);
            quest.WirelessReady += OnQuestWirelessReady;
        }

        return new WidgetServices(_settings, new SpotifyMediaService(), new BluetoothBatteryMonitor(), new QuickToggleService(), quest);
    }

    private async Task StartBackgroundServicesAsync()
    {
        if (_services is null) return;
        try
        {
            await _services.Spotify.StartAsync();
        }
        catch (Exception ex)
        {
            Log.Error("Could not start the Spotify service", ex);
        }

        if (_adb is null || _services.Quest is null) return;
        try
        {
            await _adb.StartAsync();
            _services.Quest.Start();
        }
        catch (Exception ex)
        {
            Log.Error("Could not start ADB", ex);
        }
    }

    private void OnQuestWirelessReady(object? sender, string ip)
    {
        var model = _services?.Quest?.State.Model ?? "Quest";
        _dispatcher.TryEnqueue(() => _trayIcon?.ShowNotification($"{model} connected over Wi-Fi", $"You can unplug the cable · {ip}:{QuestService.WirelessPort}"));
    }

    /// <summary>Waits until the running instance has exited, so the installer can replace its files right away.</summary>
    private static void WaitForOtherInstancesToExit(TimeSpan timeout)
    {
        var name = Path.GetFileNameWithoutExtension(Environment.ProcessPath) ?? "TaskbarTools";
        foreach (var process in System.Diagnostics.Process.GetProcessesByName(name))
        {
            using (process)
            {
                if (process.Id == Environment.ProcessId) continue;
                try
                {
                    process.WaitForExit(timeout);
                }
                catch (Exception)
                {
                    // Process already gone or not accessible.
                }
            }
        }
    }

    private void ListenForShowSettings()
    {
        _showSettingsEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSettingsEventName);
        _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);
        _showSettingsWait = ThreadPool.RegisterWaitForSingleObject(
            _showSettingsEvent,
            (_, _) => _dispatcher.TryEnqueue(ShowSettings),
            state: null,
            millisecondsTimeOutInterval: Timeout.Infinite,
            executeOnlyOnce: false);
        _exitWait = ThreadPool.RegisterWaitForSingleObject(
            _exitEvent,
            (_, _) =>
            {
                Log.Info("Exit requested by another process (installer).");
                _dispatcher.TryEnqueue(Shutdown);
            },
            state: null,
            millisecondsTimeOutInterval: Timeout.Infinite,
            executeOnlyOnce: true);
    }

    private void ShowSettings()
    {
        if (_widgetManager is null || _taskbarGuard is null) return;
        try
        {
            if (_settingsWindow is null)
            {
                _settingsWindow = new SettingsWindow(new SettingsContext(_settings, _widgetManager, _taskbarGuard, _adb?.AdbPath, ShowEditor));
                _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            }
            _settingsWindow.Restore();
            _settingsWindow.Activate();
            NativeMethods.SetForegroundWindow(_settingsWindow.GetWindowHandle());
        }
        catch (Exception ex)
        {
            Log.Error("Could not open settings", ex);
        }
    }

    private void ShowEditor()
    {
        if (_widgetManager is null) return;
        try
        {
            if (_editorWindow is null)
            {
                _editorWindow = new WidgetEditorWindow(_widgetManager);
                _editorWindow.Closed += (_, _) => _editorWindow = null;
            }
            _editorWindow.Restore();
            _editorWindow.Activate();
            NativeMethods.SetForegroundWindow(_editorWindow.GetWindowHandle());
        }
        catch (Exception ex)
        {
            Log.Error("Could not open the widget editor", ex);
        }
    }

    private IReadOnlyList<TrayMenuItem> BuildTrayMenu()
    {
        var items = new List<TrayMenuItem>
        {
            new("Widget editor …", ShowEditor),
            new("Settings …", ShowSettings),
            TrayMenuItem.Separator,
        };

        if (_taskbarGuard is not null)
        {
            items.Add(new("Keep taskbar always on top", ToggleTaskbarGuard, IsChecked: _taskbarGuard.IsRunning));
            var info = _taskbarGuard.LastCorrection is { } last
                ? $"   Corrected {_taskbarGuard.CorrectionCount}×, last at {last:HH:mm}"
                : "   No correction needed so far";
            items.Add(new(info, null, IsEnabled: false));
            items.Add(TrayMenuItem.Separator);
        }

        items.Add(new("Reload widgets", () => _ = _widgetManager?.RebuildAsync("manual")));
        items.Add(new("Open log folder", () => ShellLauncher.OpenFolder(AppPaths.LogDirectory)));
        items.Add(TrayMenuItem.Separator);
        items.Add(new("Exit", Shutdown));
        return items;
    }

    private void ToggleTaskbarGuard()
    {
        if (_taskbarGuard is null) return;
        var enable = !_taskbarGuard.IsRunning;
        if (enable) _taskbarGuard.Start();
        else _taskbarGuard.Stop();
        _settings.Update(s => s.TaskbarFixEnabled = enable);
    }

    private void Shutdown()
    {
        if (_shuttingDown) return;
        _shuttingDown = true;
        Log.Info("TaskbarTools is exiting.");
        try
        {
            _editorWindow?.Close();
            _settingsWindow?.Close();
            _widgetManager?.Dispose();
            _services?.Quest?.Dispose();
            _services?.Toggles.Dispose();
            _services?.Bluetooth.Dispose();
            _services?.Spotify.Dispose();
            _adb?.Dispose();
            _taskbarGuard?.Dispose();
            _trayIcon?.Dispose();
            _showSettingsWait?.Unregister(null);
            _exitWait?.Unregister(null);
            _showSettingsEvent?.Dispose();
            _exitEvent?.Dispose();
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Warn("Error during cleanup", ex);
        }

        Exit();
    }
}
