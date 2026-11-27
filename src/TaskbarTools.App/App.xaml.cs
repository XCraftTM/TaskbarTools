using System.Diagnostics;
using Microsoft.UI.Xaml;
using TaskbarTools.App.Hosting;
using TaskbarTools.App.Tray;
using TaskbarTools.App.Widgets;
using TaskbarTools.App.Widgets.Headset;
using TaskbarTools.App.Widgets.Quest;
using TaskbarTools.Core.Adb;
using TaskbarTools.Core.Quest;
using TaskbarTools.Core.Taskbar;
using TaskbarTools.App.Widgets.Spotify;
using TaskbarTools.Core.Settings;
using TaskbarTools.Core;
using TaskbarTools.Core.Diagnostics;

namespace TaskbarTools.App;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\TaskbarTools.SingleInstance";

    private readonly SettingsStore _settings = new();
    private Mutex? _singleInstanceMutex;
    private TrayIcon? _trayIcon;
    private WidgetManager? _widgetManager;
    private HeadsetWidget? _headsetWidget;
    private QuestWidget? _questWidget;
    private AdbClient? _adb;
    private TaskbarZOrderGuard? _taskbarGuard;
    private Microsoft.UI.Dispatching.DispatcherQueue _dispatcher = null!;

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
        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var createdNew);
        if (!createdNew)
        {
            Log.Info("TaskbarTools läuft bereits – zweite Instanz wird beendet.");
            Exit();
            return;
        }

        Log.Info($"TaskbarTools {typeof(App).Assembly.GetName().Version} startet.");
        _dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();

        _trayIcon = new TrayIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"), "TaskbarTools", BuildTrayMenu);

        // Läuft unabhängig von den Widgets, damit er auch während eines Neuaufbaus aktiv ist.
        _taskbarGuard = new TaskbarZOrderGuard(() => _settings.Current.TaskbarFixExcludedProcesses);
        if (_settings.Current.TaskbarFixEnabled) _taskbarGuard.Start();

        _widgetManager = new WidgetManager(CreateWidgets());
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

    private IReadOnlyList<TrayMenuItem> BuildTrayMenu()
    {
        var items = new List<TrayMenuItem>();
        if (_headsetWidget is not null)
        {
            items.AddRange(_headsetWidget.GetTrayMenuItems());
            items.Add(TrayMenuItem.Separator);
        }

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
        items.Add(new("Log-Ordner öffnen", () => OpenFolder(AppPaths.LogDirectory)));
        items.Add(new("Einstellungsordner öffnen", () => OpenFolder(AppPaths.ConfigDirectory)));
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

    private static void OpenFolder(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn($"Ordner konnte nicht geöffnet werden: {path}", ex);
        }
    }

    private void Shutdown()
    {
        Log.Info("TaskbarTools wird beendet.");
        try
        {
            _widgetManager?.Dispose();
            _adb?.Dispose();
            _taskbarGuard?.Dispose();
            _trayIcon?.Dispose();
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
