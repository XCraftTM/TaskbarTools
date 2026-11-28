using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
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
        this.SetWindowSize(780, 860);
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
            BuildWidgetRows();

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

    private static readonly (WidgetPlacement Value, string Label)[] PlacementChoices =
    [
        (WidgetPlacement.Left, "Ganz links"),
        (WidgetPlacement.NextToStart, "Neben dem Startknopf"),
        (WidgetPlacement.NextToTray, "Neben dem Infobereich"),
    ];

    private static readonly (WidgetMonitors Value, string Label)[] MonitorChoices =
    [
        (WidgetMonitors.All, "Alle Monitore"),
        (WidgetMonitors.PrimaryOnly, "Nur Hauptmonitor"),
        (WidgetMonitors.SecondaryOnly, "Nur Nebenmonitore"),
    ];

    /// <summary>Eine Karte pro Widget: an/aus, nach links/rechts, Platzierung, Monitore.</summary>
    private void BuildWidgetRows()
    {
        var manager = _context.Widgets;
        WidgetRowsPanel.Children.Clear();

        foreach (var widget in manager.Widgets)
        {
            var layout = manager.GetLayout(widget);

            var enabled = new ToggleSwitch { IsOn = manager.IsEnabled(widget), MinWidth = 0, OnContent = string.Empty, OffContent = string.Empty };
            AutomationProperties.SetName(enabled, $"{widget.DisplayName} anzeigen");
            enabled.Toggled += async (_, _) =>
            {
                if (_loading) return;
                await manager.SetEnabledAsync(widget, enabled.IsOn);
                RefreshWidgetRowsLater();
            };

            var left = IconButton("", $"{widget.DisplayName} nach links", manager.CanMove(widget, -1), async () => await manager.MoveAsync(widget, -1));
            var right = IconButton("", $"{widget.DisplayName} nach rechts", manager.CanMove(widget, +1), async () => await manager.MoveAsync(widget, +1));

            var placement = Choice(PlacementChoices, layout.Placement, $"Platzierung {widget.DisplayName}", async value => await manager.SetPlacementAsync(widget, value));
            var monitors = Choice(MonitorChoices, layout.Monitors, $"Monitore {widget.DisplayName}", async value => await manager.SetMonitorsAsync(widget, value));

            var name = new TextBlock { Text = widget.DisplayName, VerticalAlignment = VerticalAlignment.Center };

            var grid = new Grid { ColumnSpacing = 8 };
            foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto })
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            }
            Place(grid, enabled, 0);
            Place(grid, name, 1);
            Place(grid, left, 2);
            Place(grid, right, 3);
            Place(grid, placement, 4);
            Place(grid, monitors, 5);

            WidgetRowsPanel.Children.Add(new Border { Style = (Style)Root.Resources["Card"], Child = grid });
        }

        var monitorCount = manager.MonitorCount;
        WidgetRowsPanel.Children.Add(new TextBlock
        {
            Text = $"{monitorCount} Taskbar{(monitorCount == 1 ? string.Empty : "s")} erkannt. Änderungen an Reihenfolge, Platzierung und Monitoren bauen die Widgets kurz neu auf.",
            Style = (Style)Root.Resources["Description"],
            Margin = new Thickness(2, 4, 0, 0),
        });
    }

    private Button IconButton(string glyph, string name, bool isEnabled, Func<Task> onClick)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 12 },
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            IsEnabled = isEnabled,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        button.Click += async (_, _) =>
        {
            await onClick();
            BuildWidgetRows();
        };
        return button;
    }

    private ComboBox Choice<T>((T Value, string Label)[] choices, T current, string name, Func<T, Task> onChanged) where T : struct, Enum
    {
        var combo = new ComboBox { MinWidth = 170, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(combo, name);
        foreach (var (value, label) in choices)
        {
            var item = new ComboBoxItem { Content = label, Tag = value };
            combo.Items.Add(item);
            if (EqualityComparer<T>.Default.Equals(value, current)) combo.SelectedItem = item;
        }
        combo.SelectionChanged += async (_, _) =>
        {
            if (_loading || combo.SelectedItem is not ComboBoxItem { Tag: T value }) return;
            await onChanged(value);
            BuildWidgetRows();
        };
        return combo;
    }

    private static void Place(Grid grid, FrameworkElement element, int column)
    {
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    /// <summary>Pfeile neu bewerten (an/aus ändert, wer Nachbarn hat), ohne den gerade bedienten Schalter zu zerstören.</summary>
    private void RefreshWidgetRowsLater() => DispatcherQueue.TryEnqueue(BuildWidgetRows);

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
