using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using TaskbarTools.Core.Diagnostics;
using Windows.Devices.Bluetooth;

namespace TaskbarTools.Core.Bluetooth;

/// <summary>A paired Bluetooth device that reports a battery level.</summary>
public sealed record BatteryDevice
{
    /// <summary>Bluetooth address, 12 uppercase hex characters.</summary>
    public required string Address { get; init; }

    public required string Name { get; init; }

    public bool IsLowEnergy { get; init; }

    public bool IsConnected { get; init; }

    /// <summary>Battery in percent. For a disconnected device, the last known value.</summary>
    public int? BatteryPercent { get; init; }

    public DeviceKind Kind { get; init; }
}

/// <summary>
/// Monitors battery level and connection state of <b>all</b> paired Bluetooth devices that report a battery.
/// <list type="bullet">
/// <item>Classic (headphones via HFP): battery on the "Hands-Free AG" node (BTHENUM\{0000111E-…}), connection on the device node BTHENUM\DEV_&lt;MAC&gt;.</item>
/// <item>BLE (mouse, keyboard, controller, …): both on the node BTHLE\DEV_&lt;MAC&gt;.</item>
/// </list>
/// Connection changes arrive immediately via WinRT events; the battery is additionally polled every 30 s.
/// The device kind (for the icon) comes from the device class or BLE appearance, falling back to the name.
/// </summary>
public sealed partial class BluetoothBatteryMonitor : IDisposable
{
    private const string HandsFreeAudioGatewayUuid = "{0000111E-0000-1000-8000-00805F9B34FB}";
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);

    // After connecting, a device only reports its battery after a few seconds.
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

    /// <summary>Raised on a background thread.</summary>
    public event EventHandler? Changed;

    public BatteryDevice? Find(string address) => Devices.FirstOrDefault(d => d.Address.Equals(address, StringComparison.OrdinalIgnoreCase));

    /// <summary>"Automatic": connected headphones, otherwise any headphones, otherwise a connected device.</summary>
    public BatteryDevice? ResolveAutomatic()
    {
        var devices = Devices;
        return devices.FirstOrDefault(d => d.IsConnected && d.Kind == DeviceKind.Headphones)
               ?? devices.FirstOrDefault(d => d.Kind == DeviceKind.Headphones)
               ?? devices.FirstOrDefault(d => d.IsConnected)
               ?? devices.FirstOrDefault();
    }

    /// <summary>Re-read immediately.</summary>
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
                    Log.Info($"Bluetooth '{device.Name}' ({device.Kind}): {(device.IsConnected ? "connected" : "disconnected")}, battery {device.BatteryPercent?.ToString() ?? "?"} %");
                }
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not read Bluetooth devices", ex);
        }
    }

    private List<BatteryDevice> ReadDevices()
    {
        var result = new List<BatteryDevice>();
        var classicIds = CfgMgr32.GetDeviceIds("BTHENUM");

        // Classic: headphones report the battery via the hands-free profile.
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

        // BLE: battery and connection on the device node.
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

    /// <summary>Determine the device kind and subscribe to connection events (once per device).</summary>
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

            // The device kind is known now – update the list with it.
            Refresh();
        }
        catch (Exception ex)
        {
            // Not a big deal: only regular polling applies then, and the kind comes from the name.
            Log.Warn($"Bluetooth details not available for {device.Name}", ex);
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

    /// <summary>Service nodes end with "…&amp;&lt;MAC&gt;_C00000000".</summary>
    [GeneratedRegex(@"([0-9A-F]{12})_C[0-9A-F]+$", RegexOptions.IgnoreCase)]
    private static partial Regex ServiceNodeAddressRegex();

    /// <summary>Device nodes: "BTHLE\DEV_&lt;MAC&gt;\…" or "BTHENUM\DEV_&lt;MAC&gt;\…".</summary>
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
