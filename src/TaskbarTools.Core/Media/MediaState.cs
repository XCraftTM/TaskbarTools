namespace TaskbarTools.Core.Media;

/// <summary>Repeat mode (same values as Windows.Media.MediaPlaybackAutoRepeatMode).</summary>
public enum MediaRepeatMode
{
    None = 0,
    Track = 1,
    List = 2,
}

/// <summary>Snapshot of a media session (e.g. Spotify).</summary>
public sealed record MediaState
{
    public static MediaState Unavailable { get; } = new();

    /// <summary>Whether a matching session exists at all (the app is running and has registered with Windows).</summary>
    public bool IsAvailable { get; init; }

    /// <summary>Display name of the active (or preferred) player, e.g. "Spotify", "Spotifast" or "Soloist".</summary>
    public string PlayerName { get; init; } = "Spotify";

    public string Title { get; init; } = string.Empty;

    public string Artist { get; init; } = string.Empty;

    public string Album { get; init; } = string.Empty;

    public bool IsPlaying { get; init; }

    public bool CanPlayPause { get; init; }

    public bool CanGoNext { get; init; }

    public bool CanGoPrevious { get; init; }

    public bool CanShuffle { get; init; }

    /// <summary>null if the app doesn't report the shuffle state.</summary>
    public bool? IsShuffleActive { get; init; }

    public bool CanRepeat { get; init; }

    public MediaRepeatMode RepeatMode { get; init; }

    /// <summary>Cover art as image data (PNG/JPEG), null if there is none.</summary>
    public byte[]? Thumbnail { get; init; }

    /// <summary>Key that only changes with new cover art (avoids needless reloading in the UI).</summary>
    public string ThumbnailKey { get; init; } = string.Empty;

    public TimeSpan Position { get; init; }

    public TimeSpan Duration { get; init; }

    /// <summary>Time at which <see cref="Position"/> was valid. Used to extrapolate the position during playback.</summary>
    public DateTimeOffset PositionUpdatedAt { get; init; }

    /// <summary>Extrapolated current position.</summary>
    public TimeSpan EstimatePosition(DateTimeOffset now)
    {
        if (!IsPlaying || PositionUpdatedAt == default) return Position;
        var estimated = Position + (now - PositionUpdatedAt);
        if (estimated < TimeSpan.Zero) return TimeSpan.Zero;
        return Duration > TimeSpan.Zero && estimated > Duration ? Duration : estimated;
    }
}
