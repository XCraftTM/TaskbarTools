using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace TaskbarTools.App.Widgets.Spotify;

/// <summary>Wandelt Cover-Bytes in ein Bild für XAML um (muss auf dem UI-Thread laufen).</summary>
internal static class CoverLoader
{
    /// <param name="decodeWidth">Dekodierbreite in DIP. Doppelt so groß wie angezeigt, damit es bei hoher Skalierung scharf bleibt.</param>
    public static async Task<BitmapImage> LoadAsync(byte[] bytes, int decodeWidth)
    {
        var bitmap = new BitmapImage { DecodePixelWidth = decodeWidth, DecodePixelType = DecodePixelType.Logical };
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(bytes.AsBuffer());
        stream.Seek(0);
        await bitmap.SetSourceAsync(stream);
        return bitmap;
    }

    public static string FormatTime(TimeSpan time) =>
        time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");
}
