using System.Diagnostics;
using System.Text;
using TaskbarTools.Core.Diagnostics;

namespace TaskbarTools.Core.Adb;

/// <summary>A device reported by adb, e.g. ("1WMHH0000ABCDE", "device") or ("192.168.1.50:5555", "offline").</summary>
public sealed record AdbDevice(string Serial, string State)
{
    public bool IsReady => State == "device";

    public bool IsUnauthorized => State == "unauthorized";

    /// <summary>Wi-Fi connections have the form "ip:port".</summary>
    public bool IsWireless => Serial.Contains(':');
}

public sealed record AdbResult(int ExitCode, string Output, string Error, bool TimedOut)
{
    public bool Success => ExitCode == 0 && !TimedOut;

    public string AllText => string.IsNullOrEmpty(Error) ? Output : $"{Output}\n{Error}";
}

/// <summary>
/// Thin wrapper around the existing <c>adb.exe</c>. Deliberately no custom ADB protocol implementation:
/// this guarantees the app and the command line share the same adb server (different adb versions
/// would otherwise keep kicking each other out).
/// </summary>
public sealed class AdbClient : IDisposable
{
    private readonly string _adbPath;
    private readonly CancellationTokenSource _cts = new();
    private Task? _trackTask;

    public AdbClient(string adbPath) => _adbPath = adbPath;

    public string AdbPath => _adbPath;

    /// <summary>Current device list (kept up to date via <c>adb track-devices</c>).</summary>
    public IReadOnlyList<AdbDevice> Devices { get; private set; } = [];

    /// <summary>Raised on a background thread when the device list changes.</summary>
    public event EventHandler<IReadOnlyList<AdbDevice>>? DevicesChanged;

    /// <summary>Starts the adb server (if needed) and device tracking.</summary>
    public async Task StartAsync()
    {
        await StartServerAsync();
        _trackTask = Task.Run(() => TrackDevicesLoopAsync(_cts.Token));
    }

    public Task<AdbResult> RunAsync(TimeSpan timeout, params string[] args) => RunAsync(args, timeout, _cts.Token);

    /// <summary>Command for a specific device (<c>adb -s serial …</c>).</summary>
    public Task<AdbResult> RunOnAsync(string serial, TimeSpan timeout, params string[] args) =>
        RunAsync(["-s", serial, .. args], timeout, _cts.Token);

    public Task<AdbResult> ShellAsync(string serial, string command, TimeSpan? timeout = null) =>
        RunOnAsync(serial, timeout ?? TimeSpan.FromSeconds(10), "shell", command);

    public async Task<AdbResult> RunAsync(IReadOnlyList<string> args, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var psi = CreateStartInfo(redirect: true);
        foreach (var arg in args) psi.ArgumentList.Add(arg);

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start adb.");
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
            return new AdbResult(-1, string.Empty, "Timed out", TimedOut: true);
        }
    }

    /// <summary>
    /// Starts the server without redirected output: otherwise the server daemon would inherit the pipe and
    /// block ReadToEnd of the first command until the server exits.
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
            Log.Warn("adb start-server did not respond in time.");
        }
    }

    /// <summary>
    /// <c>adb track-devices</c> sends the complete list on every change: a 4-hex-digit length followed by "serial\tstatus\n" lines.
    /// If the process exits (e.g. adb kill-server), it is restarted after a short pause.
    /// </summary>
    private async Task TrackDevicesLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var psi = CreateStartInfo(redirect: true);
                psi.ArgumentList.Add("track-devices");
                using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start adb track-devices.");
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
                Log.Warn("adb device tracking interrupted", ex);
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
    /// Reads exactly <c>buffer.Length</c> non-'\r' characters. On Windows adb.exe writes in text mode, turning every
    /// "\n" into "\r\n" – but the length prefix only counts the "\n". That is why "\r" is skipped.
    /// Reads up to the remaining count in one call, which never over-reads into the next frame because stripping
    /// '\r' can only reduce the character count.
    /// </summary>
    public static async Task<bool> ReadExactAsync(TextReader reader, char[] buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        var scratch = buffer.Length <= 256 ? new char[buffer.Length] : new char[256];
        while (offset < buffer.Length)
        {
            var remaining = buffer.Length - offset;
            var toRead = Math.Min(remaining, scratch.Length);
            var read = await reader.ReadAsync(scratch.AsMemory(0, toRead), cancellationToken);
            if (read == 0) return false;
            for (var i = 0; i < read; i++)
            {
                if (scratch[i] != '\r') buffer[offset++] = scratch[i];
            }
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
            // already exited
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
            // ignore
        }
        _cts.Dispose();
    }
}
