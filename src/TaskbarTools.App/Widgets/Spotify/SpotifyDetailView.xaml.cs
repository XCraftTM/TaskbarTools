using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TaskbarTools.Core.Diagnostics;
using TaskbarTools.Core.Media;

namespace TaskbarTools.App.Widgets.Spotify;

/// <summary>Left-click popup for Spotify: large cover, time, all control buttons.</summary>
public sealed partial class SpotifyDetailView : UserControl
{
    private readonly SpotifyMediaService _service;
    private DispatcherQueueTimer? _timer;
    private MediaState _state = MediaState.Unavailable;
    private string _shownThumbnailKey = "\0"; // forces the first load
    private bool _isLoaded;

    public SpotifyDetailView(SpotifyMediaService service)
    {
        _service = service;
        InitializeComponent();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = true;
        _service.StateChanged += OnServiceStateChanged;
        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(500);
        _timer.Tick += (_, _) => UpdateProgress();
        _ = ApplyStateSafeAsync(_service.State);
        // Pull fresh shuffle/repeat state (e.g. changed directly inside Spotifast, which does not raise SMTC events).
        _ = _service.RefreshNowAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = false;
        _service.StateChanged -= OnServiceStateChanged;
        _timer?.Stop();
        _timer = null;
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
            Log.Warn("Could not update Spotify detail view", ex);
        }
    }

    private async Task ApplyStateAsync(MediaState state)
    {
        if (!_isLoaded) return;
        _state = state;
        PlayingPanel.Visibility = state.IsAvailable ? Visibility.Visible : Visibility.Collapsed;
        IdlePanel.Visibility = state.IsAvailable ? Visibility.Collapsed : Visibility.Visible;
        IdleStatusText.Text = $"{state.PlayerName} is not active";
        LaunchButton.Content = $"Start {state.PlayerName}";
        SyncTimer(state);
        if (!state.IsAvailable) return;

        TitleText.Text = string.IsNullOrWhiteSpace(state.Title) ? "Unknown title" : state.Title;
        ArtistText.Text = state.Artist;
        AlbumText.Text = state.Album;

        PlayPauseIcon.Glyph = state.IsPlaying ? "" : "";
        PlayPauseButton.IsEnabled = state.CanPlayPause;
        PreviousButton.IsEnabled = state.CanGoPrevious;
        NextButton.IsEnabled = state.CanGoNext;

        ShuffleButton.IsEnabled = state.CanShuffle;
        SetActive(ShuffleIcon, state.IsShuffleActive == true);

        RepeatButton.IsEnabled = state.CanRepeat;
        RepeatIcon.Glyph = state.RepeatMode == MediaRepeatMode.Track ? "" : "";
        SetActive(RepeatIcon, state.RepeatMode != MediaRepeatMode.None);
        ToolTipService.SetToolTip(RepeatButton, state.RepeatMode switch
        {
            MediaRepeatMode.List => "Repeat: list",
            MediaRepeatMode.Track => "Repeat: track",
            _ => "Repeat: off",
        });

        UpdateProgress();
        await UpdateCoverAsync(state);
    }

    private void SyncTimer(MediaState state)
    {
        if (_timer is null) return;
        var shouldRun = state.IsAvailable && state.IsPlaying;
        if (shouldRun && !_timer.IsRunning) _timer.Start();
        else if (!shouldRun && _timer.IsRunning) _timer.Stop();
    }

    private void SetActive(FontIcon icon, bool active)
    {
        if (active && Application.Current.Resources.TryGetValue("SystemAccentColor", out var accent) && accent is Windows.UI.Color color)
        {
            icon.Foreground = new SolidColorBrush(color);
        }
        else
        {
            icon.ClearValue(IconElement.ForegroundProperty);
        }
    }

    private void UpdateProgress()
    {
        if (!_isLoaded) return;
        var state = _state;
        if (!state.IsAvailable) return;

        var duration = state.Duration > TimeSpan.Zero ? state.Duration : TimeSpan.Zero;
        var position = state.EstimatePosition(DateTimeOffset.Now);
        PositionText.Text = CoverLoader.FormatTime(position);
        DurationText.Text = CoverLoader.FormatTime(duration);
        PositionBar.Value = duration > TimeSpan.Zero ? Math.Clamp(position / duration, 0, 1) : 0;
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
            var bitmap = await CoverLoader.LoadAsync(bytes, decodeWidth: 192);
            if (!_isLoaded || _shownThumbnailKey != state.ThumbnailKey) return;
            CoverImage.Source = bitmap;
            CoverFallbackIcon.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            Log.Warn("Could not display cover", ex);
        }
    }

    private void OnShuffleClick(object sender, RoutedEventArgs e) => _ = _service.ToggleShuffleAsync();

    private void OnRepeatClick(object sender, RoutedEventArgs e) => _ = _service.CycleRepeatAsync();

    private void OnPlayPauseClick(object sender, RoutedEventArgs e) => _ = _service.TogglePlayPauseAsync();

    private void OnPreviousClick(object sender, RoutedEventArgs e) => _ = _service.PreviousAsync();

    private void OnNextClick(object sender, RoutedEventArgs e) => _ = _service.NextAsync();

    private void OnLaunchClick(object sender, RoutedEventArgs e) => _service.LaunchPlayer();
}
