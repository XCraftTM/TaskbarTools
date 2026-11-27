using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TaskbarTools.App.Hosting;
using TaskbarTools.App.Widgets.Headset;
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
    HeadsetWidget? Headset,
    string? ActiveAdbPath);

/// <summary>Einstellungsfenster. Jede Änderung wird sofort gespeichert und angewendet.</summary>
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
        this.SetWindowSize(640, 820);
        this.CenterOnScreen();

        Load();
    }

    private AppSettings Settings => _context.Store.Current;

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
            WidgetTogglePanel.Children.Clear();
            foreach (var widget in _context.Widgets.Widgets)
            {
                var toggle = new ToggleSwitch
                {
                    Header = null,
                    OnContent = widget.DisplayName,
                    OffContent = widget.DisplayName,
                    IsOn = !Settings.DisabledWidgets.Contains(widget.Id),
                    Tag = widget.Id,
                };
                toggle.Toggled += OnWidgetToggled;
                WidgetTogglePanel.Children.Add(toggle);
            }

            // Kopfhörer
            HeadsetCombo.Items.Clear();
            if (_context.Headset is { } headset)
            {
                foreach (var choice in headset.GetDeviceChoices())
                {
                    var item = new ComboBoxItem { Content = choice.Label, Tag = choice.Address ?? string.Empty };
                    HeadsetCombo.Items.Add(item);
                    if (choice.IsSelected) HeadsetCombo.SelectedItem = item;
                }
            }
            HeadsetCombo.IsEnabled = _context.Headset is not null;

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

    private void OnWidgetToggled(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not ToggleSwitch { Tag: string id } toggle) return;
        _context.Store.Update(s =>
        {
            s.DisabledWidgets.Remove(id);
            if (!toggle.IsOn) s.DisabledWidgets.Add(id);
        });
        _ = _context.Widgets.ApplyEnabledAsync();
    }

    private void OnHeadsetSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || HeadsetCombo.SelectedItem is not ComboBoxItem { Tag: string address }) return;
        _context.Headset?.SelectDevice(address.Length == 0 ? null : address);
    }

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
