using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TaskbarTools.Core.Diagnostics;
using TaskbarTools.Core.Media;

namespace TaskbarTools.App.Widgets.Spotify;

public sealed partial class SpotifyCompactView : UserControl, IOrientationAware
{
    private const string PlayGlyph = "";
    private const string PauseGlyph = "";

    private readonly SpotifyMediaService _service;
    private DispatcherQueueTimer? _progressTimer;
    private string _shownThumbnailKey = string.Empty;
    private MediaState _state = MediaState.Unavailable;
    private bool _isLoaded;

    public SpotifyCompactView(SpotifyMediaService service)
    {
        _service = service;
        InitializeComponent();
    }

    public void ApplyOrientation(bool isVertical)
    {
        HorizontalLayout.Visibility = isVertical ? Visibility.Collapsed : Visibility.Visible;
        VerticalPlayPauseButton.Visibility = isVertical ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = true;
        _service.StateChanged += OnServiceStateChanged;

        _progressTimer = DispatcherQueue.CreateTimer();
        _progressTimer.Interval = TimeSpan.FromSeconds(1);
        _progressTimer.Tick += (_, _) => UpdateProgress();

        _ = ApplyStateSafeAsync(_service.State);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = false;
        _service.StateChanged -= OnServiceStateChanged;
        _progressTimer?.Stop();
        _progressTimer = null;
    }

    private void OnServiceStateChanged(object? sender, EventArgs e)
    {
        var state = _service.State;
        DispatcherQueue.TryEnqueue(() => _ = ApplyStateSafeAsync(state));
    }

    private async Task ApplyStateSafeAsync(MediaState state)
    {
        try
        {
            await ApplyStateAsync(state);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not update Spotify view", ex);
        }
    }

    private async Task ApplyStateAsync(MediaState state)
    {
        if (!_isLoaded) return;
        _state = state;

        if (!state.IsAvailable)
        {
            TitleText.Text = state.PlayerName;
            ArtistText.Text = "Not active";
            ToolTipService.SetToolTip(TrackInfoGrid, null);
        }
        else
        {
            TitleText.Text = string.IsNullOrWhiteSpace(state.Title) ? state.PlayerName : state.Title;
            ArtistText.Text = string.IsNullOrWhiteSpace(state.Artist) ? (state.IsPlaying ? "Playing" : "Paused") : state.Artist;
            var tooltip = string.Join(Environment.NewLine, new[] { state.Title, state.Artist, state.Album }.Where(s => !string.IsNullOrWhiteSpace(s)));
            ToolTipService.SetToolTip(TrackInfoGrid, string.IsNullOrEmpty(tooltip) ? null : tooltip);
        }

        var glyph = state.IsPlaying ? PauseGlyph : PlayGlyph;
        PlayPauseIcon.Glyph = glyph;
        VerticalPlayPauseIcon.Glyph = glyph;

        // Without a session, Play starts Spotify, so the button stays enabled.
        PlayPauseButton.IsEnabled = !state.IsAvailable || state.CanPlayPause;
        PreviousButton.IsEnabled = state.IsAvailable && state.CanGoPrevious;
        NextButton.IsEnabled = state.IsAvailable && state.CanGoNext;

        SyncProgressTimer(state);
        UpdateProgress();
        await UpdateCoverAsync(state);
    }

    private void SyncProgressTimer(MediaState state)
    {
        if (_progressTimer is null) return;
        var shouldRun = state.IsAvailable && state.IsPlaying && state.Duration > TimeSpan.Zero;
        if (shouldRun && !_progressTimer.IsRunning) _progressTimer.Start();
        else if (!shouldRun && _progressTimer.IsRunning) _progressTimer.Stop();
    }

    private void UpdateProgress()
    {
        if (!_isLoaded) return;
        var state = _state;
        if (!state.IsAvailable || state.Duration <= TimeSpan.Zero)
        {
            PositionBar.Visibility = Visibility.Collapsed;
            return;
        }

        PositionBar.Visibility = Visibility.Visible;
        var position = state.EstimatePosition(DateTimeOffset.Now);
        PositionBar.Value = Math.Clamp(position / state.Duration, 0, 1);
    }

    private async Task UpdateCoverAsync(MediaState state)
    {
        if (state.ThumbnailKey == _shownThumbnailKey) return;
        _shownThumbnailKey = state.ThumbnailKey;

        if (state.Thumbnail is not { Length: > 0 } bytes)
        {
            CoverImage.Source = null;
            CoverFallbackIcon.Visibility = Visibility.Visible;
            return;
        }

        try
        {
            var bitmap = await CoverLoader.LoadAsync(bytes, decodeWidth: 64);

            // A different track may have started or the view may have been unloaded in the meantime.
            if (!_isLoaded || _shownThumbnailKey != state.ThumbnailKey) return;
            CoverImage.Source = bitmap;
            CoverFallbackIcon.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            Log.Warn("Could not display cover", ex);
            if (!_isLoaded) return;
            CoverImage.Source = null;
            CoverFallbackIcon.Visibility = Visibility.Visible;
        }
    }

    private void OnPlayPauseClick(object sender, RoutedEventArgs e) => _ = _service.TogglePlayPauseAsync();

    private void OnPreviousClick(object sender, RoutedEventArgs e) => _ = _service.PreviousAsync();

    private void OnNextClick(object sender, RoutedEventArgs e) => _ = _service.NextAsync();
}
