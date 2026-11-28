using System.Diagnostics;
using TaskbarTools.Core.Diagnostics;

namespace TaskbarTools.App;

/// <summary>Öffnet Ordner, Dateien und URIs mit der Standard-App.</summary>
internal static class ShellLauncher
{
    /// <summary>
    /// Öffnet einen Ordner im Explorer – direkt per ShellExecute auf den Pfad (wie ein Doppelklick).
    /// Der frühere Weg "explorer.exe \"pfad\"" meldete aus TaskbarTools heraus "Der Pfad ist nicht verfügbar".
    /// </summary>
    public static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo
            {
                FileName = Path.TrimEndingDirectorySeparator(path),
                UseShellExecute = true,
                Verb = "open",
            });
        }
        catch (Exception ex)
        {
            Log.Warn($"Ordner konnte nicht geöffnet werden: {path}", ex);
        }
    }
}
