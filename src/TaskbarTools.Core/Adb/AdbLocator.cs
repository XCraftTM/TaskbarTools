namespace TaskbarTools.Core.Adb;

/// <summary>Sucht eine vorhandene adb.exe.</summary>
public static class AdbLocator
{
    /// <summary>
    /// Reihenfolge: eingestellter Pfad → PATH → winget (Google.PlatformTools) → Android SDK.
    /// </summary>
    public static string? Find(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath) && File.Exists(configuredPath)) return configuredPath;

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir.Trim('"'), "adb.exe");
            if (File.Exists(candidate)) return candidate;
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        var wingetPackages = Path.Combine(localAppData, "Microsoft", "WinGet", "Packages");
        if (Directory.Exists(wingetPackages))
        {
            foreach (var package in Directory.EnumerateDirectories(wingetPackages, "Google.PlatformTools*"))
            {
                var candidate = Path.Combine(package, "platform-tools", "adb.exe");
                if (File.Exists(candidate)) return candidate;
            }
        }

        var sdk = Path.Combine(localAppData, "Android", "Sdk", "platform-tools", "adb.exe");
        return File.Exists(sdk) ? sdk : null;
    }
}
