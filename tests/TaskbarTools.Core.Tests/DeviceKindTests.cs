using TaskbarTools.Core.Bluetooth;

namespace TaskbarTools.Core.Tests;

public class DeviceKindTests
{
    [Theory]
    [InlineData(0x240404u, DeviceKind.Headphones)] // Audio/Video, Wearable Headset
    [InlineData(0x240418u, DeviceKind.Headphones)] // Audio/Video, Headphones
    [InlineData(0x240414u, DeviceKind.Speaker)]    // Audio/Video, Loudspeaker
    [InlineData(0x002540u, DeviceKind.Keyboard)]   // Peripheral, Keyboard
    [InlineData(0x002580u, DeviceKind.Mouse)]      // Peripheral, Pointing
    [InlineData(0x002508u, DeviceKind.Gamepad)]    // Peripheral, Gamepad
    [InlineData(0x5A020Cu, DeviceKind.Phone)]      // Phone, Smartphone
    [InlineData(0x000000u, DeviceKind.Generic)]
    public void ClassOfDevice(uint raw, DeviceKind expected) => Assert.Equal(expected, DeviceKindClassifier.FromClassOfDevice(raw));

    [Theory]
    [InlineData((ushort)0x03C1, DeviceKind.Keyboard)]
    [InlineData((ushort)0x03C2, DeviceKind.Mouse)]
    [InlineData((ushort)0x03C4, DeviceKind.Gamepad)]
    [InlineData((ushort)0x0941, DeviceKind.Headphones)]
    [InlineData((ushort)0x00C1, DeviceKind.Watch)]
    [InlineData((ushort)0x0000, DeviceKind.Generic)]
    public void Appearance(ushort raw, DeviceKind expected) => Assert.Equal(expected, DeviceKindClassifier.FromAppearance(raw));

    [Theory]
    [InlineData("Xbox Wireless Controller", DeviceKind.Gamepad)]
    [InlineData("MX Master 3S", DeviceKind.Mouse)]
    [InlineData("JBL Tune 770NC", DeviceKind.Headphones)]
    [InlineData("Logitech K380 Keyboard", DeviceKind.Keyboard)]
    [InlineData("Irgendwas", DeviceKind.Generic)]
    public void Name(string name, DeviceKind expected) => Assert.Equal(expected, DeviceKindClassifier.FromName(name));

    [Fact]
    public void HardwareWinsOverName() =>
        Assert.Equal(DeviceKind.Mouse, DeviceKindClassifier.Combine(DeviceKind.Mouse, "JBL Tune"));
}
