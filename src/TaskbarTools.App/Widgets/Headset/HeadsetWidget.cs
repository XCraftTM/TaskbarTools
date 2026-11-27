using System.Diagnostics;
using Microsoft.UI.Xaml;
using TaskbarTools.App.Tray;
using TaskbarTools.Core.Bluetooth;
using TaskbarTools.Core.Diagnostics;
using TaskbarTools.Core.Settings;

namespace TaskbarTools.App.Widgets.Headset;

/// <summary>Bluetooth-Kopfhörer: Akkustand und Verbindungsstatus.</summary>
public sealed class HeadsetWidget : ITaskbarWidget
{
    private readonly SettingsStore _settings;
    private readonly BluetoothBatteryService _service;
    private bool _isVisible;

    public HeadsetWidget(SettingsStore settings)
    {
        _settings = settings;
        _service = new BluetoothBatteryService(settings.Current.HeadsetAddress);
        _service.StateChanged += OnStateChanged;
        _isVisible = _service.State.HasDevice;
    }

    public string Id => "headset";

    public string DisplayName => "Kopfhörer";

    public double PreferredWidth => 84;

    public ushort Order => 20;

    public bool IsVisible => _isVisible;

    public event EventHandler? VisibilityChanged;

    public FrameworkElement CreateCompactView() => new HeadsetCompactView(_service);

    public FrameworkElement? CreateDetailView() => new HeadsetDetailView(_service);

    public IReadOnlyList<WidgetAction> GetActions()
    {
        var actions = new List<WidgetAction>
        {
            WidgetAction.Create("Bluetooth-Einstellungen", "", () => OpenSettings("ms-settings:bluetooth")),
            WidgetAction.Create("Sound-Einstellungen", "", () => OpenSettings("ms-settings:sound")),
            new("Jetzt aktualisieren", "", () => Task.Run(_service.Refresh)),
            WidgetAction.Separator,
        };

        foreach (var choice in GetDeviceChoices())
        {
            actions.Add(WidgetAction.Create(choice.Label, choice.Address is null ? "" : string.Empty, () => SelectDevice(choice.Address), isChecked: choice.IsSelected));
        }

        return actions;
    }

    /// <summary>Einträge fürs Tray-Menü: Geräteauswahl.</summary>
    public IReadOnlyList<TrayMenuItem> GetTrayMenuItems() =>
        GetDeviceChoices().Select(c => new TrayMenuItem($"Kopfhörer: {c.Label}", () => SelectDevice(c.Address), IsChecked: c.IsSelected)).ToList();

    public static void OpenSettings(string uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn($"Einstellungen konnten nicht geöffnet werden: {uri}", ex);
        }
    }

    private List<DeviceChoice> GetDeviceChoices()
    {
        var choices = new List<DeviceChoice> { new("Automatisch", null, _service.PreferredAddress is null) };
        foreach (var device in BluetoothBatteryService.FindBatteryDevices())
        {
            var label = device.IsLowEnergy ? $"{device.Name} (BLE)" : device.Name;
            choices.Add(new(label, device.Address, _service.PreferredAddress == device.Address));
        }
        return choices;
    }

    private void SelectDevice(string? address)
    {
        _settings.Update(s => s.HeadsetAddress = address);
        _service.PreferredAddress = address;
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        var visible = _service.State.HasDevice;
        if (visible == _isVisible) return;
        _isVisible = visible;
        VisibilityChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        _service.StateChanged -= OnStateChanged;
        _service.Dispose();
    }

    private sealed record DeviceChoice(string Label, string? Address, bool IsSelected);
}
