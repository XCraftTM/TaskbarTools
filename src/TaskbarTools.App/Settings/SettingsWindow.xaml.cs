using Microsoft.UI.Xaml;
using TaskbarTools.App.Hosting;
using TaskbarTools.App.Widgets;
using TaskbarTools.Core;
using TaskbarTools.Core.Adb;
using TaskbarTools.Core.Settings;
using TaskbarTools.Core.Taskbar;
using WinUIEx;

namespace TaskbarTools.App.Settings;

/// <summary>What the settings window needs to apply changes immediately.</summary>
public sealed record SettingsContext(
    SettingsStore Store,
    WidgetManager Widgets,
    TaskbarZOrderGuard Guard,
    string? ActiveAdbPath,
    Action OpenEditor);

/// <summary>Settings window. Every change is saved and applied immediately. For the widgets themselves, see the widget editor.</summary>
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
        // Title bar in the same light/dark mode as the content.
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
            // General
            AutostartToggle.IsOn = Autostart.IsEnabledFor(_exePath);
            var registered = Autostart.RegisteredPath;
            AutostartDescription.Text = registered is not null && !Autostart.IsEnabledFor(_exePath)
                ? $"Another copy is registered: {registered}"
                : "Starts TaskbarTools when you sign in (no admin rights needed).";

            // Widgets
            UpdateWidgetSummary();

            // Quest
            AutoWirelessToggle.IsOn = Settings.AutoWirelessAdb;
            AdbPathBox.Text = Settings.AdbPath ?? string.Empty;
            AdbPathDescription.Text = _context.ActiveAdbPath is { } adb
                ? $"Using: {adb}. Changes take effect after restarting TaskbarTools."
                : "adb.exe was not found (winget install Google.PlatformTools). The Quest widget is off.";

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
        WidgetSummaryText.Text = $"{shown} of {instances.Count} widgets active{(names.Length > 0 ? $": {names}" : string.Empty)}. {monitors} taskbar{(monitors == 1 ? string.Empty : "s")} detected.";
    }

    private void UpdateGuardDescription() =>
        GuardDescription.Text = _context.Guard.LastCorrection is { } last
            ? $"Brings the taskbar back when it disappears behind windows. Corrected {_context.Guard.CorrectionCount}× so far, last at {last:HH:mm}."
            : "Brings the taskbar back when it disappears behind windows. True fullscreen apps are left alone.";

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
            ? "File not found – falling back to automatic search."
            : $"Saved. Takes effect after restarting TaskbarTools. (Found automatically: {AdbLocator.Find(null) ?? "nothing"})";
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
