using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using TaskbarTools.Core.Diagnostics;
using Windows.Devices.Bluetooth;

namespace TaskbarTools.Core.Bluetooth;

/// <summary>Ein gekoppeltes Bluetooth-Gerät, das einen Akkustand meldet.</summary>
public sealed record BatteryDevice
{
    /// <summary>Bluetooth-Adresse, 12 Hex-Zeichen in Großbuchstaben.</summary>
    public required string Address { get; init; }

    public required string Name { get; init; }

    public bool IsLowEnergy { get; init; }

    public bool IsConnected { get; init; }

    /// <summary>Akku in Prozent. Bei getrenntem Gerät der zuletzt bekannte Wert.</summary>
    public int? BatteryPercent { get; init; }

    public DeviceKind Kind { get; init; }
}

/// <summary>
/// Überwacht Akkustand und Verbindung <b>aller</b> gekoppelten Bluetooth-Geräte, die einen Akku melden.
/// <list type="bullet">
/// <item>Classic (Kopfhörer per HFP): Akku am "Hands-Free AG"-Knoten (BTHENUM\{0000111E-…}), Verbindung am Geräteknoten BTHENUM\DEV_&lt;MAC&gt;.</item>
/// <item>BLE (Maus, Tastatur, Controller, …): beides am Knoten BTHLE\DEV_&lt;MAC&gt;.</item>
/// </list>
/// Verbindungswechsel kommen sofort über WinRT-Events, der Akku wird zusätzlich alle 30 s gelesen.
/// Die Geräteart (für das Symbol) kommt aus Geräteklasse bzw. BLE-Appearance, notfalls aus dem Namen.
/// </summary>
public sealed partial class BluetoothBatteryMonitor : IDisposable
{
    private const string HandsFreeAudioGatewayUuid = "{0000111E-0000-1000-8000-00805F9B34FB}";
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);

    // Nach dem Verbinden meldet ein Gerät seinen Akku erst nach ein paar Sekunden.
    private static readonly TimeSpan[] RefreshAfterConnect = [TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)];

    private readonly Lock _lock = new();
    private readonly Timer _pollTimer;
    private readonly ConcurrentDictionary<string, DeviceKind> _kinds = new();
    private readonly ConcurrentDictionary<string, IDisposable> _watchers = new();
    private bool _disposed;

    public BluetoothBatteryMonitor()
    {
        _pollTimer = new Timer(_ => Refresh(), null, TimeSpan.Zero, PollInterval);
    }

    public IReadOnlyList<BatteryDevice> Devices { get; private set; } = [];

    /// <summary>Wird auf einem Hintergrund-Thread ausgelöst.</summary>
    public event EventHandler? Changed;

    public BatteryDevice? Find(string address) => Devices.FirstOrDefault(d => d.Address.Equals(address, StringComparison.OrdinalIgnoreCase));

    /// <summary>"Automatisch": verbundener Kopfhörer, sonst irgendein Kopfhörer, sonst ein verbundenes Gerät.</summary>
    public BatteryDevice? ResolveAutomatic()
    {
        var devices = Devices;
        return devices.FirstOrDefault(d => d.IsConnected && d.Kind == DeviceKind.Headphones)
               ?? devices.FirstOrDefault(d => d.Kind == DeviceKind.Headphones)
               ?? devices.FirstOrDefault(d => d.IsConnected)
               ?? devices.FirstOrDefault();
    }

    /// <summary>Sofort neu lesen.</summary>
    public void Refresh()
    {
        if (_disposed) return;
        try
        {
            IReadOnlyList<BatteryDevice> oldDevices, newDevices;
            lock (_lock)
            {
                newDevices = ReadDevices();
                oldDevices = Devices;
                Devices = newDevices;
            }

            foreach (var device in newDevices.Where(d => !_watchers.ContainsKey(d.Address))) _ = WatchAsync(device);

            if (newDevices.SequenceEqual(oldDevices)) return;
            foreach (var device in newDevices)
            {
                var old = oldDevices.FirstOrDefault(d => d.Address == device.Address);
                if (old is null || old.IsConnected != device.IsConnected)
                {
                    Log.Info($"Bluetooth '{device.Name}' ({device.Kind}): {(device.IsConnected ? "verbunden" : "getrennt")}, Akku {device.BatteryPercent?.ToString() ?? "?"} %");
                }
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            Log.Warn("Bluetooth-Geräte konnten nicht gelesen werden", ex);
        }
    }

    private List<BatteryDevice> ReadDevices()
    {
        var result = new List<BatteryDevice>();
        var classicIds = CfgMgr32.GetDeviceIds("BTHENUM");

        // Classic: Kopfhörer melden den Akku über das Freisprechprofil.
        foreach (var id in classicIds)
        {
            if (!id.Contains(HandsFreeAudioGatewayUuid, StringComparison.OrdinalIgnoreCase)) continue;
            var match = ServiceNodeAddressRegex().Match(id);
            if (!match.Success || !CfgMgr32.TryLocate(id, out var hfpNode) || CfgMgr32.GetByte(hfpNode, CfgMgr32.BatteryLevel) is not { } battery) continue;

            var address = match.Groups[1].Value.ToUpperInvariant();
            var deviceId = FindDeviceNodeId(classicIds, "BTHENUM", address);
            var connected = false;
            string? name = null;
            if (deviceId is not null && CfgMgr32.TryLocate(deviceId, out var deviceNode))
            {
                connected = CfgMgr32.GetBool(deviceNode, CfgMgr32.IsConnected) ?? false;
                name = CfgMgr32.GetString(deviceNode, CfgMgr32.FriendlyName);
            }

            result.Add(CreateDevice(address, name ?? address, isLowEnergy: false, connected, battery));
        }

        // BLE: Akku und Verbindung am Geräteknoten.
        foreach (var id in CfgMgr32.GetDeviceIds("BTHLE"))
        {
            var match = DeviceNodeAddressRegex().Match(id);
            if (!match.Success || !CfgMgr32.TryLocate(id, out var node) || CfgMgr32.GetByte(node, CfgMgr32.BatteryLevel) is not { } battery) continue;

            var address = match.Groups[1].Value.ToUpperInvariant();
            if (result.Any(d => d.Address == address)) continue;
            var connected = CfgMgr32.GetBool(node, CfgMgr32.IsConnected) ?? false;
            var name = CfgMgr32.GetString(node, CfgMgr32.FriendlyName) ?? address;
            result.Add(CreateDevice(address, name, isLowEnergy: true, connected, battery));
        }

        return result;
    }

    private BatteryDevice CreateDevice(string address, string name, bool isLowEnergy, bool connected, byte battery) => new()
    {
        Address = address,
        Name = name,
        IsLowEnergy = isLowEnergy,
        IsConnected = connected,
        BatteryPercent = battery <= 100 ? battery : null,
        Kind = _kinds.TryGetValue(address, out var kind) ? kind : DeviceKindClassifier.FromName(name),
    };

    /// <summary>Geräteart bestimmen und Verbindungs-Events abonnieren (einmal pro Gerät).</summary>
    private async Task WatchAsync(BatteryDevice device)
    {
        if (!_watchers.TryAdd(device.Address, NullDisposable.Instance)) return;
        try
        {
            var address = Convert.ToUInt64(device.Address, 16);
            if (device.IsLowEnergy)
            {
                var le = await BluetoothLEDevice.FromBluetoothAddressAsync(address);
                if (le is null) return;
                _kinds[device.Address] = DeviceKindClassifier.Combine(DeviceKindClassifier.FromAppearance(le.Appearance.RawValue), device.Name);
                le.ConnectionStatusChanged += (_, _) => OnConnectionChanged();
                _watchers[device.Address] = le;
            }
            else
            {
                var classic = await BluetoothDevice.FromBluetoothAddressAsync(address);
                if (classic is null) return;
                _kinds[device.Address] = DeviceKindClassifier.Combine(DeviceKindClassifier.FromClassOfDevice(classic.ClassOfDevice.RawValue), device.Name);
                classic.ConnectionStatusChanged += (_, _) => OnConnectionChanged();
                _watchers[device.Address] = classic;
            }

            // Geräteart ist jetzt bekannt – Liste damit aktualisieren.
            Refresh();
        }
        catch (Exception ex)
        {
            // Kein Beinbruch: Dann greift nur das regelmäßige Abfragen, und die Art kommt aus dem Namen.
            Log.Warn($"Bluetooth-Details für {device.Name} nicht verfügbar", ex);
        }
    }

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
        foreach (var watcher in _watchers.Values) watcher.Dispose();
        _watchers.Clear();
    }

    private sealed class NullDisposable : IDisposable
    {
        public static readonly NullDisposable Instance = new();

        public void Dispose() { }
    }
}
