using Microsoft.UI.Xaml;
using TaskbarTools.App.Tray;
using TaskbarTools.Core.Bluetooth;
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

    /// <summary>Einträge fürs Tray-Menü: Geräteauswahl.</summary>
    public IReadOnlyList<TrayMenuItem> GetTrayMenuItems()
    {
        var items = new List<TrayMenuItem>
        {
            new("Kopfhörer: automatisch", () => SelectDevice(null), IsChecked: _service.PreferredAddress is null),
        };

        foreach (var device in BluetoothBatteryService.FindBatteryDevices())
        {
            var label = device.IsLowEnergy ? $"Kopfhörer: {device.Name} (BLE)" : $"Kopfhörer: {device.Name}";
            items.Add(new(label, () => SelectDevice(device.Address), IsChecked: _service.PreferredAddress == device.Address));
        }

        return items;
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
}
