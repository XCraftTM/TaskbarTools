namespace TaskbarTools.Core;

/// <summary>Zentrale Pfade für Einstellungen und Logs.</summary>
public static class AppPaths
{
    public const string AppName = "TaskbarTools";

    /// <summary>%AppData%\TaskbarTools (Einstellungen, roamt mit dem Profil).</summary>
    public static string ConfigDirectory { get; } = Ensure(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppName));

    /// <summary>%LocalAppData%\TaskbarTools\logs</summary>
    public static string LogDirectory { get; } = Ensure(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName, "logs"));

    private static string Ensure(string path)
    {
        Directory.CreateDirectory(path);
        return path;
    }
}
