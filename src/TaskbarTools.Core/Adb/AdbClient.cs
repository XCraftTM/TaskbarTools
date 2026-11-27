using System.Diagnostics;
using System.Text;
using TaskbarTools.Core.Diagnostics;

namespace TaskbarTools.Core.Adb;

/// <summary>Ein von adb gemeldetes Gerät, z. B. ("1WMHH0000ABCDE", "device") oder ("192.168.1.50:5555", "offline").</summary>
public sealed record AdbDevice(string Serial, string State)
{
    public bool IsReady => State == "device";

    public bool IsUnauthorized => State == "unauthorized";

    /// <summary>WLAN-Verbindungen haben die Form "ip:port".</summary>
    public bool IsWireless => Serial.Contains(':');
}

public sealed record AdbResult(int ExitCode, string Output, string Error, bool TimedOut)
{
    public bool Success => ExitCode == 0 && !TimedOut;

    public string AllText => string.IsNullOrEmpty(Error) ? Output : $"{Output}\n{Error}";
}

/// <summary>
/// Schlanker Wrapper um die vorhandene <c>adb.exe</c>. Bewusst kein eigenes ADB-Protokoll:
/// So nutzen App und Kommandozeile garantiert denselben adb-Server (verschiedene adb-Versionen
/// werfen sich sonst gegenseitig raus).
/// </summary>
public sealed class AdbClient : IDisposable
{
    private readonly string _adbPath;
    private readonly CancellationTokenSource _cts = new();
    private Task? _trackTask;

    public AdbClient(string adbPath) => _adbPath = adbPath;

    public string AdbPath => _adbPath;

    /// <summary>Aktuelle Geräteliste (über <c>adb track-devices</c> laufend aktualisiert).</summary>
    public IReadOnlyList<AdbDevice> Devices { get; private set; } = [];

    /// <summary>Wird auf einem Hintergrund-Thread ausgelöst, wenn sich die Geräteliste ändert.</summary>
    public event EventHandler<IReadOnlyList<AdbDevice>>? DevicesChanged;

    /// <summary>Startet den adb-Server (falls nötig) und die Geräteüberwachung.</summary>
    public async Task StartAsync()
    {
        await StartServerAsync();
        _trackTask = Task.Run(() => TrackDevicesLoopAsync(_cts.Token));
    }

    public Task<AdbResult> RunAsync(TimeSpan timeout, params string[] args) => RunAsync(args, timeout, _cts.Token);

    /// <summary>Befehl für ein bestimmtes Gerät (<c>adb -s serial …</c>).</summary>
    public Task<AdbResult> RunOnAsync(string serial, TimeSpan timeout, params string[] args) =>
        RunAsync(["-s", serial, .. args], timeout, _cts.Token);

    public Task<AdbResult> ShellAsync(string serial, string command, TimeSpan? timeout = null) =>
        RunOnAsync(serial, timeout ?? TimeSpan.FromSeconds(10), "shell", command);

    public async Task<AdbResult> RunAsync(IReadOnlyList<string> args, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var psi = CreateStartInfo(redirect: true);
        foreach (var arg in args) psi.ArgumentList.Add(arg);

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("adb konnte nicht gestartet werden.");
        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
            return new AdbResult(process.ExitCode, (await outputTask).Trim(), (await errorTask).Trim(), TimedOut: false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            return new AdbResult(-1, string.Empty, "Zeitüberschreitung", TimedOut: true);
        }
    }

    /// <summary>
    /// Server ohne umgeleitete Ausgabe starten: Der Server-Daemon würde sonst die Pipe erben und
    /// ReadToEnd des ersten Befehls blockieren, bis der Server beendet wird.
    /// </summary>
    private async Task StartServerAsync()
    {
        var psi = CreateStartInfo(redirect: false);
        psi.ArgumentList.Add("start-server");
        using var process = Process.Start(psi);
        if (process is null) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            Log.Warn("adb start-server hat nicht rechtzeitig geantwortet.");
        }
    }

    /// <summary>
    /// <c>adb track-devices</c> liefert bei jeder Änderung die komplette Liste: 4 Hex-Zeichen Länge + "serial\tstatus\n"-Zeilen.
    /// Endet der Prozess (z. B. adb kill-server), wird er nach kurzer Pause neu gestartet.
    /// </summary>
    private async Task TrackDevicesLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var psi = CreateStartInfo(redirect: true);
                psi.ArgumentList.Add("track-devices");
                using var process = Process.Start(psi) ?? throw new InvalidOperationException("adb track-devices konnte nicht gestartet werden.");
                using var registration = cancellationToken.Register(() => TryKill(process));
                var reader = process.StandardOutput;

                var lengthBuffer = new char[4];
                while (await ReadExactAsync(reader, lengthBuffer, cancellationToken))
                {
                    var length = Convert.ToInt32(new string(lengthBuffer), 16);
                    var payload = new char[length];
                    if (length > 0 && !await ReadExactAsync(reader, payload, cancellationToken)) break;
                    PublishDevices(ParseDeviceList(new string(payload)));
                }

                TryKill(process);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                Log.Warn("adb-Geräteüberwachung unterbrochen", ex);
            }

            PublishDevices([]);
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
                await StartServerAsync();
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    public static IReadOnlyList<AdbDevice> ParseDeviceList(string payload) =>
        payload.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split('\t'))
            .Where(parts => parts.Length >= 2)
            .Select(parts => new AdbDevice(parts[0], parts[1]))
            .ToList();

    private void PublishDevices(IReadOnlyList<AdbDevice> devices)
    {
        if (devices.SequenceEqual(Devices)) return;
        Devices = devices;
        DevicesChanged?.Invoke(this, devices);
    }

    /// <summary>
    /// Liest genau <c>buffer.Length</c> Zeichen. adb.exe schreibt unter Windows im Textmodus, macht also aus jedem
    /// "\n" ein "\r\n" – die Längenangabe zählt aber nur das "\n". Deshalb werden "\r" übersprungen.
    /// </summary>
    private static async Task<bool> ReadExactAsync(StreamReader reader, char[] buffer, CancellationToken cancellationToken)
    {
        var single = new char[1];
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await reader.ReadAsync(single.AsMemory(), cancellationToken);
            if (read == 0) return false;
            if (single[0] == '\r') continue;
            buffer[offset++] = single[0];
        }
        return true;
    }

    private ProcessStartInfo CreateStartInfo(bool redirect) => new(_adbPath)
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardOutput = redirect,
        RedirectStandardError = redirect,
        StandardOutputEncoding = redirect ? Encoding.UTF8 : null,
        StandardErrorEncoding = redirect ? Encoding.UTF8 : null,
    };

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch
        {
            // schon beendet
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try
        {
            _trackTask?.Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // ignorieren
        }
        _cts.Dispose();
    }
}
