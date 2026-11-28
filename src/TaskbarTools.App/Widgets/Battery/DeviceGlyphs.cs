using TaskbarTools.Core.Bluetooth;

namespace TaskbarTools.App.Widgets.Battery;

/// <summary>Segoe Fluent Icons per device kind.</summary>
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
        DeviceKind.Headphones => "Headphones",
        DeviceKind.Speaker => "Speaker",
        DeviceKind.Mouse => "Mouse",
        DeviceKind.Keyboard => "Keyboard",
        DeviceKind.Gamepad => "Controller",
        DeviceKind.Phone => "Phone",
        DeviceKind.Pen => "Pen",
        DeviceKind.Watch => "Watch",
        _ => "Bluetooth device",
    };

    /// <summary>Battery icons: Battery0 (E850) … Battery9 (E859), Battery10 (E83F).</summary>
    public static string Battery(int? percent)
    {
        if (percent is null) return "";
        var step = (int)Math.Round(Math.Clamp(percent.Value, 0, 100) / 10.0);
        return step >= 10 ? "" : ((char)(0xE850 + step)).ToString();
    }
}
