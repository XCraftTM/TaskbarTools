using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TaskbarTools.App.Hosting;
using TaskbarTools.App.Widgets;
using TaskbarTools.App.Widgets.Battery;
using TaskbarTools.Core.Diagnostics;
using TaskbarTools.Core.Settings;
using TaskbarTools.Core.Toggles;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using WinUIEx;

namespace TaskbarTools.App.Editor;

/// <summary>
/// Visual widget editor: a mock taskbar with the library's three areas
/// (far left, next to Start, next to the notification area). Widgets can be moved by drag &amp; drop,
/// added from the palette, and configured or removed in the properties pane.
/// </summary>
public sealed partial class WidgetEditorWindow : Window
{
    private readonly WidgetManager _manager;
    private readonly Dictionary<ListView, (ObservableCollection<EditorItem> Items, WidgetPlacement Placement)> _zones;
    private ListView? _dragSource;
    private EditorItem? _dragItem;
    private string? _selectedId;
    private bool _loading;

    public WidgetEditorWindow(WidgetManager manager)
    {
        _manager = manager;
        InitializeComponent();

        AppWindow.TitleBar.PreferredTheme = Microsoft.UI.Windowing.TitleBarTheme.UseDefaultAppMode;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        this.SetWindowSize(1180, 760);
        this.CenterOnScreen();

        _zones = new()
        {
            [LeftZone] = ([], WidgetPlacement.Left),
            [StartZone] = ([], WidgetPlacement.NextToStart),
            [TrayZone] = ([], WidgetPlacement.NextToTray),
        };
        foreach (var (zone, (items, _)) in _zones)
        {
            zone.ItemsSource = items;
            zone.DragItemsStarting += OnDragItemsStarting;
            zone.DragOver += OnDragOver;
            zone.Drop += OnDrop;
            zone.DragItemsCompleted += OnDragItemsCompleted;
            zone.SelectionChanged += OnSelectionChanged;
        }
        AutomationProperties.SetName(LeftZone, "Far left area");
        AutomationProperties.SetName(StartZone, "Area next to Start");
        AutomationProperties.SetName(TrayZone, "Area next to notification area");

        BuildPalette();
        LoadItems();

        _manager.LayoutChanged += OnLayoutChanged;
        Closed += (_, _) => _manager.LayoutChanged -= OnLayoutChanged;
    }

    private WidgetServices Services => _manager.Services;

    // ── Taskbar mock ─────────────────────────────────────────────────────────

    private void OnLayoutChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(() =>
    {
        // Don't interfere during a drag; it reloads afterwards anyway.
        if (_dragItem is null) LoadItems();
    });

    private void LoadItems()
    {
        _loading = true;
        try
        {
            foreach (var (items, _) in _zones.Values) items.Clear();
            foreach (var instance in _manager.Instances)
            {
                var zone = _zones.First(z => z.Value.Placement == instance.Placement);
                zone.Value.Items.Add(CreateItem(instance));
            }

            // Restore the selection.
            foreach (var (zone, (items, _)) in _zones)
            {
                zone.SelectedItem = items.FirstOrDefault(i => i.Id == _selectedId);
            }
        }
        finally
        {
            _loading = false;
        }
        ShowProperties();
    }

    private EditorItem CreateItem(WidgetInstanceSettings instance)
    {
        var title = WidgetCatalog.Describe(instance, Services);
        var typeName = WidgetCatalog.GetType(instance.Type)?.Name ?? instance.Type;
        return new EditorItem
        {
            Id = instance.Id,
            Title = title,
            Glyph = WidgetCatalog.Glyph(instance, Services),
            Opacity = instance.Enabled ? 1.0 : 0.45,
            ChipWidth = instance.Type switch
            {
                WidgetTypes.Spotify => 150,
                WidgetTypes.Toggle => 150,
                _ => 180,
            },
            ToolTip = $"{typeName}: {title}{(instance.Enabled ? string.Empty : " (hidden)")}",
        };
    }

    // ── Drag & Drop ──────────────────────────────────────────────────────────

    private void OnDragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        _dragSource = (ListView)sender;
        _dragItem = e.Items.FirstOrDefault() as EditorItem;
        e.Data.RequestedOperation = DataPackageOperation.Move;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (_dragItem is not null) e.AcceptedOperation = DataPackageOperation.Move;
    }

    /// <summary>
    /// Only for dragging <b>between</b> areas – within an area the ListView reorders by itself.
    /// </summary>
    private void OnDrop(object sender, DragEventArgs e)
    {
        var target = (ListView)sender;
        if (_dragItem is null || _dragSource is null || ReferenceEquals(target, _dragSource)) return;

        var sourceItems = _zones[_dragSource].Items;
        var targetItems = _zones[target].Items;
        var index = InsertionIndex(target, e.GetPosition(target));

        sourceItems.Remove(_dragItem);
        targetItems.Insert(Math.Min(index, targetItems.Count), _dragItem);
        e.Handled = true;

        // DragItemsCompleted is not raised reliably once the item has left the source.
        CommitArrangement();
    }

    private void OnDragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        if (_dragItem is not null) CommitArrangement();
    }

    /// <summary>Position between chips: before the first chip whose center is right of the pointer.</summary>
    private static int InsertionIndex(ListView list, Point position)
    {
        for (var i = 0; i < list.Items.Count; i++)
        {
            if (list.ContainerFromIndex(i) is not ListViewItem container) continue;
            var origin = container.TransformToVisual(list).TransformPoint(new Point(0, 0));
            if (position.X < origin.X + container.ActualWidth / 2) return i;
        }
        return list.Items.Count;
    }

    private void CommitArrangement()
    {
        if (_dragItem is not null) _selectedId = _dragItem.Id;
        _dragItem = null;
        _dragSource = null;

        var arrangement = new List<(string, WidgetPlacement)>();
        foreach (var zone in new[] { LeftZone, StartZone, TrayZone })
        {
            var (items, placement) = _zones[zone];
            arrangement.AddRange(items.Select(i => (i.Id, placement)));
        }
        _manager.ApplyArrangement(arrangement);
    }

    // ── Selection and properties ─────────────────────────────────────────────

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var list = (ListView)sender;
        if (list.SelectedItem is not EditorItem item) return;

        _selectedId = item.Id;
        _loading = true;
        foreach (var other in _zones.Keys.Where(z => !ReferenceEquals(z, list))) other.SelectedItem = null;
        _loading = false;
        ShowProperties();
    }

    private void ShowProperties()
    {
        PropertiesPanel.Children.Clear();
        var instance = _manager.Instances.FirstOrDefault(i => i.Id == _selectedId);
        if (instance is null)
        {
            PropertiesPanel.Children.Add(new TextBlock
            {
                Text = "Select a widget in the taskbar above to configure it – or add a new one with the buttons above.",
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                TextWrapping = TextWrapping.Wrap,
            });
            return;
        }

        var id = instance.Id;
        var typeInfo = WidgetCatalog.GetType(instance.Type);

        // Header
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        header.Children.Add(new FontIcon { Glyph = WidgetCatalog.Glyph(instance, Services), FontSize = 24 });
        var titles = new StackPanel();
        titles.Children.Add(new TextBlock { Text = WidgetCatalog.Describe(instance, Services), Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        titles.Children.Add(new TextBlock
        {
            Text = typeInfo is null ? instance.Type : $"{typeInfo.Name} – {typeInfo.Description}",
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        });
        header.Children.Add(titles);
        PropertiesPanel.Children.Add(header);

        // Show
        var enabled = new ToggleSwitch { Header = "Show", IsOn = instance.Enabled };
        enabled.Toggled += async (_, _) =>
        {
            try
            {
                await _manager.SetEnabledAsync(id, enabled.IsOn);
            }
            catch (Exception ex)
            {
                Log.Error($"Could not toggle widget '{id}'", ex);
            }
        };
        PropertiesPanel.Children.Add(enabled);

        // Type-specific
        if (instance.Type == WidgetTypes.Battery) PropertiesPanel.Children.Add(DeviceChoice(instance));
        if (instance.Type == WidgetTypes.Toggle) PropertiesPanel.Children.Add(ToggleChoice(instance));

        // Area and monitors
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        row.Children.Add(Choice("Area", instance.Placement,
            [(WidgetPlacement.Left, "Far left"), (WidgetPlacement.NextToStart, "Next to Start"), (WidgetPlacement.NextToTray, "Next to notification area")],
            value => _manager.Update(id, i => i.Placement = value, "area changed")));
        row.Children.Add(Choice("Monitors", instance.Monitors,
            [(WidgetMonitors.All, "All monitors"), (WidgetMonitors.PrimaryOnly, "Primary monitor only"), (WidgetMonitors.SecondaryOnly, "Secondary monitors only")],
            value => _manager.Update(id, i => i.Monitors = value, "monitors changed")));
        PropertiesPanel.Children.Add(row);

        // Remove
        var remove = new Button { Content = "Remove widget", Margin = new Thickness(0, 8, 0, 0) };
        remove.Click += (_, _) =>
        {
            _selectedId = null;
            _manager.Remove(id);
        };
        PropertiesPanel.Children.Add(remove);
    }

    private ComboBox DeviceChoice(WidgetInstanceSettings instance)
    {
        var combo = new ComboBox { Header = "Device", MinWidth = 320 };
        var current = instance.Get("device") ?? string.Empty;
        var choices = new List<(string Address, string Label)> { (string.Empty, "Automatic (connected headphones)") };
        choices.AddRange(Services.Bluetooth.Devices.Select(d => (d.Address, $"{d.Name} – {DeviceGlyphs.Label(d.Kind)}{(d.IsConnected ? string.Empty : " (disconnected)")}")));
        if (current.Length > 0 && choices.All(c => c.Address != current)) choices.Add((current, $"{current} (not found)"));

        foreach (var (address, label) in choices)
        {
            var item = new ComboBoxItem { Content = label, Tag = address };
            combo.Items.Add(item);
            if (address == current) combo.SelectedItem = item;
        }

        var id = instance.Id;
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is not ComboBoxItem { Tag: string address }) return;
            _manager.Update(id, i =>
            {
                if (address.Length == 0) i.Config.Remove("device");
                else i.Config["device"] = address;
            }, "device changed");
        };
        return combo;
    }

    private ComboBox ToggleChoice(WidgetInstanceSettings instance)
    {
        var combo = new ComboBox { Header = "Toggle", MinWidth = 320 };
        var current = WidgetCatalog.ParseToggle(instance);
        foreach (var toggle in QuickToggleService.Catalog)
        {
            var item = new ComboBoxItem { Content = $"{toggle.Name} – {toggle.Description}", Tag = toggle.Kind.ToString() };
            combo.Items.Add(item);
            if (toggle.Kind == current) combo.SelectedItem = item;
        }

        var id = instance.Id;
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: string kind }) _manager.Update(id, i => i.Config["toggle"] = kind, "toggle changed");
        };
        return combo;
    }

    private static ComboBox Choice<T>(string header, T current, (T Value, string Label)[] choices, Action<T> onChanged) where T : struct, Enum
    {
        var combo = new ComboBox { Header = header, MinWidth = 200 };
        foreach (var (value, label) in choices)
        {
            var item = new ComboBoxItem { Content = label, Tag = value };
            combo.Items.Add(item);
            if (EqualityComparer<T>.Default.Equals(value, current)) combo.SelectedItem = item;
        }
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: T value } && !EqualityComparer<T>.Default.Equals(value, current)) onChanged(value);
        };
        return combo;
    }

    // ── Palette ──────────────────────────────────────────────────────────────

    private void BuildPalette()
    {
        PalettePanel.Children.Add(new TextBlock { Text = "Add:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });

        foreach (var type in WidgetCatalog.Types)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            content.Children.Add(new FontIcon { Glyph = type.Glyph, FontSize = 14 });
            content.Children.Add(new TextBlock { Text = type.Name });

            var button = new Button { Content = content };
            ToolTipService.SetToolTip(button, type.Description);
            AutomationProperties.SetName(button, $"Add {type.Name}");

            switch (type.Type)
            {
                case WidgetTypes.Battery:
                    button.Flyout = DeviceFlyout(type);
                    break;
                case WidgetTypes.Toggle:
                    button.Flyout = ToggleFlyout(type);
                    break;
                case WidgetTypes.Quest when Services.Quest is null:
                    button.IsEnabled = false;
                    ToolTipService.SetToolTip(button, "adb.exe was not found (winget install Google.PlatformTools)");
                    break;
                default:
                    button.Click += (_, _) => AddWidget(type, null);
                    break;
            }
            PalettePanel.Children.Add(button);
        }
    }

    /// <summary>The device list is rebuilt on every open so newly paired devices show up.</summary>
    private MenuFlyout DeviceFlyout(WidgetTypeInfo type)
    {
        var flyout = new MenuFlyout();
        flyout.Opening += (_, _) =>
        {
            flyout.Items.Clear();
            var auto = new MenuFlyoutItem { Text = "Automatic (connected headphones)", Icon = new FontIcon { Glyph = "" } };
            auto.Click += (_, _) => AddWidget(type, null);
            flyout.Items.Add(auto);
            flyout.Items.Add(new MenuFlyoutSeparator());

            var devices = Services.Bluetooth.Devices;
            if (devices.Count == 0)
            {
                flyout.Items.Add(new MenuFlyoutItem { Text = "No paired devices that report battery level", IsEnabled = false });
            }
            foreach (var device in devices)
            {
                var item = new MenuFlyoutItem
                {
                    Text = $"{device.Name}  ·  {DeviceGlyphs.Label(device.Kind)}{(device.BatteryPercent is { } p ? $"  ·  {p} %" : string.Empty)}",
                    Icon = new FontIcon { Glyph = DeviceGlyphs.For(device.Kind) },
                };
                var address = device.Address;
                item.Click += (_, _) => AddWidget(type, new() { ["device"] = address });
                flyout.Items.Add(item);
            }
        };
        return flyout;
    }

    private MenuFlyout ToggleFlyout(WidgetTypeInfo type)
    {
        var flyout = new MenuFlyout();
        foreach (var toggle in QuickToggleService.Catalog)
        {
            var item = new MenuFlyoutItem
            {
                Text = toggle.RequiresElevation ? $"{toggle.Name} (Admin)" : toggle.Name,
                Icon = new FontIcon { Glyph = toggle.Glyph },
            };
            ToolTipService.SetToolTip(item, toggle.Description);
            var kind = toggle.Kind.ToString();
            item.Click += (_, _) => AddWidget(type, new() { ["toggle"] = kind });
            flyout.Items.Add(item);
        }
        return flyout;
    }

    private void AddWidget(WidgetTypeInfo type, Dictionary<string, string>? config)
    {
        var instance = new WidgetInstanceSettings
        {
            Type = type.Type,
            Placement = type.DefaultPlacement,
            Config = config ?? [],
        };
        _selectedId = instance.Id;
        _manager.Add(instance);
    }
}
