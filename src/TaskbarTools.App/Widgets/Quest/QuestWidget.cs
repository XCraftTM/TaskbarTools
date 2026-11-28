using System.Diagnostics;
using Microsoft.UI.Xaml;
using TaskbarTools.Core.Diagnostics;
using TaskbarTools.Core.Quest;
using TaskbarTools.Core.Settings;
using Windows.ApplicationModel.DataTransfer;

namespace TaskbarTools.App.Widgets.Quest;

/// <summary>Meta Quest: Akku, Restladezeit, automatisches Wireless ADB. Nur sichtbar, solange die Quest verbunden ist.</summary>
/// <remarks>Der <see cref="QuestService"/> gehört der App und läuft auch ohne Widget weiter (Wireless ADB).</remarks>
public sealed class QuestWidget : ITaskbarWidget
{
    private readonly SettingsStore _settings;
    private readonly string _id;
    private bool _isVisible;

    public QuestWidget(string id, QuestService service, SettingsStore settings)
    {
        _id = id;
        _settings = settings;
        Service = service;
        Service.StateChanged += OnStateChanged;
        _isVisible = ShouldBeVisible(Service.State);
    }

    public QuestService Service { get; }

    public string Id => _id;

    public string DisplayName => "Quest";

    public double PreferredWidth => 92;

    public bool IsVisible => _isVisible;

    public event EventHandler? VisibilityChanged;

    public FrameworkElement CreateCompactView() => new QuestCompactView(Service);

    public FrameworkElement? CreateDetailView() => new QuestDetailView(Service);

    public IReadOnlyList<WidgetAction> GetActions()
    {
        var state = Service.State;
        var scrcpy = FindScrcpy();
        var actions = new List<WidgetAction>
        {
            new("Wireless ADB jetzt aktivieren", "", Service.EnableWirelessAsync, state.ViaUsb && !state.ViaWireless && state.Wireless != WirelessAdbStatus.Working),
            new("WLAN-Verbindung trennen", "", Service.DisconnectWirelessAsync, state.ViaWireless),
            WidgetAction.Create("IP-Adresse kopieren", "", () => CopyText($"{state.IpAddress}:{QuestService.WirelessPort}"), state.IpAddress is not null),
        };

        if (scrcpy is not null)
        {
            actions.Add(WidgetAction.Create("Bildschirm spiegeln (scrcpy)", "", () => StartScrcpy(scrcpy), Service.ActiveSerial is not null));
        }

        actions.Add(WidgetAction.Separator);
        actions.Add(WidgetAction.Create("Wireless ADB automatisch beim Anstecken", string.Empty,
            () => _settings.Update(s => s.AutoWirelessAdb = !s.AutoWirelessAdb), isChecked: _settings.Current.AutoWirelessAdb));
        return actions;
    }

    private void StartScrcpy(string path)
    {
        var serial = Service.ActiveSerial;
        if (serial is null) return;
        try
        {
            var psi = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add("-s");
            psi.ArgumentList.Add(serial);
            // scrcpy soll dieselbe adb.exe benutzen, sonst kollidieren die Server-Versionen.
            psi.Environment["ADB"] = Service.AdbPath;
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            Log.Warn("scrcpy konnte nicht gestartet werden", ex);
        }
    }

    private static string? FindScrcpy()
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir.Trim('"'), "scrcpy.exe");
            if (File.Exists(candidate)) return candidate;
        }

        var winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Packages");
        if (!Directory.Exists(winget)) return null;
        return Directory.EnumerateDirectories(winget, "Genymobile.scrcpy*")
            .SelectMany(d => Directory.EnumerateFiles(d, "scrcpy.exe", SearchOption.AllDirectories))
            .FirstOrDefault();
    }

    private static void CopyText(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
        Clipboard.Flush();
    }

    private static bool ShouldBeVisible(QuestState state) =>
        state.IsConnected || state.IsUnauthorized || state.Wireless == WirelessAdbStatus.Working;

    private void OnStateChanged(object? sender, EventArgs e)
    {
        var visible = ShouldBeVisible(Service.State);
        if (visible == _isVisible) return;
        _isVisible = visible;
        VisibilityChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose() => Service.StateChanged -= OnStateChanged;
}
