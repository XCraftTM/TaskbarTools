using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using TaskbarTools.Core.Adb;
using TaskbarTools.Core.Diagnostics;
using TaskbarTools.Core.Settings;

namespace TaskbarTools.Core.Quest;

public enum WirelessAdbStatus
{
    /// <summary>Nothing has happened yet.</summary>
    Idle,

    /// <summary>tcpip/connect in progress.</summary>
    Working,

    /// <summary>Connected via Wi-Fi.</summary>
    Ready,

    /// <summary>Last attempt failed (see status message).</summary>
    Failed,
}

/// <summary>Snapshot of the Quest.</summary>
public sealed record QuestState
{
    public static QuestState None { get; } = new();

    /// <summary>Reachable via USB or Wi-Fi and authorized.</summary>
    public bool IsConnected => ViaUsb || ViaWireless;

    public bool ViaUsb { get; init; }

    public bool ViaWireless { get; init; }

    public string Model { get; init; } = "Quest";

    public string? HardwareSerial { get; init; }

    public string? IpAddress { get; init; }

    /// <summary>Plugged in via USB, but USB debugging has not been allowed in the headset yet.</summary>
    public bool IsUnauthorized { get; init; }

    public WirelessAdbStatus Wireless { get; init; }

    /// <summary>Short hint for the UI, e.g. "You can unplug the cable".</summary>
    public string StatusMessage { get; init; } = string.Empty;

    public ChargeEstimate? Battery { get; init; }

    public double? TemperatureCelsius { get; init; }

    public DateTimeOffset? UpdatedAt { get; init; }
}

/// <summary>
/// Monitors the Quest over ADB: battery/time to full, USB/Wi-Fi connection and automatic wireless ADB.
/// <list type="number">
/// <item>Quest detected via USB → read Wi-Fi IP → <c>tcpip 5555</c> → <c>connect ip:5555</c> → "You can unplug the cable".</item>
/// <item>Wi-Fi connection lost (standby) → <c>connect</c> again with backoff.</item>
/// <item>After the Quest restarts, tcpip is off ("connection refused") → hint to plug in via USB once.</item>
/// </list>
/// </summary>
public sealed partial class QuestService : IDisposable
{
    public const int WirelessPort = 5555;
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ReconnectBaseDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ReconnectMaxDelay = TimeSpan.FromMinutes(5);

    private readonly AdbClient _adb;
    private readonly SettingsStore _settings;
    private readonly QuestChargeEstimator _estimator = new();
    private readonly ConcurrentDictionary<string, DeviceIdentity> _identities = new();
    private readonly SemaphoreSlim _devicesGate = new(1, 1);
    private readonly SemaphoreSlim _pollGate = new(1, 1);
    private readonly Lock _sync = new();
    private readonly Timer _timer;
    private volatile bool _disposed;

    // State (guarded by _sync)
    private string? _usbSerial;
    private string? _wirelessSerial;
    private string? _hardwareSerial;
    private string _model = "Quest";
    private bool _unauthorized;
    private bool _setupDoneForCurrentUsb;
    private bool _manualDisconnect;
    private WirelessAdbStatus _wireless;
    private string _statusMessage = string.Empty;
    private ChargeEstimate? _battery;
    private double? _temperature;
    private DateTimeOffset? _updatedAt;
    private DateTimeOffset _nextReconnectAt;
    private int _reconnectFailures;
    private int _setupRunning;

    public QuestService(AdbClient adb, SettingsStore settings)
    {
        _adb = adb;
        _settings = settings;
        _adb.DevicesChanged += OnDevicesChanged;
        _timer = new Timer(_ => _ = TickAsync(), null, PollInterval, PollInterval);
    }

    public QuestState State { get; private set; } = QuestState.None;

    /// <summary>The adb.exe in use (e.g. for scrcpy).</summary>
    public string AdbPath => _adb.AdbPath;

    /// <summary>Raised on a background thread.</summary>
    public event EventHandler? StateChanged;

    /// <summary>Wireless ADB is set up; the argument is the IP. Used for the "You can unplug the cable" notification.</summary>
    public event EventHandler<string>? WirelessReady;

    public void Start() => _ = ProcessDevicesAsync(_adb.Devices);

    /// <summary>Manual (menu): set up wireless ADB over the USB connection.</summary>
    public Task EnableWirelessAsync()
    {
        string? usb;
        lock (_sync)
        {
            usb = _usbSerial;
            _manualDisconnect = false;
        }
        return usb is null ? Task.CompletedTask : SetupWirelessAsync(usb);
    }

    /// <summary>Manual (menu): disconnect Wi-Fi; don't reconnect automatically until the next USB plug-in.</summary>
    public async Task DisconnectWirelessAsync()
    {
        string? target;
        lock (_sync)
        {
            _manualDisconnect = true;
            target = _wirelessSerial ?? (_settings.Current.QuestLastIp is { } ip ? $"{ip}:{WirelessPort}" : null);
        }
        if (target is null) return;
        await _adb.RunAsync(TimeSpan.FromSeconds(5), "disconnect", target);
        SetStatus(WirelessAdbStatus.Idle, "Wi-Fi disconnected");
    }

    /// <summary>Serial to use for commands (USB preferred), null if not connected.</summary>
    public string? ActiveSerial
    {
        get
        {
            lock (_sync) return _usbSerial ?? _wirelessSerial;
        }
    }

    private void OnDevicesChanged(object? sender, IReadOnlyList<AdbDevice> devices) => _ = ProcessDevicesAsync(devices);

    private async Task ProcessDevicesAsync(IReadOnlyList<AdbDevice> devices)
    {
        if (_disposed) return;
        string? setupOn = null;
        bool pollNow;

        await _devicesGate.WaitAsync();
        try
        {
            // Query identity (serial, model) once per adb connection.
            foreach (var serial in _identities.Keys.Where(k => !devices.Any(d => d.Serial == k && d.IsReady)).ToList()) _identities.TryRemove(serial, out _);
            foreach (var device in devices.Where(d => d.IsReady && !_identities.ContainsKey(d.Serial)))
            {
                if (await IdentifyAsync(device.Serial) is { } identity) _identities[device.Serial] = identity;
            }

            var quests = devices
                .Where(d => d.IsReady && _identities.TryGetValue(d.Serial, out var id) && id.IsQuest)
                .Select(d => (Device: d, Identity: _identities[d.Serial]))
                .ToList();

            var knownSerial = _settings.Current.QuestSerial;
            var hardwareSerial = quests.Select(q => q.Identity.HardwareSerial).FirstOrDefault(s => s == knownSerial)
                                 ?? quests.Select(q => q.Identity.HardwareSerial).FirstOrDefault();
            var usb = quests.FirstOrDefault(q => q.Identity.HardwareSerial == hardwareSerial && !q.Device.IsWireless).Device?.Serial;
            var wireless = quests.FirstOrDefault(q => q.Identity.HardwareSerial == hardwareSerial && q.Device.IsWireless).Device?.Serial;
            var model = quests.FirstOrDefault(q => q.Identity.HardwareSerial == hardwareSerial).Identity?.Model;

            lock (_sync)
            {
                var wasConnected = _usbSerial is not null || _wirelessSerial is not null;
                var hadUsb = _usbSerial is not null;

                _usbSerial = usb;
                _wirelessSerial = wireless;
                if (hardwareSerial is not null) _hardwareSerial = hardwareSerial;
                if (model is not null) _model = model;
                _unauthorized = hardwareSerial is null && devices.Any(d => d.IsUnauthorized && !d.IsWireless && (knownSerial is null || d.Serial == knownSerial));

                if (usb is null) _setupDoneForCurrentUsb = false;
                else if (!hadUsb && _setupRunning == 0) _manualDisconnect = false; // plugging in again cancels a manual disconnect

                if (wireless is not null)
                {
                    _wireless = WirelessAdbStatus.Ready;
                    _reconnectFailures = 0;
                    if (_statusMessage.StartsWith("Restart", StringComparison.Ordinal) || _statusMessage.StartsWith("Unreachable", StringComparison.Ordinal)) _statusMessage = string.Empty;
                }
                else if (_wireless == WirelessAdbStatus.Ready && _setupRunning == 0)
                {
                    _wireless = WirelessAdbStatus.Idle;
                }

                var isConnected = usb is not null || wireless is not null;
                if (!isConnected && wasConnected)
                {
                    _estimator.Reset();
                    _battery = null;
                    _nextReconnectAt = DateTimeOffset.Now + ReconnectBaseDelay;
                    Log.Info("Quest disconnected.");
                }
                else if (isConnected && !wasConnected)
                {
                    Log.Info($"Quest connected ({(usb is not null ? "USB" : "Wi-Fi")}).");
                }

                if (usb is not null && wireless is null && _settings.Current.AutoWirelessAdb && !_setupDoneForCurrentUsb && !_manualDisconnect && _setupRunning == 0)
                {
                    setupOn = usb;
                }

                pollNow = isConnected && _battery is null;
            }

            if (hardwareSerial is not null && hardwareSerial != knownSerial) _settings.Update(s => s.QuestSerial = hardwareSerial);
            if (wireless is not null && wireless.Split(':')[0] is var ip && ip != _settings.Current.QuestLastIp) _settings.Update(s => s.QuestLastIp = ip);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not process the ADB device list", ex);
            pollNow = false;
        }
        finally
        {
            _devicesGate.Release();
        }

        Publish();
        if (setupOn is not null) _ = SetupWirelessAsync(setupOn);
        if (pollNow) _ = PollBatteryAsync();
    }

    private async Task<DeviceIdentity?> IdentifyAsync(string serial)
    {
        var result = await _adb.ShellAsync(serial, "getprop ro.serialno; getprop ro.product.model; getprop ro.product.manufacturer");
        if (!result.Success) return null;
        var lines = result.Output.Split('\n', StringSplitOptions.TrimEntries);
        if (lines.Length < 3) return null;
        return new DeviceIdentity(lines[0], lines[1], lines[2]);
    }

    private async Task TickAsync()
    {
        if (_disposed) return;
        bool connected, reconnect;
        lock (_sync)
        {
            connected = _usbSerial is not null || _wirelessSerial is not null;
            reconnect = !connected && !_manualDisconnect && _setupRunning == 0
                        && _settings.Current.QuestLastIp is not null && _settings.Current.QuestSerial is not null
                        && DateTimeOffset.Now >= _nextReconnectAt;
        }

        if (connected) await PollBatteryAsync();
        else if (reconnect) await TryReconnectAsync();
    }

    private async Task PollBatteryAsync()
    {
        if (!await _pollGate.WaitAsync(0)) return; // already running
        try
        {
            var serial = ActiveSerial;
            if (serial is null) return;

            var result = await _adb.ShellAsync(serial, "dumpsys battery");
            if (!result.Success || BatteryReading.Parse(result.Output) is not { } reading) return;

            lock (_sync)
            {
                _battery = _estimator.Update(reading, DateTimeOffset.Now);
                _temperature = reading.TemperatureCelsius;
                _updatedAt = DateTimeOffset.Now;
            }
            Publish();
        }
        catch (Exception ex)
        {
            Log.Warn("Could not read the Quest battery", ex);
        }
        finally
        {
            _pollGate.Release();
        }
    }

    private async Task TryReconnectAsync()
    {
        var ip = _settings.Current.QuestLastIp;
        if (ip is null) return;
        var target = $"{ip}:{WirelessPort}";

        // A stale "offline" entry in the list blocks a new connect.
        if (_adb.Devices.Any(d => d.Serial == target && !d.IsReady)) await _adb.RunAsync(TimeSpan.FromSeconds(5), "disconnect", target);

        var result = await _adb.RunAsync(TimeSpan.FromSeconds(8), "connect", target);
        if (IsConnectSuccess(result))
        {
            Log.Info($"Quest reconnected via Wi-Fi ({target}).");
            lock (_sync) _reconnectFailures = 0;
            return;
        }

        var refused = result.AllText.Contains("10061", StringComparison.Ordinal) || result.AllText.Contains("refused", StringComparison.OrdinalIgnoreCase);
        lock (_sync)
        {
            _reconnectFailures++;
            var delay = TimeSpan.FromTicks(Math.Min(ReconnectMaxDelay.Ticks, ReconnectBaseDelay.Ticks * (1L << Math.Min(_reconnectFailures - 1, 4))));
            _nextReconnectAt = DateTimeOffset.Now + delay;
            _statusMessage = refused ? "Restart detected – plug in via USB once" : "Unreachable (standby or off)";
        }
        Publish();
    }

    private async Task SetupWirelessAsync(string usbSerial)
    {
        if (Interlocked.Exchange(ref _setupRunning, 1) == 1) return;
        try
        {
            SetStatus(WirelessAdbStatus.Working, "Setting up wireless ADB …");

            var ip = await GetWifiIpAsync(usbSerial);
            if (ip is null)
            {
                Fail("Quest is not connected to Wi-Fi");
                return;
            }
            if (ip != _settings.Current.QuestLastIp) _settings.Update(s => s.QuestLastIp = ip);
            var target = $"{ip}:{WirelessPort}";

            // If adbd is already in TCP mode (e.g. from earlier), a connect is enough – no adbd restart needed.
            if (!IsConnectSuccess(await _adb.RunAsync(TimeSpan.FromSeconds(5), "connect", target)))
            {
                var tcpip = await _adb.RunOnAsync(usbSerial, TimeSpan.FromSeconds(15), "tcpip", WirelessPort.ToString());
                if (!tcpip.Success)
                {
                    Fail($"tcpip failed: {tcpip.AllText}");
                    return;
                }

                // adbd restarts; USB drops out briefly.
                await Task.Delay(TimeSpan.FromSeconds(2));
                var connected = false;
                for (var attempt = 0; attempt < 6 && !connected; attempt++)
                {
                    connected = IsConnectSuccess(await _adb.RunAsync(TimeSpan.FromSeconds(5), "connect", target));
                    if (!connected) await Task.Delay(TimeSpan.FromSeconds(1.5));
                }
                if (!connected)
                {
                    Fail("Wi-Fi connection failed");
                    return;
                }
            }

            lock (_sync)
            {
                _setupDoneForCurrentUsb = true;
                _reconnectFailures = 0;
            }
            Log.Info($"Wireless ADB active: {target}");
            SetStatus(WirelessAdbStatus.Ready, "You can unplug the cable");
            WirelessReady?.Invoke(this, ip);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not set up wireless ADB", ex);
            Fail("Failed to set up wireless ADB");
        }
        finally
        {
            Interlocked.Exchange(ref _setupRunning, 0);
        }

        void Fail(string message)
        {
            lock (_sync) _setupDoneForCurrentUsb = true; // don't retry in a loop; can be retried manually from the menu
            Log.Warn($"Wireless ADB: {message}");
            SetStatus(WirelessAdbStatus.Failed, message);
        }
    }

    private async Task<string?> GetWifiIpAsync(string serial)
    {
        var route = await _adb.ShellAsync(serial, "ip route");
        foreach (var line in route.Output.Split('\n'))
        {
            if (!line.Contains("wlan", StringComparison.Ordinal)) continue;
            var match = SrcAddressRegex().Match(line);
            if (match.Success) return match.Groups[1].Value;
        }

        var addr = await _adb.ShellAsync(serial, "ip -f inet addr show wlan0");
        var inet = InetAddressRegex().Match(addr.Output);
        return inet.Success ? inet.Groups[1].Value : null;
    }

    private static bool IsConnectSuccess(AdbResult result)
    {
        var text = result.AllText.ToLowerInvariant();
        return !result.TimedOut && text.Contains("connected to") && !text.Contains("failed") && !text.Contains("cannot") && !text.Contains("unable");
    }

    private void SetStatus(WirelessAdbStatus status, string message)
    {
        lock (_sync)
        {
            _wireless = status;
            _statusMessage = message;
        }
        Publish();
    }

    private void Publish()
    {
        QuestState state;
        lock (_sync)
        {
            state = new QuestState
            {
                ViaUsb = _usbSerial is not null,
                ViaWireless = _wirelessSerial is not null,
                Model = _model,
                HardwareSerial = _hardwareSerial,
                IpAddress = _wirelessSerial?.Split(':')[0] ?? _settings.Current.QuestLastIp,
                IsUnauthorized = _unauthorized,
                Wireless = _wireless,
                StatusMessage = _statusMessage,
                Battery = _battery,
                TemperatureCelsius = _temperature,
                UpdatedAt = _updatedAt,
            };
            if (state == State) return;
            State = state;
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    [GeneratedRegex(@"\bsrc\s+(\d{1,3}(?:\.\d{1,3}){3})")]
    private static partial Regex SrcAddressRegex();

    [GeneratedRegex(@"\binet\s+(\d{1,3}(?:\.\d{1,3}){3})/")]
    private static partial Regex InetAddressRegex();

    public void Dispose()
    {
        _disposed = true;
        _adb.DevicesChanged -= OnDevicesChanged;
        _timer.Dispose();
    }

    private sealed record DeviceIdentity(string HardwareSerial, string Model, string Manufacturer)
    {
        public bool IsQuest => Manufacturer.Equals("Oculus", StringComparison.OrdinalIgnoreCase)
                               || Manufacturer.Equals("Meta", StringComparison.OrdinalIgnoreCase)
                               || Model.Contains("Quest", StringComparison.OrdinalIgnoreCase);
    }
}
