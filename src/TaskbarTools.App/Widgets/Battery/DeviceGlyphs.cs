using TaskbarTools.Core.Bluetooth;

namespace TaskbarTools.App.Widgets.Battery;

/// <summary>Segoe-Fluent-Icons pro Geräteart.</summary>
public static class DeviceGlyphs
{
    public static string For(DeviceKind kind) => kind switch
    {
        DeviceKind.Headphones => "",
        DeviceKind.Speaker => "",
        DeviceKind.Mouse => "",
        DeviceKind.Keyboard => "",
        DeviceKind.Gamepad => "",
        DeviceKind.Phone => "",
        DeviceKind.Pen => "",
        DeviceKind.Watch => "",
        _ => "",
    };

    public static string Label(DeviceKind kind) => kind switch
    {
        DeviceKind.Headphones => "Kopfhörer",
        DeviceKind.Speaker => "Lautsprecher",
        DeviceKind.Mouse => "Maus",
        DeviceKind.Keyboard => "Tastatur",
        DeviceKind.Gamepad => "Controller",
        DeviceKind.Phone => "Handy",
        DeviceKind.Pen => "Stift",
        DeviceKind.Watch => "Uhr",
        _ => "Bluetooth-Gerät",
    };

    /// <summary>Akku-Symbole: Battery0 (E850) … Battery9 (E859), Battery10 (E83F).</summary>
    public static string Battery(int? percent)
    {
        if (percent is null) return "";
        var step = (int)Math.Round(Math.Clamp(percent.Value, 0, 100) / 10.0);
        return step >= 10 ? "" : ((char)(0xE850 + step)).ToString();
    }
}
