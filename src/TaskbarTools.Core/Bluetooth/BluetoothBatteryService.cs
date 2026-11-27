using System.Text.RegularExpressions;
using TaskbarTools.Core.Diagnostics;
using Windows.Devices.Bluetooth;

namespace TaskbarTools.Core.Bluetooth;

/// <summary>Ein gekoppeltes Bluetooth-Gerät, das einen Akkustand meldet.</summary>
public sealed record BluetoothBatteryDevice(string Address, string Name, bool IsLowEnergy);

/// <summary>Zustand des überwachten Geräts.</summary>
public sealed record HeadsetState
{
    public static HeadsetState None { get; } = new();

    /// <summary>Ob überhaupt ein passendes Gerät gefunden/ausgewählt ist.</summary>
    public bool HasDevice { get; init; }

    public string Address { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public bool IsConnected { get; init; }

    public bool IsLowEnergy { get; init; }

    /// <summary>Akku in Prozent. Bei getrenntem Gerät der zuletzt bekannte Wert.</summary>
    public int? BatteryPercent { get; init; }
}

/// <summary>
/// Überwacht Akkustand und Verbindung eines Bluetooth-Kopfhörers.
/// <list type="bullet">
/// <item>Classic (HFP): Akku am "Hands-Free AG"-Knoten (BTHENUM\{0000111E-…}), Verbindung am Geräteknoten BTHENUM\DEV_&lt;MAC&gt;.</item>
/// <item>BLE: beides am Knoten BTHLE\DEV_&lt;MAC&gt;.</item>
/// </list>
/// Verbindungswechsel kommen sofort über WinRT-Events, der Akku wird zusätzlich regelmäßig gelesen.
/// </summary>
public sealed partial class BluetoothBatteryService : IDisposable
{
    private const string HandsFreeAudioGatewayUuid = "{0000111E-0000-1000-8000-00805F9B34FB}";
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);

    // Nach dem Verbinden meldet der Kopfhörer seinen Akku erst nach ein paar Sekunden.
    private static readonly TimeSpan[] RefreshAfterConnect = [TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)];

    private readonly Lock _lock = new();
    private readonly Timer _pollTimer;
    private string? _preferredAddress;
    private string? _watchedAddress;
    private BluetoothDevice? _classicDevice;
    private BluetoothLEDevice? _leDevice;
    private bool _disposed;

    public BluetoothBatteryService(string? preferredAddress)
    {
        _preferredAddress = NormalizeAddress(preferredAddress);
        _pollTimer = new Timer(_ => Refresh(), null, TimeSpan.Zero, PollInterval);
    }

    public HeadsetState State { get; private set; } = HeadsetState.None;

    /// <summary>Wird auf einem Hintergrund-Thread ausgelöst.</summary>
    public event EventHandler? StateChanged;

    /// <summary>Gewähltes Gerät (null = automatisch: verbundenes Gerät mit Akku bevorzugt).</summary>
    public string? PreferredAddress
    {
        get => _preferredAddress;
        set
        {
            _preferredAddress = NormalizeAddress(value);
            Refresh();
        }
    }

    /// <summary>Alle gekoppelten Geräte, die einen Akkustand melden (Kopfhörer per HFP und BLE-Geräte).</summary>
    public static IReadOnlyList<BluetoothBatteryDevice> FindBatteryDevices()
    {
        var result = new List<BluetoothBatteryDevice>();
        var classicIds = CfgMgr32.GetDeviceIds("BTHENUM");

        foreach (var id in classicIds)
        {
            if (!id.Contains(HandsFreeAudioGatewayUuid, StringComparison.OrdinalIgnoreCase)) continue;
            var match = ServiceNodeAddressRegex().Match(id);
            if (!match.Success || !CfgMgr32.TryLocate(id, out var node) || CfgMgr32.GetByte(node, CfgMgr32.BatteryLevel) is null) continue;

            var address = match.Groups[1].Value.ToUpperInvariant();
            var name = ReadDeviceName(FindDeviceNodeId(classicIds, "BTHENUM", address)) ?? address;
            result.Add(new BluetoothBatteryDevice(address, name, IsLowEnergy: false));
        }

        foreach (var id in CfgMgr32.GetDeviceIds("BTHLE"))
        {
            var match = DeviceNodeAddressRegex().Match(id);
            if (!match.Success || !CfgMgr32.TryLocate(id, out var node) || CfgMgr32.GetByte(node, CfgMgr32.BatteryLevel) is null) continue;

            var address = match.Groups[1].Value.ToUpperInvariant();
            if (result.Any(d => d.Address == address)) continue;
            result.Add(new BluetoothBatteryDevice(address, ReadDeviceName(id) ?? address, IsLowEnergy: true));
        }

        return result;
    }

    /// <summary>Sofort neu lesen (z. B. nach Geräteauswahl).</summary>
    public void Refresh()
    {
        if (_disposed) return;
        try
        {
            HeadsetState newState;
            HeadsetState oldState;
            BluetoothBatteryDevice? device;
            lock (_lock)
            {
                var devices = FindBatteryDevices();
                device = SelectDevice(devices);
                newState = device is null ? HeadsetState.None : ReadState(device);
                oldState = State;
                State = newState;
            }

            if (device?.Address != _watchedAddress) _ = WatchConnectionAsync(device);

            if (newState == oldState) return;
            if (oldState.IsConnected != newState.IsConnected || oldState.Address != newState.Address)
            {
                Log.Info($"Kopfhörer '{newState.Name}': {(newState.IsConnected ? "verbunden" : "getrennt")}, Akku {newState.BatteryPercent?.ToString() ?? "?"} %");
            }
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            Log.Warn("Bluetooth-Status konnte nicht gelesen werden", ex);
        }
    }

    private BluetoothBatteryDevice? SelectDevice(IReadOnlyList<BluetoothBatteryDevice> devices)
    {
        if (_preferredAddress is not null) return devices.FirstOrDefault(d => d.Address == _preferredAddress);

        // Automatisch: zuerst ein verbundener Kopfhörer, dann irgendein Kopfhörer, dann BLE.
        var ordered = devices.OrderBy(d => d.IsLowEnergy).ToList();
        return ordered.FirstOrDefault(d => ReadState(d).IsConnected && !d.IsLowEnergy) ?? ordered.FirstOrDefault(d => !d.IsLowEnergy);
    }

    private static HeadsetState ReadState(BluetoothBatteryDevice device)
    {
        int? battery = null;
        bool connected = false;

        if (device.IsLowEnergy)
        {
            var id = FindDeviceNodeId(CfgMgr32.GetDeviceIds("BTHLE"), "BTHLE", device.Address);
            if (id is not null && CfgMgr32.TryLocate(id, out var node))
            {
                battery = CfgMgr32.GetByte(node, CfgMgr32.BatteryLevel);
                connected = CfgMgr32.GetBool(node, CfgMgr32.IsConnected) ?? false;
            }
        }
        else
        {
            var ids = CfgMgr32.GetDeviceIds("BTHENUM");
            var hfpId = ids.FirstOrDefault(id => id.Contains(HandsFreeAudioGatewayUuid, StringComparison.OrdinalIgnoreCase)
                                                 && id.Contains(device.Address, StringComparison.OrdinalIgnoreCase));
            if (hfpId is not null && CfgMgr32.TryLocate(hfpId, out var hfpNode)) battery = CfgMgr32.GetByte(hfpNode, CfgMgr32.BatteryLevel);

            var deviceId = FindDeviceNodeId(ids, "BTHENUM", device.Address);
            if (deviceId is not null && CfgMgr32.TryLocate(deviceId, out var deviceNode)) connected = CfgMgr32.GetBool(deviceNode, CfgMgr32.IsConnected) ?? false;
        }

        return new HeadsetState
        {
            HasDevice = true,
            Address = device.Address,
            Name = device.Name,
            IsConnected = connected,
            IsLowEnergy = device.IsLowEnergy,
            BatteryPercent = battery is >= 0 and <= 100 ? battery : null,
        };
    }

    private async Task WatchConnectionAsync(BluetoothBatteryDevice? device)
    {
        lock (_lock)
        {
            if (device?.Address == _watchedAddress) return;
            _watchedAddress = device?.Address;
            if (_classicDevice is not null) _classicDevice.ConnectionStatusChanged -= OnClassicConnectionStatusChanged;
            if (_leDevice is not null) _leDevice.ConnectionStatusChanged -= OnLeConnectionStatusChanged;
            _classicDevice?.Dispose();
            _leDevice?.Dispose();
            _classicDevice = null;
            _leDevice = null;
        }

        if (device is null) return;

        try
        {
            var address = Convert.ToUInt64(device.Address, 16);
            if (device.IsLowEnergy)
            {
                var le = await BluetoothLEDevice.FromBluetoothAddressAsync(address);
                if (le is null) return;
                lock (_lock) _leDevice = le;
                le.ConnectionStatusChanged += OnLeConnectionStatusChanged;
            }
            else
            {
                var classic = await BluetoothDevice.FromBluetoothAddressAsync(address);
                if (classic is null) return;
                lock (_lock) _classicDevice = classic;
                classic.ConnectionStatusChanged += OnClassicConnectionStatusChanged;
            }
        }
        catch (Exception ex)
        {
            // Kein Beinbruch: Dann greift nur das regelmäßige Abfragen.
            Log.Warn($"Verbindungs-Events für {device.Name} nicht verfügbar", ex);
        }
    }

    private void OnClassicConnectionStatusChanged(BluetoothDevice sender, object args) => OnConnectionChanged();

    private void OnLeConnectionStatusChanged(BluetoothLEDevice sender, object args) => OnConnectionChanged();

    private void OnConnectionChanged()
    {
        Refresh();
        foreach (var delay in RefreshAfterConnect)
        {
            _ = Task.Delay(delay).ContinueWith(_ => Refresh(), TaskScheduler.Default);
        }
    }

    private static string? FindDeviceNodeId(IReadOnlyList<string> ids, string enumerator, string address) =>
        ids.FirstOrDefault(id => id.StartsWith($@"{enumerator}\DEV_{address}\", StringComparison.OrdinalIgnoreCase));

    private static string? ReadDeviceName(string? instanceId) =>
        instanceId is not null && CfgMgr32.TryLocate(instanceId, out var node) ? CfgMgr32.GetString(node, CfgMgr32.FriendlyName) : null;

    private static string? NormalizeAddress(string? address) =>
        string.IsNullOrWhiteSpace(address) ? null : address.Replace(":", string.Empty).Replace("-", string.Empty).Trim().ToUpperInvariant();

    /// <summary>Dienst-Knoten enden auf "…&amp;&lt;MAC&gt;_C00000000".</summary>
    [GeneratedRegex(@"([0-9A-F]{12})_C[0-9A-F]+$", RegexOptions.IgnoreCase)]
    private static partial Regex ServiceNodeAddressRegex();

    /// <summary>Geräteknoten: "BTHLE\DEV_&lt;MAC&gt;\…" bzw. "BTHENUM\DEV_&lt;MAC&gt;\…".</summary>
    [GeneratedRegex(@"\\DEV_([0-9A-F]{12})\\", RegexOptions.IgnoreCase)]
    private static partial Regex DeviceNodeAddressRegex();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _pollTimer.Dispose();
        lock (_lock)
        {
            if (_classicDevice is not null) _classicDevice.ConnectionStatusChanged -= OnClassicConnectionStatusChanged;
            if (_leDevice is not null) _leDevice.ConnectionStatusChanged -= OnLeConnectionStatusChanged;
            _classicDevice?.Dispose();
            _leDevice?.Dispose();
        }
    }
}
