using System.Diagnostics;
using TaskbarTools.Core.Diagnostics;

namespace TaskbarTools.App;

/// <summary>Öffnet Ordner, Dateien und URIs mit der Standard-App.</summary>
internal static class ShellLauncher
{
    public static void OpenFolder(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn($"Ordner konnte nicht geöffnet werden: {path}", ex);
        }
    }
}
