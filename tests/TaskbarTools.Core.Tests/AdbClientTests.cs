using TaskbarTools.Core.Adb;

namespace TaskbarTools.Core.Tests;

public class AdbClientTests
{
    [Fact]
    public void ParseDeviceList_ReadsUsbAndWireless()
    {
        var devices = AdbClient.ParseDeviceList("1WMHH0000ABCDE\tdevice\n192.168.1.50:5555\tauthorizing\n");

        Assert.Equal(2, devices.Count);
        Assert.Equal(new AdbDevice("1WMHH0000ABCDE", "device"), devices[0]);
        Assert.True(devices[0].IsReady);
        Assert.False(devices[0].IsWireless);
        Assert.True(devices[1].IsWireless);
        Assert.False(devices[1].IsReady);
    }

    [Fact]
    public void ParseDeviceList_Empty() => Assert.Empty(AdbClient.ParseDeviceList(string.Empty));
}
