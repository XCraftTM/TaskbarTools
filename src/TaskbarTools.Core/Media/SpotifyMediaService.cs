using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using TaskbarTools.Core.Diagnostics;
using Windows.Media.Control;
using GsmtcManager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using GsmtcSession = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;

namespace TaskbarTools.Core.Media;

/// <summary>
/// Reads and controls Spotify-compatible players (Spotify, Spotifast, Soloist) through the Windows media API
/// (Global System Media Transport Controls). No login or Premium required: the player registers itself with
/// Windows, just like for the media flyout next to the volume control.
/// </summary>
/// <remarks>
/// All events arrive on background threads. <see cref="StateChanged"/> is therefore also
/// raised on a background thread; the UI has to switch to its own thread.
/// </remarks>
public sealed class SpotifyMediaService : IDisposable
{
    private const int SW_RESTORE = 9;
    private static readonly TimeSpan CoalesceDelay = TimeSpan.FromMilliseconds(120);

    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private GsmtcManager? _manager;
    private GsmtcSession? _session;
    private int _refreshQueued;
    private int _reattachQueued;
    private string _cachedThumbnailKey = string.Empty;
    private byte[]? _cachedThumbnail;
    private string _lastPlayerName;
    private volatile bool _disposed;

    public SpotifyMediaService()
    {
        _lastPlayerName = FindSpotifastExecutable() is not null && FindSpotifyExecutable() is null
            ? "Spotifast"
            : "Spotify";
        State = MediaState.Unavailable with { PlayerName = _lastPlayerName };
    }

    public MediaState State { get; private set; }

    public event EventHandler? StateChanged;

    public async Task StartAsync()
    {
        _manager = await GsmtcManager.RequestAsync();
        _manager.SessionsChanged += OnSessionsChanged;
        await RefreshAsync(reattach: true);
    }

    public Task TogglePlayPauseAsync() => RunCommandAsync(s => s.TryTogglePlayPauseAsync().AsTask(), "Play/Pause");

    public Task NextAsync() => RunCommandAsync(s => s.TrySkipNextAsync().AsTask(), "Next");

    public Task PreviousAsync() => RunCommandAsync(s => s.TrySkipPreviousAsync().AsTask(), "Previous");

    public Task ToggleShuffleAsync()
    {
        var target = !(State.IsShuffleActive ?? false);
        if (IsSpotifastSession() && FindSpotifastExecutable() is { } exe)
        {
            return RunSpotifastCommandAsync(exe, "Shuffle", "shuffle", target ? "on" : "off");
        }
        return RunCommandAsync(s => s.TryChangeShuffleActiveAsync(target).AsTask(), "Shuffle");
    }

    /// <summary>Off → list → track → off (as in Spotify).</summary>
    public Task CycleRepeatAsync()
    {
        var next = State.RepeatMode switch
        {
            MediaRepeatMode.None => MediaRepeatMode.List,
            MediaRepeatMode.List => MediaRepeatMode.Track,
            _ => MediaRepeatMode.None,
        };
        if (IsSpotifastSession() && FindSpotifastExecutable() is { } exe)
        {
            var mode = next switch
            {
                MediaRepeatMode.List => "context",
                MediaRepeatMode.Track => "track",
                _ => "off",
            };
            return RunSpotifastCommandAsync(exe, "Repeat", "repeat", mode);
        }
        return RunCommandAsync(s => s.TryChangeAutoRepeatModeAsync((Windows.Media.MediaPlaybackAutoRepeatMode)next).AsTask(), "Repeat");
    }

    /// <summary>Refreshes the current state (e.g. when opening the detail popup so Spotifast shuffle/repeat stays fresh).</summary>
    public Task RefreshNowAsync() => RefreshAsync(reattach: false);

    /// <summary>Parses shuffle and repeat from <c>spotifast.exe now-playing --raw</c>.</summary>
    public static bool TryParseSpotifastRaw(string? output, out bool shuffleOn, out MediaRepeatMode repeatMode)
    {
        shuffleOn = false;
        repeatMode = MediaRepeatMode.None;
        if (string.IsNullOrWhiteSpace(output)) return false;

        var parts = output.TrimEnd('\r', '\n').Split('\t');
        // state, title, artists, album, position_ms, duration_ms, volume, shuffle, repeat, art_url, saved, device
        if (parts.Length < 9) return false;

        shuffleOn = parts[7].Equals("on", StringComparison.OrdinalIgnoreCase);
        repeatMode = parts[8].ToLowerInvariant() switch
        {
            "context" or "list" => MediaRepeatMode.List,
            "track" => MediaRepeatMode.Track,
            _ => MediaRepeatMode.None,
        };
        return true;
    }

    /// <summary>Returns whether a GSMTC <c>SourceAppUserModelId</c> belongs to Spotify, Spotifast or Soloist.</summary>
    public static bool IsSupportedSessionId(string? appId) =>
        !string.IsNullOrEmpty(appId)
        && (appId.Contains("spotify", StringComparison.OrdinalIgnoreCase)
            || appId.Contains("spotifast", StringComparison.OrdinalIgnoreCase)
            || appId.Contains("soloist", StringComparison.OrdinalIgnoreCase));

    /// <summary>Human-readable player name for a GSMTC <c>SourceAppUserModelId</c>.</summary>
    public static string PlayerNameFor(string? appId)
    {
        if (string.IsNullOrEmpty(appId)) return "Spotify";
        if (appId.Contains("spotifast", StringComparison.OrdinalIgnoreCase)) return "Spotifast";
        if (appId.Contains("soloist", StringComparison.OrdinalIgnoreCase)) return "Soloist";
        return "Spotify";
    }

    /// <summary>Brings the active player to the front, or starts the last used / installed player.</summary>
    public void LaunchPlayer()
    {
        var preferred = State.IsAvailable ? State.PlayerName : _lastPlayerName;
        if (preferred is "Spotifast" or "Soloist")
        {
            if (FindSpotifastExecutable() is { } exe && IsProcessRunning("spotifast"))
            {
                // "spotifast show" also restores the window when Spotifast is minimized to the system tray.
                _ = RunSpotifastCliAsync(exe, ["show"]);
                return;
            }
            if (TryFocusProcess("spotifast")) return;
            if (TryStartSpotifast()) return;
        }
        else if (TryFocusProcess("Spotify"))
        {
            return;
        }

        if (TryStartSpotify()) return;
        if (TryStartSpotifast()) return;
        LaunchSpotifyStoreFallback();
    }

    /// <summary>
    /// Starts Spotify or brings the running window to the front.
    /// A bare "spotify:" isn't enough for that: if Spotify isn't running, the protocol launch exits without a window.
    /// So Spotify.exe is started directly (path from the protocol registration, otherwise default paths).
    /// </summary>
    public static void LaunchSpotify()
    {
        if (!TryStartSpotify() && !TryStartSpotifast()) LaunchSpotifyStoreFallback();
    }

    private static bool TryFocusProcess(string processName)
    {
        try
        {
            foreach (var process in Process.GetProcessesByName(processName))
            {
                using (process)
                {
                    var hwnd = process.MainWindowHandle;
                    if (hwnd == 0) continue;
                    if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
                    SetForegroundWindow(hwnd);
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not focus {processName}", ex);
        }
        return false;
    }

    private static bool TryStartSpotifast()
    {
        try
        {
            var exe = FindSpotifastExecutable();
            if (exe is null) return false;
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) });
            Log.Info($"Spotifast started: {exe}");
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("Could not start Spotifast", ex);
            return false;
        }
    }

    private static bool TryStartSpotify()
    {
        try
        {
            var exe = FindSpotifyExecutable();
            if (exe is null) return false;
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) });
            Log.Info($"Spotify started: {exe}");
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("Could not start Spotify", ex);
            return false;
        }
    }

    private static void LaunchSpotifyStoreFallback()
    {
        try
        {
            // Microsoft Store version without an app execution alias.
            Process.Start(new ProcessStartInfo("explorer.exe", @"shell:AppsFolder\SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify") { UseShellExecute = true });
            Log.Info("Spotify started via the Store app entry.");
        }
        catch (Exception ex)
        {
            Log.Warn("Could not start Spotify", ex);
        }
    }

    private static string? FindSpotifastExecutable()
    {
        string[] candidates =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Spotifast", "spotifast.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Spotifast", "spotifast.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Spotifast", "spotifast.exe"),
        ];
        if (candidates.FirstOrDefault(File.Exists) is { } found) return found;

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir.Trim('"'), "spotifast.exe");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static string? FindSpotifyExecutable()
    {
        // 1. Protocol handler: "C:\…\Spotify.exe" --protocol-uri="%1"
        try
        {
            using var key = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(@"spotify\shell\open\command");
            if (key?.GetValue(null) is string command)
            {
                var exe = command.StartsWith('"') ? command[1..command.IndexOf('"', 1)] : command.Split(' ')[0];
                if (File.Exists(exe)) return exe;
            }
        }
        catch
        {
            // fall back to default paths
        }

        // 2. Desktop installer, or the app execution alias of the Store version.
        string[] candidates =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Spotify", "Spotify.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "Spotify.exe"),
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    private bool IsSpotifastSession() =>
        _session is { } s && PlayerNameFor(s.SourceAppUserModelId) is "Spotifast" or "Soloist";

    private static bool IsProcessRunning(string processName)
    {
        var processes = Process.GetProcessesByName(processName);
        var any = processes.Length > 0;
        foreach (var p in processes) p.Dispose();
        return any;
    }

    private async Task RunSpotifastCommandAsync(string exe, string name, params string[] args)
    {
        var output = await RunSpotifastCliAsync(exe, args);
        if (output is null) Log.Warn($"Spotifast CLI command '{name}' failed.");
        await RefreshAsync(reattach: false);
    }

    private async Task<string?> RunSpotifastCliAsync(string exe, IReadOnlyList<string> args)
    {
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var arg in args) psi.ArgumentList.Add(arg);

            using var process = Process.Start(psi);
            if (process is null) return null;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(2));
            var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);
            await process.WaitForExitAsync(timeoutCts.Token);
            var stdout = await stdoutTask;
            _ = await stderrTask;
            return process.ExitCode == 0 ? stdout : null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            Log.Warn("Spotifast CLI call failed", ex);
            return null;
        }
    }

    private async Task RunCommandAsync(Func<GsmtcSession, Task<bool>> command, string name)
    {
        var session = _session;
        if (session is null)
        {
            LaunchPlayer();
            return;
        }

        try
        {
            if (!await command(session)) Log.Warn($"{State.PlayerName} rejected '{name}'.");
        }
        catch (Exception ex)
        {
            Log.Warn($"Command '{name}' failed", ex);
        }

        QueueRefresh(reattach: false);
    }

    private void OnSessionsChanged(GsmtcManager sender, SessionsChangedEventArgs args) => QueueRefresh(reattach: true);

    private void OnMediaPropertiesChanged(GsmtcSession sender, MediaPropertiesChangedEventArgs args) => QueueRefresh(reattach: false);

    private void OnPlaybackInfoChanged(GsmtcSession sender, PlaybackInfoChangedEventArgs args) => QueueRefresh(reattach: false);

    private void OnTimelinePropertiesChanged(GsmtcSession sender, TimelinePropertiesChangedEventArgs args) => QueueRefresh(reattach: false);

    /// <summary>
    /// Players fire several events in quick succession when the track changes.
    /// These are coalesced into a single refresh.
    /// </summary>
    private void QueueRefresh(bool reattach)
    {
        if (_disposed) return;
        if (reattach) Interlocked.Exchange(ref _reattachQueued, 1);
        if (Interlocked.Exchange(ref _refreshQueued, 1) == 1) return;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(CoalesceDelay, _cts.Token);
                Interlocked.Exchange(ref _refreshQueued, 0);
                var doReattach = Interlocked.Exchange(ref _reattachQueued, 0) == 1;
                await RefreshAsync(doReattach);
            }
            catch (OperationCanceledException)
            {
                // Service is shutting down.
            }
        });
    }

    private async Task RefreshAsync(bool reattach)
    {
        if (_disposed || _manager is null) return;
        try
        {
            await _refreshLock.WaitAsync(_cts.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            return;
        }

        try
        {
            if (_disposed) return;
            if (reattach) AttachSession(FindSupportedSession(_manager));

            var newState = _session is null
                ? MediaState.Unavailable with { PlayerName = _lastPlayerName }
                : await ReadStateAsync(_session);
            if (_disposed || newState == State) return;

            State = newState;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            // Happens e.g. when the player is shutting down and the session is already gone.
            Log.Warn("Could not read media state", ex);
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private static GsmtcSession? FindSupportedSession(GsmtcManager manager)
    {
        var matches = manager.GetSessions()
            .Where(s => IsSupportedSessionId(s.SourceAppUserModelId))
            .ToList();
        if (matches.Count == 0) return null;
        if (matches.Count == 1) return matches[0];

        // Prefer a currently playing session, then Windows' current session, then UI clients over headless Soloist.
        var playing = matches.FirstOrDefault(s => s.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing);
        if (playing is not null) return playing;

        var current = manager.GetCurrentSession();
        if (current is not null && matches.FirstOrDefault(s => s.SourceAppUserModelId == current.SourceAppUserModelId) is { } currentMatch)
        {
            return currentMatch;
        }

        return matches.FirstOrDefault(s => !s.SourceAppUserModelId.Contains("soloist", StringComparison.OrdinalIgnoreCase)) ?? matches[0];
    }

    private void AttachSession(GsmtcSession? session)
    {
        var previousId = _session?.SourceAppUserModelId;
        if (_session is not null)
        {
            _session.MediaPropertiesChanged -= OnMediaPropertiesChanged;
            _session.PlaybackInfoChanged -= OnPlaybackInfoChanged;
            _session.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;
        }

        _session = session;

        if (_session is not null)
        {
            _lastPlayerName = PlayerNameFor(_session.SourceAppUserModelId);
            _session.MediaPropertiesChanged += OnMediaPropertiesChanged;
            _session.PlaybackInfoChanged += OnPlaybackInfoChanged;
            _session.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
        }

        var nextId = _session?.SourceAppUserModelId;
        if (previousId != nextId)
        {
            Log.Info(nextId is null ? "Media session ended." : $"Media session found ({nextId}).");
        }
    }

    private async Task<MediaState> ReadStateAsync(GsmtcSession session)
    {
        var properties = await session.TryGetMediaPropertiesAsync();
        var playback = session.GetPlaybackInfo();
        var timeline = session.GetTimelineProperties();
        var controls = playback.Controls;

        var title = properties?.Title ?? string.Empty;
        var artist = properties?.Artist ?? string.Empty;
        var album = properties?.AlbumTitle ?? string.Empty;
        var thumbnailKey = $"{title}\u001f{artist}\u001f{album}";

        if (thumbnailKey != _cachedThumbnailKey)
        {
            _cachedThumbnail = properties?.Thumbnail is { } reference ? await ReadThumbnailAsync(reference) : null;
            // Players sometimes only deliver the cover art with the second event. Only cache it if there was one.
            _cachedThumbnailKey = _cachedThumbnail is null ? string.Empty : thumbnailKey;
        }

        var playerName = PlayerNameFor(session.SourceAppUserModelId);
        var canShuffle = controls.IsShuffleEnabled;
        var isShuffleActive = playback.IsShuffleActive;
        var canRepeat = controls.IsRepeatEnabled;
        var repeatMode = (MediaRepeatMode)(int)(playback.AutoRepeatMode ?? Windows.Media.MediaPlaybackAutoRepeatMode.None);

        // Spotifast's Windows SMTC backend (souvlaki) does not expose shuffle/repeat,
        // so read them from its CLI ("spotifast.exe now-playing --raw") instead.
        if (playerName is "Spotifast" or "Soloist" && (!canShuffle || !canRepeat) && FindSpotifastExecutable() is { } spotifastExe)
        {
            var raw = await RunSpotifastCliAsync(spotifastExe, ["now-playing", "--raw"]);
            if (TryParseSpotifastRaw(raw, out var shuffleOn, out var cliRepeat))
            {
                canShuffle = true;
                isShuffleActive = shuffleOn;
                canRepeat = true;
                repeatMode = cliRepeat;
            }
        }

        return new MediaState
        {
            IsAvailable = true,
            PlayerName = playerName,
            Title = title,
            Artist = artist,
            Album = album,
            IsPlaying = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
            CanPlayPause = controls.IsPlayPauseToggleEnabled || controls.IsPlayEnabled || controls.IsPauseEnabled,
            CanGoNext = controls.IsNextEnabled,
            CanGoPrevious = controls.IsPreviousEnabled,
            CanShuffle = canShuffle,
            IsShuffleActive = isShuffleActive,
            CanRepeat = canRepeat,
            RepeatMode = repeatMode,
            Thumbnail = _cachedThumbnail,
            ThumbnailKey = _cachedThumbnail is null ? string.Empty : thumbnailKey,
            Position = timeline.Position,
            Duration = timeline.EndTime - timeline.StartTime,
            PositionUpdatedAt = timeline.LastUpdatedTime,
        };
    }

    private static async Task<byte[]?> ReadThumbnailAsync(Windows.Storage.Streams.IRandomAccessStreamReference reference)
    {
        try
        {
            using var stream = await reference.OpenReadAsync();
            using var input = stream.AsStreamForRead();
            using var buffer = new MemoryStream();
            await input.CopyToAsync(buffer);
            return buffer.Length > 0 ? buffer.ToArray() : null;
        }
        catch (Exception ex)
        {
            Log.Warn("Could not read cover art", ex);
            return null;
        }
    }

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        if (_manager is not null) _manager.SessionsChanged -= OnSessionsChanged;
        AttachSession(null);
        _cts.Dispose();
    }
}
