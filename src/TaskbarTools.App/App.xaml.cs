using System.Diagnostics;
using Microsoft.UI.Xaml;
using TaskbarTools.App.Hosting;
using TaskbarTools.App.Tray;
using TaskbarTools.App.Widgets;
using TaskbarTools.App.Widgets.Placeholder;
using TaskbarTools.Core;
using TaskbarTools.Core.Diagnostics;

namespace TaskbarTools.App;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\TaskbarTools.SingleInstance";

    private Mutex? _singleInstanceMutex;
    private TrayIcon? _trayIcon;
    private WidgetManager? _widgetManager;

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

        _trayIcon = new TrayIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"), "TaskbarTools", BuildTrayMenu);

        _widgetManager = new WidgetManager(CreateWidgets());
        await _widgetManager.StartAsync();
    }

    private static List<ITaskbarWidget> CreateWidgets() =>
    [
        new PlaceholderWidget(),
    ];

    private IReadOnlyList<TrayMenuItem> BuildTrayMenu() =>
    [
        new("Widgets neu laden", () => _ = _widgetManager?.RebuildAsync("manuell")),
        new("Log-Ordner öffnen", () => OpenFolder(AppPaths.LogDirectory)),
        TrayMenuItem.Separator,
        new("Beenden", Shutdown),
    ];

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
