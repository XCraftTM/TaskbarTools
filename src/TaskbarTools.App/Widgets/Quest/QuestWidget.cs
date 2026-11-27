using System.Diagnostics;
using Microsoft.UI.Xaml;
using TaskbarTools.Core.Adb;
using TaskbarTools.Core.Diagnostics;
using TaskbarTools.Core.Quest;
using TaskbarTools.Core.Settings;
using Windows.ApplicationModel.DataTransfer;

namespace TaskbarTools.App.Widgets.Quest;

/// <summary>Meta Quest: Akku, Restladezeit, automatisches Wireless ADB. Nur sichtbar, solange die Quest verbunden ist.</summary>
public sealed class QuestWidget : ITaskbarWidget
{
    private readonly SettingsStore _settings;
    private readonly AdbClient _adb;
    private bool _isVisible;

    public QuestWidget(AdbClient adb, SettingsStore settings)
    {
        _adb = adb;
        _settings = settings;
        Service = new QuestService(adb, settings);
        Service.StateChanged += OnStateChanged;
    }

    public QuestService Service { get; }

    public string Id => "quest";

    public string DisplayName => "Quest";

    public double PreferredWidth => 92;

    public ushort Order => 30;

    public bool IsVisible => _isVisible;

    public event EventHandler? VisibilityChanged;

    public void Start() => Service.Start();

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
            psi.Environment["ADB"] = _adb.AdbPath;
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

    private void OnStateChanged(object? sender, EventArgs e)
    {
        var state = Service.State;
        var visible = state.IsConnected || state.IsUnauthorized || state.Wireless == WirelessAdbStatus.Working;
        if (visible == _isVisible) return;
        _isVisible = visible;
        VisibilityChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        Service.StateChanged -= OnStateChanged;
        Service.Dispose();
    }
}
