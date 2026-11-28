using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using TaskbarTools.App.Hosting;
using TaskbarTools.App.Settings;
using TaskbarTools.App.Tray;
using TaskbarTools.App.Widgets;
using TaskbarTools.App.Widgets.Headset;
using TaskbarTools.App.Widgets.Quest;
using TaskbarTools.App.Widgets.Spotify;
using TaskbarTools.Core;
using TaskbarTools.Core.Adb;
using TaskbarTools.Core.Diagnostics;
using TaskbarTools.Core.Quest;
using TaskbarTools.Core.Settings;
using TaskbarTools.Core.Taskbar;

namespace TaskbarTools.App;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\TaskbarTools.SingleInstance";
    private const string ShowSettingsEventName = @"Local\TaskbarTools.ShowSettings";

    private readonly SettingsStore _settings = new();
    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showSettingsEvent;
    private TrayIcon? _trayIcon;
    private WidgetManager? _widgetManager;
    private HeadsetWidget? _headsetWidget;
    private QuestWidget? _questWidget;
    private AdbClient? _adb;
    private TaskbarZOrderGuard? _taskbarGuard;
    private SettingsWindow? _settingsWindow;
    private DispatcherQueue _dispatcher = null!;

    public App()
    {
        InitializeComponent();

        // Widget-Fenster werden bei Explorer-Neustarts geschlossen und neu erstellt, und es kann Phasen ganz
        // ohne sichtbares Widget geben. Die App darf deshalb nicht mit dem letzten Fenster beendet werden.
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;

        UnhandledException += (_, e) =>
        {
            Log.Error("Unbehandelte Ausnahme (UI)", e.Exception);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Unbehandelte Ausnahme", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error("Nicht beobachtete Task-Ausnahme", e.Exception);
            e.SetObserved();
        };
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        // "--enable-autostart": vom Installationsskript genutzt. Der Eintrag muss von TaskbarTools selbst kommen,
        // denn ein Skript, das aus einer MSIX-App heraus läuft (z. B. einem Terminal in einer Store-App),
        // schreibt HKCU in eine virtuelle Registry, die Windows beim Anmelden nicht sieht.
        if (Environment.GetCommandLineArgs().Contains("--enable-autostart", StringComparer.OrdinalIgnoreCase) && Environment.ProcessPath is { } selfPath)
        {
            Autostart.Enable(selfPath);
        }

        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var createdNew);
        if (!createdNew)
        {
            // Zweiter Start (z. B. Doppelklick auf die exe): laufende Instanz zeigt ihre Einstellungen.
            Log.Info("TaskbarTools läuft bereits – Einstellungen der laufenden Instanz werden geöffnet.");
            if (EventWaitHandle.TryOpenExisting(ShowSettingsEventName, out var existing))
            {
                existing.Set();
                existing.Dispose();
            }
            Exit();
            return;
        }

        Log.Info($"TaskbarTools {typeof(App).Assembly.GetName().Version} startet ({Environment.ProcessPath}).");
        Log.Info(Autostart.RegisteredPath is { } autostartPath
            ? $"Autostart: {(Environment.ProcessPath is { } self && Autostart.IsEnabledFor(self) ? "aktiv" : $"zeigt auf andere Kopie ({autostartPath})")}"
            : "Autostart: nicht eingetragen");
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        ListenForShowSettings();

        _trayIcon = new TrayIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"), "TaskbarTools", BuildTrayMenu);

        // Läuft unabhängig von den Widgets, damit er auch während eines Neuaufbaus aktiv ist.
        _taskbarGuard = new TaskbarZOrderGuard(() => _settings.Current.TaskbarFixExcludedProcesses);
        if (_settings.Current.TaskbarFixEnabled) _taskbarGuard.Start();

        _widgetManager = new WidgetManager(CreateWidgets(), _settings, ShowSettings);
        var startWidgets = _widgetManager.StartAsync();
        await StartAdbAsync();
        await startWidgets;
    }

    private List<ITaskbarWidget> CreateWidgets()
    {
        _headsetWidget = new HeadsetWidget(_settings);
        var widgets = new List<ITaskbarWidget> { new SpotifyWidget(), _headsetWidget };

        var adbPath = AdbLocator.Find(_settings.Current.AdbPath);
        if (adbPath is null)
        {
            Log.Warn("adb.exe nicht gefunden – Quest-Widget ist deaktiviert. (Installieren: winget install Google.PlatformTools)");
        }
        else
        {
            Log.Info($"adb: {adbPath}");
            _adb = new AdbClient(adbPath);
            _questWidget = new QuestWidget(_adb, _settings);
            _questWidget.Service.WirelessReady += OnQuestWirelessReady;
            widgets.Add(_questWidget);
        }

        return widgets;
    }

    private async Task StartAdbAsync()
    {
        if (_adb is null || _questWidget is null) return;
        try
        {
            await _adb.StartAsync();
            _questWidget.Start();
        }
        catch (Exception ex)
        {
            Log.Error("ADB konnte nicht gestartet werden", ex);
        }
    }

    private void OnQuestWirelessReady(object? sender, string ip)
    {
        var model = _questWidget?.Service.State.Model ?? "Quest";
        _dispatcher.TryEnqueue(() => _trayIcon?.ShowNotification($"{model} per WLAN verbunden", $"Kabel kann ab · {ip}:{QuestService.WirelessPort}"));
    }

    private void ListenForShowSettings()
    {
        _showSettingsEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSettingsEventName);
        var thread = new Thread(() =>
        {
            try
            {
                while (_showSettingsEvent.WaitOne())
                {
                    _dispatcher.TryEnqueue(ShowSettings);
                }
            }
            catch (ObjectDisposedException)
            {
                // App wird beendet.
            }
        })
        {
            IsBackground = true,
            Name = "ShowSettingsListener",
        };
        thread.Start();
    }

    private void ShowSettings()
    {
        if (_widgetManager is null || _taskbarGuard is null) return;
        try
        {
            if (_settingsWindow is null)
            {
                _settingsWindow = new SettingsWindow(new SettingsContext(_settings, _widgetManager, _taskbarGuard, _headsetWidget, _adb?.AdbPath));
                _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            }
            _settingsWindow.Activate();
        }
        catch (Exception ex)
        {
            Log.Error("Einstellungen konnten nicht geöffnet werden", ex);
        }
    }

    private IReadOnlyList<TrayMenuItem> BuildTrayMenu()
    {
        var items = new List<TrayMenuItem>
        {
            new("Einstellungen …", ShowSettings),
            TrayMenuItem.Separator,
        };

        if (_taskbarGuard is not null)
        {
            items.Add(new("Taskbar immer im Vordergrund halten", ToggleTaskbarGuard, IsChecked: _taskbarGuard.IsRunning));
            var info = _taskbarGuard.LastCorrection is { } last
                ? $"   {_taskbarGuard.CorrectionCount}× korrigiert, zuletzt {last:HH:mm}"
                : "   bisher keine Korrektur nötig";
            items.Add(new(info, null, IsEnabled: false));
            items.Add(TrayMenuItem.Separator);
        }

        items.Add(new("Widgets neu laden", () => _ = _widgetManager?.RebuildAsync("manuell")));
        items.Add(new("Log-Ordner öffnen", () => ShellLauncher.OpenFolder(AppPaths.LogDirectory)));
        items.Add(TrayMenuItem.Separator);
        items.Add(new("Beenden", Shutdown));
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
        Log.Info("TaskbarTools wird beendet.");
        try
        {
            _settingsWindow?.Close();
            _widgetManager?.Dispose();
            _adb?.Dispose();
            _taskbarGuard?.Dispose();
            _trayIcon?.Dispose();
            _showSettingsEvent?.Dispose();
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Warn("Fehler beim Aufräumen", ex);
        }

        Exit();
    }
}
