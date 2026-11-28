namespace TaskbarTools.Core.Bluetooth;

/// <summary>Art eines Geräts, für das passende Symbol.</summary>
public enum DeviceKind
{
    Generic,
    Headphones,
    Speaker,
    Mouse,
    Keyboard,
    Gamepad,
    Phone,
    Pen,
    Watch,
}

/// <summary>Bestimmt die Geräteart aus Bluetooth-Geräteklasse, BLE-Appearance oder notfalls dem Namen.</summary>
public static class DeviceKindClassifier
{
    /// <summary>Bluetooth Classic "Class of Device" (24 Bit).</summary>
    public static DeviceKind FromClassOfDevice(uint raw)
    {
        var major = (raw >> 8) & 0x1F;
        var minor = (raw >> 2) & 0x3F;
        return major switch
        {
            2 => DeviceKind.Phone,
            4 => minor switch
            {
                5 or 7 or 8 => DeviceKind.Speaker, // Lautsprecher, tragbares Audio, Autoradio
                _ => DeviceKind.Headphones,        // Headset, Freisprech, Kopfhörer, …
            },
            5 => (minor & 0x30) switch
            {
                0x10 => DeviceKind.Keyboard,
                0x20 => DeviceKind.Mouse,
                0x30 => DeviceKind.Keyboard, // Kombigerät
                _ => (minor & 0x0F) switch
                {
                    1 or 2 => DeviceKind.Gamepad,
                    5 => DeviceKind.Pen,
                    _ => DeviceKind.Generic,
                },
            },
            7 => DeviceKind.Watch,
            _ => DeviceKind.Generic,
        };
    }

    /// <summary>BLE "Appearance" (16 Bit: Kategorie in den oberen 10 Bit, Unterkategorie in den unteren 6).</summary>
    public static DeviceKind FromAppearance(ushort raw)
    {
        var category = raw >> 6;
        var subcategory = raw & 0x3F;
        return category switch
        {
            1 => DeviceKind.Phone,
            3 => DeviceKind.Watch,
            15 => subcategory switch
            {
                1 => DeviceKind.Keyboard,
                2 => DeviceKind.Mouse,
                3 or 4 => DeviceKind.Gamepad,
                5 or 7 => DeviceKind.Pen,
                _ => DeviceKind.Generic,
            },
            37 => DeviceKind.Headphones, // Audio Sink (Kopfhörer, Earbuds)
            38 => DeviceKind.Speaker,
            _ => DeviceKind.Generic,
        };
    }

    /// <summary>Rückfall über den Gerätenamen.</summary>
    public static DeviceKind FromName(string name)
    {
        var n = name.ToLowerInvariant();
        if (ContainsAny(n, "mouse", "maus", "mx master", "mx anywhere", "trackball")) return DeviceKind.Mouse;
        if (ContainsAny(n, "keyboard", "tastatur", "keys")) return DeviceKind.Keyboard;
        if (ContainsAny(n, "controller", "gamepad", "xbox", "dualsense", "dualshock", "joy-con")) return DeviceKind.Gamepad;
        if (ContainsAny(n, "buds", "headphone", "headset", "kopfhörer", "airpods", "earbud", "wh-", "wf-", "tune ", "jbl", "bose", "sennheiser")) return DeviceKind.Headphones;
        if (ContainsAny(n, "speaker", "lautsprecher", "boombox", "flip ", "charge ")) return DeviceKind.Speaker;
        if (ContainsAny(n, "watch", "uhr")) return DeviceKind.Watch;
        if (ContainsAny(n, "pen", "stift", "stylus")) return DeviceKind.Pen;
        if (ContainsAny(n, "phone", "galaxy", "pixel", "iphone")) return DeviceKind.Phone;
        return DeviceKind.Generic;
    }

    /// <summary>Kombiniert: Hardware-Angabe, sonst Name.</summary>
    public static DeviceKind Combine(DeviceKind fromHardware, string name) =>
        fromHardware != DeviceKind.Generic ? fromHardware : FromName(name);

    private static bool ContainsAny(string text, params string[] parts) => parts.Any(text.Contains);
}
