using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Win32;
using TaskbarTools.Core.Diagnostics;

namespace TaskbarTools.Core.Toggles;

/// <summary>
/// Pauses (7 days) or resumes Windows Update – the same values the Settings app sets.
/// Reading works without admin rights; writing (HKLM) briefly starts TaskbarTools elevated (UAC prompt).
/// </summary>
internal sealed class WindowsUpdatePauseToggle : QuickToggle
{
    public override QuickToggleKind Kind => QuickToggleKind.WindowsUpdatePause;

    public override string Name => "Pause updates";

    public override string Description => $"Pause Windows Update for {WindowsUpdatePause.PauseDays} days";

    public override string Glyph => "";

    public override bool RequiresElevation => true;

    protected override Task<bool?> ReadAsync() => Task.FromResult<bool?>(WindowsUpdatePause.IsPaused());

    protected override async Task<bool> WriteAsync(bool on)
    {
        var exe = Environment.ProcessPath;
        if (exe is null) return false;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(exe, on ? WindowsUpdatePause.PauseArgument : WindowsUpdatePause.ResumeArgument)
            {
                UseShellExecute = true,
                Verb = "runas",
            });
            if (process is null) return false;
            await process.WaitForExitAsync();
            return process.ExitCode == 0;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            Log.Info("Windows Update: admin confirmation declined.");
            return false;
        }
    }
}

/// <summary>Reads and writes the Windows Update pause values.</summary>
public static class WindowsUpdatePause
{
    public const int PauseDays = 7;
    public const string PauseArgument = "--windows-update-pause";
    public const string ResumeArgument = "--windows-update-resume";

    private const string SettingsKey = @"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings";

    private static readonly string[] ValueNames =
    [
        "PauseUpdatesStartTime", "PauseUpdatesExpiryTime",
        "PauseFeatureUpdatesStartTime", "PauseFeatureUpdatesEndTime",
        "PauseQualityUpdatesStartTime", "PauseQualityUpdatesEndTime",
    ];

    public static bool IsPaused()
    {
        using var key = Registry.LocalMachine.OpenSubKey(SettingsKey);
        return key?.GetValue("PauseUpdatesExpiryTime") is string expiry
               && DateTime.TryParse(expiry, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var until)
               && until > DateTime.UtcNow;
    }

    /// <summary>
    /// Called by the elevated TaskbarTools instance (argument <see cref="PauseArgument"/>
    /// or <see cref="ResumeArgument"/>). Returns the exit code.
    /// </summary>
    public static int Apply(bool pause)
    {
        try
        {
            using var key = Registry.LocalMachine.CreateSubKey(SettingsKey, writable: true);
            if (pause)
            {
                var now = DateTime.UtcNow;
                var start = now.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                var end = now.AddDays(PauseDays).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                key.SetValue("PauseUpdatesStartTime", start);
                key.SetValue("PauseUpdatesExpiryTime", end);
                key.SetValue("PauseFeatureUpdatesStartTime", start);
                key.SetValue("PauseFeatureUpdatesEndTime", end);
                key.SetValue("PauseQualityUpdatesStartTime", start);
                key.SetValue("PauseQualityUpdatesEndTime", end);
                Log.Info($"Windows Update paused until {end}.");
            }
            else
            {
                foreach (var name in ValueNames) key.DeleteValue(name, throwOnMissingValue: false);
                Log.Info("Windows Update resumed.");
            }
            return 0;
        }
        catch (Exception ex)
        {
            Log.Error("Windows Update: could not set pause", ex);
            return 1;
        }
    }
}
