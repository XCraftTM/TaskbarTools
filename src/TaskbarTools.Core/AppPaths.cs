namespace TaskbarTools.Core;

/// <summary>Central paths for settings and logs.</summary>
public static class AppPaths
{
    public const string AppName = "TaskbarTools";

    /// <summary>%AppData%\TaskbarTools (settings, roams with the profile).</summary>
    public static string ConfigDirectory { get; } = Ensure(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppName));

    /// <summary>%LocalAppData%\TaskbarTools\logs</summary>
    public static string LogDirectory { get; } = Ensure(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName, "logs"));

    private static string Ensure(string path)
    {
        Directory.CreateDirectory(path);
        return path;
    }
}
