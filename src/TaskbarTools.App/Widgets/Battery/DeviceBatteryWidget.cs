using System.Diagnostics;
using Microsoft.UI.Xaml;
using TaskbarTools.Core.Bluetooth;
using TaskbarTools.Core.Diagnostics;
using TaskbarTools.Core.Settings;

namespace TaskbarTools.App.Widgets.Battery;

/// <summary>
/// Akku eines Bluetooth-Geräts (Kopfhörer, Maus, Tastatur, Controller, …). Beliebig oft hinzufügbar.
/// Ohne festes Gerät ("automatisch") zeigt es den verbundenen Kopfhörer.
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

    public string DisplayName => Device?.Name ?? "Geräte-Akku";

    public double PreferredWidth => 84;

    public bool IsVisible => _isVisible;

    public event EventHandler? VisibilityChanged;

    /// <summary>Wird auf einem Hintergrund-Thread ausgelöst, wenn sich das angezeigte Gerät ändert.</summary>
    public event EventHandler? DeviceChanged;

    public BluetoothBatteryMonitor Monitor => _services.Bluetooth;

    /// <summary>Fest eingestellte Adresse oder null (automatisch).</summary>
    public string? Address => _instance.Get("device");

    /// <summary>Das angezeigte Gerät (oder null, wenn nicht gefunden).</summary>
    public BatteryDevice? Device => Address is { } address ? Monitor.Find(address) : Monitor.ResolveAutomatic();

    public FrameworkElement CreateCompactView() => new DeviceBatteryCompactView(this);

    public FrameworkElement? CreateDetailView() => new DeviceBatteryDetailView(this);

    public IReadOnlyList<WidgetAction> GetActions()
    {
        var actions = new List<WidgetAction>
        {
            WidgetAction.Create("Bluetooth-Einstellungen", "", () => OpenSettings("ms-settings:bluetooth")),
            new("Jetzt aktualisieren", "", () => Task.Run(Monitor.Refresh)),
            WidgetAction.Separator,
            WidgetAction.Create("Automatisch (Kopfhörer)", "", () => SelectDevice(null), isChecked: Address is null),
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
            Log.Warn($"Einstellungen konnten nicht geöffnet werden: {uri}", ex);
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
