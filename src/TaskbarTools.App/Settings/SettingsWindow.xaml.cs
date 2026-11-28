using Microsoft.UI.Xaml;
using TaskbarTools.App.Hosting;
using TaskbarTools.App.Widgets;
using TaskbarTools.Core;
using TaskbarTools.Core.Adb;
using TaskbarTools.Core.Settings;
using TaskbarTools.Core.Taskbar;
using WinUIEx;

namespace TaskbarTools.App.Settings;

/// <summary>Was das Einstellungsfenster braucht, um Änderungen sofort anzuwenden.</summary>
public sealed record SettingsContext(
    SettingsStore Store,
    WidgetManager Widgets,
    TaskbarZOrderGuard Guard,
    string? ActiveAdbPath,
    Action OpenEditor);

/// <summary>Einstellungsfenster. Jede Änderung wird sofort gespeichert und angewendet. Widgets selbst: siehe Widget-Editor.</summary>
public sealed partial class SettingsWindow : Window
{
    private readonly SettingsContext _context;
    private readonly string _exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "TaskbarTools.exe");
    private bool _loading;

    public SettingsWindow(SettingsContext context)
    {
        _context = context;
        InitializeComponent();

        ExtendsContentIntoTitleBar = false;
        // Titelleiste im selben Hell/Dunkel-Modus wie der Inhalt.
        AppWindow.TitleBar.PreferredTheme = Microsoft.UI.Windowing.TitleBarTheme.UseDefaultAppMode;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        this.SetWindowSize(720, 820);
        this.CenterOnScreen();

        _context.Widgets.LayoutChanged += OnLayoutChanged;
        Closed += (_, _) => _context.Widgets.LayoutChanged -= OnLayoutChanged;
        Load();
    }

    private AppSettings Settings => _context.Store.Current;

    private void OnLayoutChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(UpdateWidgetSummary);

    private void Load()
    {
        _loading = true;
        try
        {
            // Allgemein
            AutostartToggle.IsOn = Autostart.IsEnabledFor(_exePath);
            var registered = Autostart.RegisteredPath;
            AutostartDescription.Text = registered is not null && !Autostart.IsEnabledFor(_exePath)
                ? $"Eingetragen ist eine andere Kopie: {registered}"
                : "Startet TaskbarTools beim Anmelden (ohne Admin-Rechte).";

            // Widgets
            UpdateWidgetSummary();

            // Quest
            AutoWirelessToggle.IsOn = Settings.AutoWirelessAdb;
            AdbPathBox.Text = Settings.AdbPath ?? string.Empty;
            AdbPathDescription.Text = _context.ActiveAdbPath is { } adb
                ? $"Verwendet: {adb}. Änderungen gelten nach einem Neustart von TaskbarTools."
                : "adb.exe wurde nicht gefunden (winget install Google.PlatformTools). Quest-Widget ist aus.";

            // Taskbar
            GuardToggle.IsOn = _context.Guard.IsRunning;
            UpdateGuardDescription();
            ExclusionsBox.Text = string.Join(Environment.NewLine, Settings.TaskbarFixExcludedProcesses);

            // Info
            VersionText.Text = $"TaskbarTools {typeof(App).Assembly.GetName().Version?.ToString(3)}";
            ExePathText.Text = _exePath;
        }
        finally
        {
            _loading = false;
        }
    }

    private void UpdateWidgetSummary()
    {
        var instances = _context.Widgets.Instances;
        var shown = instances.Count(i => i.Enabled);
        var names = string.Join(", ", instances.Where(i => i.Enabled).Select(i => WidgetCatalog.Describe(i, _context.Widgets.Services)));
        var monitors = _context.Widgets.MonitorCount;
        WidgetSummaryText.Text = $"{shown} von {instances.Count} Widgets aktiv{(names.Length > 0 ? $": {names}" : string.Empty)}. {monitors} Taskbar{(monitors == 1 ? string.Empty : "s")} erkannt.";
    }

    private void UpdateGuardDescription() =>
        GuardDescription.Text = _context.Guard.LastCorrection is { } last
            ? $"Holt die Taskbar zurück, wenn sie hinter Fenstern verschwindet. Bisher {_context.Guard.CorrectionCount}× korrigiert, zuletzt {last:HH:mm}."
            : "Holt die Taskbar zurück, wenn sie hinter Fenstern verschwindet. Echte Vollbild-Apps bleiben unberührt.";

    private void OnAutostartToggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (AutostartToggle.IsOn) Autostart.Enable(_exePath);
        else Autostart.Disable();
        Load();
    }

    private void OnOpenEditorClick(object sender, RoutedEventArgs e) => _context.OpenEditor();

    private void OnAutoWirelessToggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _context.Store.Update(s => s.AutoWirelessAdb = AutoWirelessToggle.IsOn);
    }

    private void OnAdbPathLostFocus(object sender, RoutedEventArgs e)
    {
        var path = AdbPathBox.Text.Trim().Trim('"');
        var value = path.Length == 0 ? null : path;
        if (value == Settings.AdbPath) return;
        _context.Store.Update(s => s.AdbPath = value);
        AdbPathDescription.Text = value is not null && !File.Exists(value)
            ? "Datei nicht gefunden – es wird weiter automatisch gesucht."
            : $"Gespeichert. Gilt nach einem Neustart von TaskbarTools. (Automatisch gefunden: {AdbLocator.Find(null) ?? "nichts"})";
    }

    private void OnGuardToggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (GuardToggle.IsOn) _context.Guard.Start();
        else _context.Guard.Stop();
        _context.Store.Update(s => s.TaskbarFixEnabled = GuardToggle.IsOn);
        UpdateGuardDescription();
    }

    private void OnExclusionsLostFocus(object sender, RoutedEventArgs e)
    {
        var names = ExclusionsBox.Text
            .Split(['\r', '\n', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        _context.Store.Update(s => s.TaskbarFixExcludedProcesses = names);
        ExclusionsBox.Text = string.Join(Environment.NewLine, names);
    }

    private void OnOpenLogsClick(object sender, RoutedEventArgs e) => ShellLauncher.OpenFolder(AppPaths.LogDirectory);

    private void OnOpenConfigClick(object sender, RoutedEventArgs e) => ShellLauncher.OpenFolder(AppPaths.ConfigDirectory);
}
