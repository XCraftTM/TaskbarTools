using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using TaskbarTools.Core.Adb;
using TaskbarTools.Core.Diagnostics;
using TaskbarTools.Core.Settings;

namespace TaskbarTools.Core.Quest;

public enum WirelessAdbStatus
{
    /// <summary>Noch nichts passiert.</summary>
    Idle,

    /// <summary>tcpip/connect läuft gerade.</summary>
    Working,

    /// <summary>Per WLAN verbunden.</summary>
    Ready,

    /// <summary>Letzter Versuch fehlgeschlagen (siehe Statusmeldung).</summary>
    Failed,
}

/// <summary>Momentaufnahme der Quest.</summary>
public sealed record QuestState
{
    public static QuestState None { get; } = new();

    /// <summary>Per USB oder WLAN erreichbar und autorisiert.</summary>
    public bool IsConnected => ViaUsb || ViaWireless;

    public bool ViaUsb { get; init; }

    public bool ViaWireless { get; init; }

    public string Model { get; init; } = "Quest";

    public string? HardwareSerial { get; init; }

    public string? IpAddress { get; init; }

    /// <summary>Per USB angesteckt, aber USB-Debugging in der Brille noch nicht erlaubt.</summary>
    public bool IsUnauthorized { get; init; }

    public WirelessAdbStatus Wireless { get; init; }

    /// <summary>Kurzer Hinweis für die UI, z. B. "Kabel kann ab".</summary>
    public string StatusMessage { get; init; } = string.Empty;

    public ChargeEstimate? Battery { get; init; }

    public double? TemperatureCelsius { get; init; }

    public DateTimeOffset? UpdatedAt { get; init; }
}

/// <summary>
/// Überwacht die Quest über ADB: Akku/Restladezeit, USB/WLAN-Verbindung und automatisches Wireless ADB.
/// <list type="number">
/// <item>Quest per USB erkannt → WLAN-IP lesen → <c>tcpip 5555</c> → <c>connect ip:5555</c> → "Kabel kann ab".</item>
/// <item>WLAN-Verbindung weg (Standby) → mit Backoff wieder <c>connect</c>.</item>
/// <item>Nach einem Neustart der Quest ist tcpip aus ("connection refused") → Hinweis, einmal per USB anzustecken.</item>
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

    // Zustand (unter _sync)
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

    /// <summary>Verwendete adb.exe (z. B. für scrcpy).</summary>
    public string AdbPath => _adb.AdbPath;

    /// <summary>Wird auf einem Hintergrund-Thread ausgelöst.</summary>
    public event EventHandler? StateChanged;

    /// <summary>Wireless ADB ist eingerichtet; Argument ist die IP. Für die Benachrichtigung "Kabel kann ab".</summary>
    public event EventHandler<string>? WirelessReady;

    public void Start() => _ = ProcessDevicesAsync(_adb.Devices);

    /// <summary>Manuell (Menü): Wireless ADB über die USB-Verbindung einrichten.</summary>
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

    /// <summary>Manuell (Menü): WLAN-Verbindung trennen; bis zum nächsten USB-Anstecken nicht automatisch neu verbinden.</summary>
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
        SetStatus(WirelessAdbStatus.Idle, "WLAN-Verbindung getrennt");
    }

    /// <summary>Seriennummer für Befehle (USB bevorzugt), null wenn nicht verbunden.</summary>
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
            // Identität (Seriennummer, Modell) einmal pro adb-Verbindung abfragen.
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
                else if (!hadUsb && _setupRunning == 0) _manualDisconnect = false; // neues Anstecken hebt manuelles Trennen auf

                if (wireless is not null)
                {
                    _wireless = WirelessAdbStatus.Ready;
                    _reconnectFailures = 0;
                    if (_statusMessage.StartsWith("Neustart", StringComparison.Ordinal) || _statusMessage.StartsWith("Nicht erreichbar", StringComparison.Ordinal)) _statusMessage = string.Empty;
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
                    Log.Info("Quest getrennt.");
                }
                else if (isConnected && !wasConnected)
                {
                    Log.Info($"Quest verbunden ({(usb is not null ? "USB" : "WLAN")}).");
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
            Log.Warn("ADB-Geräteliste konnte nicht ausgewertet werden", ex);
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
        if (!await _pollGate.WaitAsync(0)) return; // läuft schon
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
            Log.Warn("Quest-Akku konnte nicht gelesen werden", ex);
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

        // Eine "offline"-Leiche in der Liste blockiert ein neues connect.
        if (_adb.Devices.Any(d => d.Serial == target && !d.IsReady)) await _adb.RunAsync(TimeSpan.FromSeconds(5), "disconnect", target);

        var result = await _adb.RunAsync(TimeSpan.FromSeconds(8), "connect", target);
        if (IsConnectSuccess(result))
        {
            Log.Info($"Quest per WLAN wieder verbunden ({target}).");
            lock (_sync) _reconnectFailures = 0;
            return;
        }

        var refused = result.AllText.Contains("10061", StringComparison.Ordinal) || result.AllText.Contains("refused", StringComparison.OrdinalIgnoreCase);
        lock (_sync)
        {
            _reconnectFailures++;
            var delay = TimeSpan.FromTicks(Math.Min(ReconnectMaxDelay.Ticks, ReconnectBaseDelay.Ticks * (1L << Math.Min(_reconnectFailures - 1, 4))));
            _nextReconnectAt = DateTimeOffset.Now + delay;
            _statusMessage = refused ? "Neustart erkannt – einmal per USB anstecken" : "Nicht erreichbar (Standby oder aus)";
        }
        Publish();
    }

    private async Task SetupWirelessAsync(string usbSerial)
    {
        if (Interlocked.Exchange(ref _setupRunning, 1) == 1) return;
        try
        {
            SetStatus(WirelessAdbStatus.Working, "Wireless ADB wird eingerichtet …");

            var ip = await GetWifiIpAsync(usbSerial);
            if (ip is null)
            {
                Fail("Quest ist nicht mit dem WLAN verbunden");
                return;
            }
            if (ip != _settings.Current.QuestLastIp) _settings.Update(s => s.QuestLastIp = ip);
            var target = $"{ip}:{WirelessPort}";

            // Läuft adbd schon im TCP-Modus (z. B. von vorhin), reicht ein connect – ohne adbd-Neustart.
            if (!IsConnectSuccess(await _adb.RunAsync(TimeSpan.FromSeconds(5), "connect", target)))
            {
                var tcpip = await _adb.RunOnAsync(usbSerial, TimeSpan.FromSeconds(15), "tcpip", WirelessPort.ToString());
                if (!tcpip.Success)
                {
                    Fail($"tcpip fehlgeschlagen: {tcpip.AllText}");
                    return;
                }

                // adbd startet neu; USB ist kurz weg.
                await Task.Delay(TimeSpan.FromSeconds(2));
                var connected = false;
                for (var attempt = 0; attempt < 6 && !connected; attempt++)
                {
                    connected = IsConnectSuccess(await _adb.RunAsync(TimeSpan.FromSeconds(5), "connect", target));
                    if (!connected) await Task.Delay(TimeSpan.FromSeconds(1.5));
                }
                if (!connected)
                {
                    Fail("Verbindung per WLAN fehlgeschlagen");
                    return;
                }
            }

            lock (_sync)
            {
                _setupDoneForCurrentUsb = true;
                _reconnectFailures = 0;
            }
            Log.Info($"Wireless ADB aktiv: {target}");
            SetStatus(WirelessAdbStatus.Ready, "Kabel kann ab");
            WirelessReady?.Invoke(this, ip);
        }
        catch (Exception ex)
        {
            Log.Warn("Wireless ADB konnte nicht eingerichtet werden", ex);
            Fail("Fehler beim Einrichten von Wireless ADB");
        }
        finally
        {
            Interlocked.Exchange(ref _setupRunning, 0);
        }

        void Fail(string message)
        {
            lock (_sync) _setupDoneForCurrentUsb = true; // nicht in Schleife wiederholen; manuell über das Menü erneut möglich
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
