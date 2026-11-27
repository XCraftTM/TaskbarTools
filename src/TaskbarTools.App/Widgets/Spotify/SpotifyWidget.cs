using Microsoft.UI.Xaml;
using TaskbarTools.Core.Diagnostics;
using TaskbarTools.Core.Media;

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
