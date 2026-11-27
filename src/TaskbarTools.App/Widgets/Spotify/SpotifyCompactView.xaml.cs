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
        _service.StateChanged += OnServiceStateChanged;

        _progressTimer = DispatcherQueue.CreateTimer();
        _progressTimer.Interval = TimeSpan.FromSeconds(1);
        _progressTimer.Tick += (_, _) => UpdateProgress();
        _progressTimer.Start();

        _ = ApplyStateAsync(_service.State);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _service.StateChanged -= OnServiceStateChanged;
        _progressTimer?.Stop();
        _progressTimer = null;
    }

    private void OnServiceStateChanged(object? sender, EventArgs e)
    {
        var state = _service.State;
        DispatcherQueue.TryEnqueue(() => _ = ApplyStateAsync(state));
    }

    private async Task ApplyStateAsync(MediaState state)
    {
        _state = state;

        if (!state.IsAvailable)
        {
            TitleText.Text = "Spotify";
            ArtistText.Text = "Nicht aktiv";
            ToolTipService.SetToolTip(TitleText.Parent as FrameworkElement, null);
        }
        else
        {
            TitleText.Text = string.IsNullOrWhiteSpace(state.Title) ? "Spotify" : state.Title;
            ArtistText.Text = string.IsNullOrWhiteSpace(state.Artist) ? (state.IsPlaying ? "Spielt" : "Pausiert") : state.Artist;
            var tooltip = string.Join(Environment.NewLine, new[] { state.Title, state.Artist, state.Album }.Where(s => !string.IsNullOrWhiteSpace(s)));
            ToolTipService.SetToolTip(TitleText.Parent as FrameworkElement, string.IsNullOrEmpty(tooltip) ? null : tooltip);
        }

        var glyph = state.IsPlaying ? PauseGlyph : PlayGlyph;
        PlayPauseIcon.Glyph = glyph;
        VerticalPlayPauseIcon.Glyph = glyph;

        // Ohne Sitzung startet Play Spotify, deshalb bleibt der Knopf dann aktiv.
        PlayPauseButton.IsEnabled = !state.IsAvailable || state.CanPlayPause;
        PreviousButton.IsEnabled = state.IsAvailable && state.CanGoPrevious;
        NextButton.IsEnabled = state.IsAvailable && state.CanGoNext;

        UpdateProgress();
        await UpdateCoverAsync(state);
    }

    private void UpdateProgress()
    {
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

            // Inzwischen kann schon ein anderer Titel da sein.
            if (_shownThumbnailKey != state.ThumbnailKey) return;
            CoverImage.Source = bitmap;
            CoverFallbackIcon.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            Log.Warn("Cover konnte nicht angezeigt werden", ex);
            CoverImage.Source = null;
            CoverFallbackIcon.Visibility = Visibility.Visible;
        }
    }

    private void OnPlayPauseClick(object sender, RoutedEventArgs e) => _ = _service.TogglePlayPauseAsync();

    private void OnPreviousClick(object sender, RoutedEventArgs e) => _ = _service.PreviousAsync();

    private void OnNextClick(object sender, RoutedEventArgs e) => _ = _service.NextAsync();
}
