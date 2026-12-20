using TaskbarTools.Core.Media;

namespace TaskbarTools.Core.Tests;

public class SpotifyMediaServiceTests
{
    [Theory]
    [InlineData("Spotify.exe", true, "Spotify")]
    [InlineData("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", true, "Spotify")]
    [InlineData("spotifast.exe", true, "Spotifast")]
    [InlineData("Spotifast", true, "Spotifast")]
    [InlineData("soloist.exe", true, "Soloist")]
    [InlineData("brave.exe", false, "Spotify")]
    [InlineData("", false, "Spotify")]
    [InlineData(null, false, "Spotify")]
    public void SessionIdMatching_RecognizesSpotifySpotifastAndSoloist(string? appId, bool expectedSupported, string expectedName)
    {
        Assert.Equal(expectedSupported, SpotifyMediaService.IsSupportedSessionId(appId));
        Assert.Equal(expectedName, SpotifyMediaService.PlayerNameFor(appId));
    }

    [Theory]
    [InlineData("playing\tTrack\tArtist\tAlbum\t1000\t2000\t50\toff\toff\thttps://art\tno\tDevice", false, MediaRepeatMode.None)]
    [InlineData("playing\tTrack\tArtist\tAlbum\t1000\t2000\t50\ton\tcontext\thttps://art\tyes\tDevice", true, MediaRepeatMode.List)]
    [InlineData("paused\tTrack\tArtist\tAlbum\t1000\t2000\t50\ton\ttrack\thttps://art\tyes\tDevice", true, MediaRepeatMode.Track)]
    public void TryParseSpotifastRaw_ExtractsShuffleAndRepeat(string line, bool expectedShuffle, MediaRepeatMode expectedRepeat)
    {
        Assert.True(SpotifyMediaService.TryParseSpotifastRaw(line, out var shuffle, out var repeat));
        Assert.Equal(expectedShuffle, shuffle);
        Assert.Equal(expectedRepeat, repeat);
    }

    [Fact]
    public void TryParseSpotifastRaw_RejectsInvalidInput()
    {
        Assert.False(SpotifyMediaService.TryParseSpotifastRaw(null, out _, out _));
        Assert.False(SpotifyMediaService.TryParseSpotifastRaw("too\tfew\tfields", out _, out _));
    }
}
