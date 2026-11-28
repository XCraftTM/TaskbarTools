using System.Diagnostics;
using TaskbarTools.Core.Diagnostics;

namespace TaskbarTools.App;

/// <summary>Opens folders, files and URIs with the default app.</summary>
internal static class ShellLauncher
{
    /// <summary>
    /// Opens a folder in Explorer – directly via ShellExecute on the path (like a double-click).
    /// The earlier approach "explorer.exe \"path\"" reported "The path is not available" when run from TaskbarTools.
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
            Log.Warn($"Could not open folder: {path}", ex);
        }
    }
}
