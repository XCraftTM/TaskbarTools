namespace TaskbarTools.Core.Media;

/// <summary>Wiederholungsmodus (gleiche Werte wie Windows.Media.MediaPlaybackAutoRepeatMode).</summary>
public enum MediaRepeatMode
{
    None = 0,
    Track = 1,
    List = 2,
}

/// <summary>Momentaufnahme einer Mediensitzung (z. B. Spotify).</summary>
public sealed record MediaState
{
    public static MediaState Unavailable { get; } = new();

    /// <summary>Ob überhaupt eine passende Sitzung existiert (App läuft und hat sich bei Windows angemeldet).</summary>
    public bool IsAvailable { get; init; }

    public string Title { get; init; } = string.Empty;

    public string Artist { get; init; } = string.Empty;

    public string Album { get; init; } = string.Empty;

    public bool IsPlaying { get; init; }

    public bool CanPlayPause { get; init; }

    public bool CanGoNext { get; init; }

    public bool CanGoPrevious { get; init; }

    public bool CanShuffle { get; init; }

    /// <summary>null, wenn die App den Zufallsmodus nicht meldet.</summary>
    public bool? IsShuffleActive { get; init; }

    public bool CanRepeat { get; init; }

    public MediaRepeatMode RepeatMode { get; init; }

    /// <summary>Cover als Bilddaten (PNG/JPEG), null wenn keins vorhanden.</summary>
    public byte[]? Thumbnail { get; init; }

    /// <summary>Schlüssel, der sich nur bei einem neuen Cover ändert (spart unnötiges Neuladen in der UI).</summary>
    public string ThumbnailKey { get; init; } = string.Empty;

    public TimeSpan Position { get; init; }

    public TimeSpan Duration { get; init; }

    /// <summary>Zeitpunkt, zu dem <see cref="Position"/> galt. Zum Hochrechnen der Position beim Abspielen.</summary>
    public DateTimeOffset PositionUpdatedAt { get; init; }

    /// <summary>Hochgerechnete aktuelle Position.</summary>
    public TimeSpan EstimatePosition(DateTimeOffset now)
    {
        if (!IsPlaying || PositionUpdatedAt == default) return Position;
        var estimated = Position + (now - PositionUpdatedAt);
        if (estimated < TimeSpan.Zero) return TimeSpan.Zero;
        return Duration > TimeSpan.Zero && estimated > Duration ? Duration : estimated;
    }
}
