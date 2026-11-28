using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Win32;
using TaskbarTools.Core.Diagnostics;

namespace TaskbarTools.Core.Toggles;

/// <summary>
/// Windows Update pausieren (7 Tage) bzw. fortsetzen – dieselben Werte, die die Einstellungen-App setzt.
/// Lesen geht ohne Admin; Schreiben (HKLM) startet TaskbarTools kurz mit Admin-Rechten (UAC-Abfrage).
/// </summary>
internal sealed class WindowsUpdatePauseToggle : QuickToggle
{
    public override QuickToggleKind Kind => QuickToggleKind.WindowsUpdatePause;

    public override string Name => "Updates pausieren";

    public override string Description => $"Windows Update für {WindowsUpdatePause.PauseDays} Tage pausieren (Admin-Bestätigung)";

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
            Log.Info("Windows Update: Admin-Bestätigung abgelehnt.");
            return false;
        }
    }
}

/// <summary>Liest und schreibt die Pause-Werte von Windows Update.</summary>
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
    /// Wird vom mit Admin-Rechten gestarteten TaskbarTools aufgerufen (Argument <see cref="PauseArgument"/>
    /// bzw. <see cref="ResumeArgument"/>). Gibt den Exit-Code zurück.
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
                Log.Info($"Windows Update pausiert bis {end}.");
            }
            else
            {
                foreach (var name in ValueNames) key.DeleteValue(name, throwOnMissingValue: false);
                Log.Info("Windows Update fortgesetzt.");
            }
            return 0;
        }
        catch (Exception ex)
        {
            Log.Error("Windows Update: Pause konnte nicht gesetzt werden", ex);
            return 1;
        }
    }
}
