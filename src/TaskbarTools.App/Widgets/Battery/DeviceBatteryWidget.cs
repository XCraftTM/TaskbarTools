using System.Diagnostics;
using Microsoft.UI.Xaml;
using TaskbarTools.Core.Bluetooth;
using TaskbarTools.Core.Diagnostics;
using TaskbarTools.Core.Settings;

namespace TaskbarTools.App.Widgets.Battery;

/// <summary>
/// Battery of a Bluetooth device (headphones, mouse, keyboard, controller, …). Can be added any number of times.
/// Without a fixed device ("automatic") it shows the connected headphones.
/// </summary>
public sealed class DeviceBatteryWidget : ITaskbarWidget
{
    private readonly WidgetInstanceSettings _instance;
    private readonly WidgetServices _services;
    private bool _isVisible;

    public DeviceBatteryWidget(WidgetInstanceSettings instance, WidgetServices services)
    {
        _instance = instance;
        _services = services;
        Monitor.Changed += OnChanged;
        _isVisible = Device is not null;
    }

    public string Id => _instance.Id;

    public string DisplayName => Device?.Name ?? "Device battery";

    public double PreferredWidth => 84;

    public bool IsVisible => _isVisible;

    public event EventHandler? VisibilityChanged;

    /// <summary>Raised on a background thread when the displayed device changes.</summary>
    public event EventHandler? DeviceChanged;

    public BluetoothBatteryMonitor Monitor => _services.Bluetooth;

    /// <summary>Fixed address, or null (automatic).</summary>
    public string? Address => _instance.Get("device");

    /// <summary>The displayed device (or null if not found).</summary>
    public BatteryDevice? Device => Address is { } address ? Monitor.Find(address) : Monitor.ResolveAutomatic();

    public FrameworkElement CreateCompactView() => new DeviceBatteryCompactView(this);

    public FrameworkElement? CreateDetailView() => new DeviceBatteryDetailView(this);

    public IReadOnlyList<WidgetAction> GetActions()
    {
        var actions = new List<WidgetAction>
        {
            WidgetAction.Create("Bluetooth settings", "", () => OpenSettings("ms-settings:bluetooth")),
            new("Refresh now", "", () => Task.Run(Monitor.Refresh)),
            WidgetAction.Separator,
            WidgetAction.Create("Automatic (headphones)", "", () => SelectDevice(null), isChecked: Address is null),
        };

        foreach (var device in Monitor.Devices)
        {
            actions.Add(WidgetAction.Create(device.Name, DeviceGlyphs.For(device.Kind), () => SelectDevice(device.Address), isChecked: Address == device.Address));
        }
        return actions;
    }

    public void SelectDevice(string? address)
    {
        _services.Settings.Update(_ =>
        {
            if (address is null) _instance.Config.Remove("device");
            else _instance.Config["device"] = address;
        });
        OnChanged(this, EventArgs.Empty);
    }

    public static void OpenSettings(string uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not open settings: {uri}", ex);
        }
    }

    private void OnChanged(object? sender, EventArgs e)
    {
        DeviceChanged?.Invoke(this, EventArgs.Empty);
        var visible = Device is not null;
        if (visible == _isVisible) return;
        _isVisible = visible;
        VisibilityChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose() => Monitor.Changed -= OnChanged;
}
