using Microsoft.UI.Xaml;
using TaskbarTools.Core.Media;
using Windows.ApplicationModel.DataTransfer;

namespace TaskbarTools.App.Widgets.Spotify;

/// <summary>Spotify: cover, title/artist, previous / play-pause / next.</summary>
/// <remarks>The service is owned by the app and shared by all Spotify widgets.</remarks>
public sealed class SpotifyWidget(string id, SpotifyMediaService service) : ITaskbarWidget
{
    private readonly SpotifyMediaService _service = service;

    public string Id => id;

    public string DisplayName => "Spotify";

    public double PreferredWidth => 300;

    public bool IsVisible => true;

    public event EventHandler? VisibilityChanged { add { } remove { } }

    public SpotifyMediaService Service => _service;

    public FrameworkElement CreateCompactView() => new SpotifyCompactView(_service);

    public FrameworkElement? CreateDetailView() => new SpotifyDetailView(_service);

    public IReadOnlyList<WidgetAction> GetActions()
    {
        var state = _service.State;
        var player = state.PlayerName;
        var hasTitle = state.IsAvailable && !string.IsNullOrWhiteSpace(state.Title);
        return (WidgetAction[])
        [
            WidgetAction.Create(state.IsAvailable ? $"Open {player}" : $"Start {player}", "", _service.LaunchPlayer),
            WidgetAction.Separator,
            new("Previous", "", _service.PreviousAsync, state.IsAvailable && state.CanGoPrevious),
            new(state.IsPlaying ? "Pause" : "Play", state.IsPlaying ? "" : "", _service.TogglePlayPauseAsync, state.IsAvailable && state.CanPlayPause),
            new("Next", "", _service.NextAsync, state.IsAvailable && state.CanGoNext),
            WidgetAction.Separator,
            WidgetAction.Create("Copy title", "", () => CopyTitle(state), hasTitle),
        ];
    }

    private static void CopyTitle(MediaState state)
    {
        var text = string.IsNullOrWhiteSpace(state.Artist) ? state.Title : $"{state.Artist} – {state.Title}";
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
        Clipboard.Flush();
    }

    public void Dispose() { }
}
