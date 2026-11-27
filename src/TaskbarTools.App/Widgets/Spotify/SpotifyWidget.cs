using Microsoft.UI.Xaml;
using TaskbarTools.Core.Diagnostics;
using TaskbarTools.Core.Media;
using Windows.ApplicationModel.DataTransfer;

namespace TaskbarTools.App.Widgets.Spotify;

/// <summary>Spotify: Cover, Titel/Interpret, Zurück / Play-Pause / Weiter.</summary>
public sealed class SpotifyWidget : ITaskbarWidget
{
    private readonly SpotifyMediaService _service = new();

    public SpotifyWidget() => _ = StartAsync();

    public string Id => "spotify";

    public string DisplayName => "Spotify";

    public double PreferredWidth => 300;

    public ushort Order => 10;

    public bool IsVisible => true;

    public event EventHandler? VisibilityChanged { add { } remove { } }

    public SpotifyMediaService Service => _service;

    public FrameworkElement CreateCompactView() => new SpotifyCompactView(_service);

    public FrameworkElement? CreateDetailView() => new SpotifyDetailView(_service);

    public IReadOnlyList<WidgetAction> GetActions()
    {
        var state = _service.State;
        var hasTitle = state.IsAvailable && !string.IsNullOrWhiteSpace(state.Title);
        return
        [
            WidgetAction.Create(state.IsAvailable ? "Spotify öffnen" : "Spotify starten", "", SpotifyMediaService.LaunchSpotify),
            WidgetAction.Separator,
            new("Zurück", "", _service.PreviousAsync, state.IsAvailable && state.CanGoPrevious),
            new(state.IsPlaying ? "Pause" : "Abspielen", state.IsPlaying ? "" : "", _service.TogglePlayPauseAsync, state.IsAvailable && state.CanPlayPause),
            new("Weiter", "", _service.NextAsync, state.IsAvailable && state.CanGoNext),
            WidgetAction.Separator,
            WidgetAction.Create("Titel kopieren", "", () => CopyTitle(state), hasTitle),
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

    private async Task StartAsync()
    {
        try
        {
            await _service.StartAsync();
        }
        catch (Exception ex)
        {
            Log.Error("Spotify-Dienst konnte nicht gestartet werden", ex);
        }
    }

    public void Dispose() => _service.Dispose();
}
