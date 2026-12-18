using System.Diagnostics;
using TaskbarTools.Core.Diagnostics;
using Windows.Media.Control;
using GsmtcManager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using GsmtcSession = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;

namespace TaskbarTools.Core.Media;

/// <summary>
/// Reads and controls Spotify through the Windows media API (Global System Media Transport Controls).
/// No Spotify login or Premium required: Spotify registers itself with Windows,
/// just like for the media flyout next to the volume control.
/// </summary>
/// <remarks>
/// All events arrive on background threads. <see cref="StateChanged"/> is therefore also
/// raised on a background thread; the UI has to switch to its own thread.
/// </remarks>
public sealed class SpotifyMediaService : IDisposable
{
    private static readonly TimeSpan CoalesceDelay = TimeSpan.FromMilliseconds(120);

    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private GsmtcManager? _manager;
    private GsmtcSession? _session;
    private int _refreshQueued;
    private int _reattachQueued;
    private string _cachedThumbnailKey = string.Empty;
    private byte[]? _cachedThumbnail;
    private volatile bool _disposed;

    public MediaState State { get; private set; } = MediaState.Unavailable;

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
        return RunCommandAsync(s => s.TryChangeAutoRepeatModeAsync((Windows.Media.MediaPlaybackAutoRepeatMode)next).AsTask(), "Repeat");
    }

    /// <summary>
    /// Starts Spotify or brings the running window to the front.
    /// A bare "spotify:" isn't enough for that: if Spotify isn't running, the protocol launch exits without a window.
    /// So Spotify.exe is started directly (path from the protocol registration, otherwise default paths).
    /// </summary>
    public static void LaunchSpotify()
    {
        try
        {
            var exe = FindSpotifyExecutable();
            if (exe is not null)
            {
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) });
                Log.Info($"Spotify started: {exe}");
                return;
            }

            // Microsoft Store version without an app execution alias.
            Process.Start(new ProcessStartInfo("explorer.exe", @"shell:AppsFolder\SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify") { UseShellExecute = true });
            Log.Info("Spotify started via the Store app entry.");
        }
        catch (Exception ex)
        {
            Log.Warn("Could not start Spotify", ex);
        }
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

    private async Task RunCommandAsync(Func<GsmtcSession, Task<bool>> command, string name)
    {
        var session = _session;
        if (session is null)
        {
            LaunchSpotify();
            return;
        }

        try
        {
            if (!await command(session)) Log.Warn($"Spotify rejected '{name}'.");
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
    /// Spotify fires several events in quick succession when the track changes.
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
            if (reattach) AttachSession(FindSpotifySession(_manager));

            var newState = _session is null ? MediaState.Unavailable : await ReadStateAsync(_session);
            if (_disposed || newState == State) return;

            State = newState;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            // Happens e.g. when Spotify is shutting down and the session is already gone.
            Log.Warn("Could not read Spotify state", ex);
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private static GsmtcSession? FindSpotifySession(GsmtcManager manager)
    {
        foreach (var session in manager.GetSessions())
        {
            if (session.SourceAppUserModelId.Contains("spotify", StringComparison.OrdinalIgnoreCase)) return session;
        }
        return null;
    }

    private void AttachSession(GsmtcSession? session)
    {
        if (_session is not null)
        {
            _session.MediaPropertiesChanged -= OnMediaPropertiesChanged;
            _session.PlaybackInfoChanged -= OnPlaybackInfoChanged;
            _session.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;
        }

        var wasAvailable = _session is not null;
        _session = session;

        if (_session is not null)
        {
            _session.MediaPropertiesChanged += OnMediaPropertiesChanged;
            _session.PlaybackInfoChanged += OnPlaybackInfoChanged;
            _session.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
        }

        if (wasAvailable != (_session is not null))
        {
            Log.Info(_session is null ? "Spotify session ended." : $"Spotify session found ({_session.SourceAppUserModelId}).");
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
            // Spotify sometimes only delivers the cover art with the second event. Only cache it if there was one.
            _cachedThumbnailKey = _cachedThumbnail is null ? string.Empty : thumbnailKey;
        }

        return new MediaState
        {
            IsAvailable = true,
            Title = title,
            Artist = artist,
            Album = album,
            IsPlaying = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
            CanPlayPause = controls.IsPlayPauseToggleEnabled || controls.IsPlayEnabled || controls.IsPauseEnabled,
            CanGoNext = controls.IsNextEnabled,
            CanGoPrevious = controls.IsPreviousEnabled,
            CanShuffle = controls.IsShuffleEnabled,
            IsShuffleActive = playback.IsShuffleActive,
            CanRepeat = controls.IsRepeatEnabled,
            RepeatMode = (MediaRepeatMode)(int)(playback.AutoRepeatMode ?? Windows.Media.MediaPlaybackAutoRepeatMode.None),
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
            Log.Warn("Could not read Spotify cover art", ex);
            return null;
        }
    }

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
