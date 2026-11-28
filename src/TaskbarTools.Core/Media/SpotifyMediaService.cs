using System.Diagnostics;
using TaskbarTools.Core.Diagnostics;
using Windows.Media.Control;
using GsmtcManager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using GsmtcSession = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;

namespace TaskbarTools.Core.Media;

/// <summary>
/// Liest und steuert Spotify über die Windows-Medien-API (Global System Media Transport Controls).
/// Kein Spotify-Login und kein Premium nötig: Spotify meldet sich selbst bei Windows an,
/// genau wie für das Medien-Popup an der Lautstärke.
/// </summary>
/// <remarks>
/// Alle Ereignisse kommen auf Hintergrund-Threads. <see cref="StateChanged"/> wird daher ebenfalls
/// auf einem Hintergrund-Thread ausgelöst; die UI muss selbst auf ihren Thread wechseln.
/// </remarks>
public sealed class SpotifyMediaService : IDisposable
{
    private static readonly TimeSpan CoalesceDelay = TimeSpan.FromMilliseconds(120);

    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private GsmtcManager? _manager;
    private GsmtcSession? _session;
    private int _refreshQueued;
    private int _reattachQueued;
    private string _cachedThumbnailKey = string.Empty;
    private byte[]? _cachedThumbnail;
    private bool _disposed;

    public MediaState State { get; private set; } = MediaState.Unavailable;

    public event EventHandler? StateChanged;

    public async Task StartAsync()
    {
        _manager = await GsmtcManager.RequestAsync();
        _manager.SessionsChanged += OnSessionsChanged;
        await RefreshAsync(reattach: true);
    }

    public Task TogglePlayPauseAsync() => RunCommandAsync(s => s.TryTogglePlayPauseAsync().AsTask(), "Play/Pause");

    public Task NextAsync() => RunCommandAsync(s => s.TrySkipNextAsync().AsTask(), "Weiter");

    public Task PreviousAsync() => RunCommandAsync(s => s.TrySkipPreviousAsync().AsTask(), "Zurück");

    public Task ToggleShuffleAsync()
    {
        var target = !(State.IsShuffleActive ?? false);
        return RunCommandAsync(s => s.TryChangeShuffleActiveAsync(target).AsTask(), "Zufallswiedergabe");
    }

    /// <summary>Aus → Liste → Titel → Aus (wie in Spotify).</summary>
    public Task CycleRepeatAsync()
    {
        var next = State.RepeatMode switch
        {
            MediaRepeatMode.None => MediaRepeatMode.List,
            MediaRepeatMode.List => MediaRepeatMode.Track,
            _ => MediaRepeatMode.None,
        };
        return RunCommandAsync(s => s.TryChangeAutoRepeatModeAsync((Windows.Media.MediaPlaybackAutoRepeatMode)next).AsTask(), "Wiederholen");
    }

    /// <summary>
    /// Startet Spotify bzw. holt das laufende Fenster nach vorne.
    /// Ein nacktes "spotify:" reicht dafür nicht: Läuft Spotify nicht, beendet sich der Protokoll-Aufruf ohne Fenster.
    /// Darum wird direkt die Spotify.exe gestartet (Pfad aus der Protokoll-Registrierung, sonst Standardpfade).
    /// </summary>
    public static void LaunchSpotify()
    {
        try
        {
            var exe = FindSpotifyExecutable();
            if (exe is not null)
            {
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) });
                Log.Info($"Spotify gestartet: {exe}");
                return;
            }

            // Microsoft-Store-Version ohne App-Ausführungsalias.
            Process.Start(new ProcessStartInfo("explorer.exe", @"shell:AppsFolder\SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify") { UseShellExecute = true });
            Log.Info("Spotify über den Store-App-Eintrag gestartet.");
        }
        catch (Exception ex)
        {
            Log.Warn("Spotify konnte nicht gestartet werden", ex);
        }
    }

    private static string? FindSpotifyExecutable()
    {
        // 1. Protokoll-Handler: "C:\…\Spotify.exe" --protocol-uri="%1"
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
            // weiter mit Standardpfaden
        }

        // 2. Desktop-Installer bzw. App-Ausführungsalias der Store-Version.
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
            if (!await command(session)) Log.Warn($"Spotify hat '{name}' abgelehnt.");
        }
        catch (Exception ex)
        {
            Log.Warn($"Befehl '{name}' fehlgeschlagen", ex);
        }

        QueueRefresh(reattach: false);
    }

    private void OnSessionsChanged(GsmtcManager sender, SessionsChangedEventArgs args) => QueueRefresh(reattach: true);

    private void OnMediaPropertiesChanged(GsmtcSession sender, MediaPropertiesChangedEventArgs args) => QueueRefresh(reattach: false);

    private void OnPlaybackInfoChanged(GsmtcSession sender, PlaybackInfoChangedEventArgs args) => QueueRefresh(reattach: false);

    private void OnTimelinePropertiesChanged(GsmtcSession sender, TimelinePropertiesChangedEventArgs args) => QueueRefresh(reattach: false);

    /// <summary>
    /// Spotify feuert bei einem Titelwechsel mehrere Ereignisse kurz hintereinander.
    /// Diese werden zu einer einzigen Aktualisierung zusammengefasst.
    /// </summary>
    private void QueueRefresh(bool reattach)
    {
        if (_disposed) return;
        if (reattach) Interlocked.Exchange(ref _reattachQueued, 1);
        if (Interlocked.Exchange(ref _refreshQueued, 1) == 1) return;

        _ = Task.Run(async () =>
        {
            await Task.Delay(CoalesceDelay);
            Interlocked.Exchange(ref _refreshQueued, 0);
            var doReattach = Interlocked.Exchange(ref _reattachQueued, 0) == 1;
            await RefreshAsync(doReattach);
        });
    }

    private async Task RefreshAsync(bool reattach)
    {
        if (_disposed || _manager is null) return;
        await _refreshLock.WaitAsync();
        try
        {
            if (reattach) AttachSession(FindSpotifySession(_manager));

            var newState = _session is null ? MediaState.Unavailable : await ReadStateAsync(_session);
            if (newState == State) return;

            State = newState;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            // Passiert z. B., wenn Spotify gerade beendet wird und die Sitzung schon weg ist.
            Log.Warn("Spotify-Status konnte nicht gelesen werden", ex);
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
            Log.Info(_session is null ? "Spotify-Sitzung beendet." : $"Spotify-Sitzung gefunden ({_session.SourceAppUserModelId}).");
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
            // Spotify liefert das Cover manchmal erst mit dem zweiten Ereignis. Nur cachen, wenn eins da war.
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
            Log.Warn("Spotify-Cover konnte nicht gelesen werden", ex);
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_manager is not null) _manager.SessionsChanged -= OnSessionsChanged;
        AttachSession(null);
        _refreshLock.Dispose();
    }
}
