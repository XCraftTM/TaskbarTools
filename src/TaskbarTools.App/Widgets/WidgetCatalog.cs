using TaskbarTools.App.Widgets.Battery;
using TaskbarTools.App.Widgets.Quest;
using TaskbarTools.App.Widgets.Spotify;
using TaskbarTools.App.Widgets.Toggle;
using TaskbarTools.Core.Settings;
using TaskbarTools.Core.Toggles;

namespace TaskbarTools.App.Widgets;

/// <summary>Ein Widget-Typ, den man im Editor hinzufügen kann.</summary>
public sealed record WidgetTypeInfo(string Type, string Name, string Glyph, string Description, WidgetPlacement DefaultPlacement);

/// <summary>Erzeugt Widgets aus ihren Einstellungen und liefert Namen/Symbole für den Editor.</summary>
public static class WidgetCatalog
{
    public static IReadOnlyList<WidgetTypeInfo> Types { get; } =
    [
        new(WidgetTypes.Spotify, "Spotify", "", "Titel, Cover und Steuerung", WidgetPlacement.Left),
        new(WidgetTypes.Battery, "Geräte-Akku", "", "Akku eines Bluetooth-Geräts (Kopfhörer, Maus, Tastatur, …)", WidgetPlacement.Left),
        new(WidgetTypes.Quest, "Meta Quest", "", "Akku, Restladezeit, Wireless ADB", WidgetPlacement.Left),
        new(WidgetTypes.Toggle, "Schnellschalter", "", "Ein Knopf für eine Windows-Einstellung", WidgetPlacement.NextToTray),
    ];

    public static WidgetTypeInfo? GetType(string type) => Types.FirstOrDefault(t => t.Type == type);

    /// <summary>Erzeugt das Widget oder null, wenn der Typ hier nicht verfügbar ist (z. B. Quest ohne adb).</summary>
    public static ITaskbarWidget? Create(WidgetInstanceSettings instance, WidgetServices services) => instance.Type switch
    {
        WidgetTypes.Spotify => new SpotifyWidget(instance.Id, services.Spotify),
        WidgetTypes.Battery => new DeviceBatteryWidget(instance, services),
        WidgetTypes.Quest when services.Quest is not null => new QuestWidget(instance.Id, services.Quest, services.Settings),
        WidgetTypes.Toggle when ParseToggle(instance) is { } kind => new QuickToggleWidget(instance.Id, services.Toggles.Get(kind)),
        _ => null,
    };

    /// <summary>Anzeigename einer Instanz, z. B. "Akku: JBL Tune 770NC" oder "Schalter: Dunkler Modus".</summary>
    public static string Describe(WidgetInstanceSettings instance, WidgetServices services) => instance.Type switch
    {
        WidgetTypes.Battery => instance.Get("device") is { } address && services.Bluetooth.Find(address) is { } device
            ? device.Name
            : instance.Get("device") is null
                ? services.Bluetooth.ResolveAutomatic() is { } auto ? $"Auto: {auto.Name}" : "Akku (automatisch)"
                : "Akku (Gerät nicht gefunden)",
        WidgetTypes.Toggle => ParseToggle(instance) is { } kind ? QuickToggleService.Catalog.First(t => t.Kind == kind).Name : "Schalter",
        WidgetTypes.Quest when services.Quest is null => "Meta Quest (adb fehlt)",
        _ => GetType(instance.Type)?.Name ?? instance.Type,
    };

    /// <summary>Symbol einer Instanz für den Editor.</summary>
    public static string Glyph(WidgetInstanceSettings instance, WidgetServices services) => instance.Type switch
    {
        WidgetTypes.Battery => instance.Get("device") is { } address && services.Bluetooth.Find(address) is { } device
            ? DeviceGlyphs.For(device.Kind)
            : DeviceGlyphs.For(Core.Bluetooth.DeviceKind.Headphones),
        WidgetTypes.Toggle => ParseToggle(instance) is { } kind ? QuickToggleService.Catalog.First(t => t.Kind == kind).Glyph : "",
        _ => GetType(instance.Type)?.Glyph ?? "",
    };

    public static QuickToggleKind? ParseToggle(WidgetInstanceSettings instance) =>
        Enum.TryParse<QuickToggleKind>(instance.Get("toggle"), out var kind) ? kind : null;
}
