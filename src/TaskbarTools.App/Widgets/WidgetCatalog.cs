using TaskbarTools.App.Widgets.Battery;
using TaskbarTools.App.Widgets.Quest;
using TaskbarTools.App.Widgets.Spotify;
using TaskbarTools.App.Widgets.Toggle;
using TaskbarTools.Core.Settings;
using TaskbarTools.Core.Toggles;

namespace TaskbarTools.App.Widgets;

/// <summary>A widget type that can be added in the editor.</summary>
public sealed record WidgetTypeInfo(string Type, string Name, string Glyph, string Description, WidgetPlacement DefaultPlacement);

/// <summary>Creates widgets from their settings and provides names/icons for the editor.</summary>
public static class WidgetCatalog
{
    public static IReadOnlyList<WidgetTypeInfo> Types { get; } = (WidgetTypeInfo[])
    [
        new(WidgetTypes.Spotify, "Spotify", "", "Title, cover and playback controls", WidgetPlacement.Left),
        new(WidgetTypes.Battery, "Device battery", "", "Battery of a Bluetooth device (headphones, mouse, keyboard, …)", WidgetPlacement.Left),
        new(WidgetTypes.Quest, "Meta Quest", "", "Battery, time to full, wireless ADB", WidgetPlacement.Left),
        new(WidgetTypes.Toggle, "Quick toggle", "", "A button for a Windows setting", WidgetPlacement.NextToTray),
    ];

    public static WidgetTypeInfo? GetType(string type) => Types.FirstOrDefault(t => t.Type == type);

    /// <summary>Creates the widget, or null if the type is not available here (e.g. Quest without adb).</summary>
    public static ITaskbarWidget? Create(WidgetInstanceSettings instance, WidgetServices services) => instance.Type switch
    {
        WidgetTypes.Spotify => new SpotifyWidget(instance.Id, services.Spotify),
        WidgetTypes.Battery => new DeviceBatteryWidget(instance, services),
        WidgetTypes.Quest when services.Quest is not null => new QuestWidget(instance.Id, services.Quest, services.Settings),
        WidgetTypes.Toggle when ParseToggle(instance) is { } kind => new QuickToggleWidget(instance.Id, services.Toggles.Get(kind)),
        _ => null,
    };

    /// <summary>Display name of an instance, e.g. "Battery: JBL Tune 770NC" or "Toggle: Dark mode".</summary>
    public static string Describe(WidgetInstanceSettings instance, WidgetServices services) => instance.Type switch
    {
        WidgetTypes.Battery => instance.Get("device") is { } address && services.Bluetooth.Find(address) is { } device
            ? device.Name
            : instance.Get("device") is null
                ? services.Bluetooth.ResolveAutomatic() is { } auto ? $"Auto: {auto.Name}" : "Battery (automatic)"
                : "Battery (device not found)",
        WidgetTypes.Toggle => ParseToggle(instance) is { } kind ? QuickToggleService.Catalog.First(t => t.Kind == kind).Name : "Toggle",
        WidgetTypes.Quest when services.Quest is null => "Meta Quest (adb missing)",
        _ => GetType(instance.Type)?.Name ?? instance.Type,
    };

    /// <summary>Icon of an instance for the editor.</summary>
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
