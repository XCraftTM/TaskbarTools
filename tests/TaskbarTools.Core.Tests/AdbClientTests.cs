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

    [Fact]
    public async Task ReadExactAsync_SkipsCarriageReturnsWithoutOverReadingNextFrame()
    {
        // Two framed adb track-devices payloads with Windows CRLF line endings.
        // Length prefix counts '\n' only (not '\r'), just like adb.exe on Windows.
        const string frame1Body = "ABC\tdevice\n"; // 11 chars without \r
        const string frame2Body = "DEF\toffline\n"; // 12 chars without \r
        var wire = $"{frame1Body.Length:x4}ABC\tdevice\r\n{frame2Body.Length:x4}DEF\toffline\r\n";

        using var reader = new StringReader(wire);
        var lenBuf = new char[4];

        Assert.True(await AdbClient.ReadExactAsync(reader, lenBuf, CancellationToken.None));
        var len1 = Convert.ToInt32(new string(lenBuf), 16);
        var body1 = new char[len1];
        Assert.True(await AdbClient.ReadExactAsync(reader, body1, CancellationToken.None));
        Assert.Equal(frame1Body, new string(body1));

        Assert.True(await AdbClient.ReadExactAsync(reader, lenBuf, CancellationToken.None));
        var len2 = Convert.ToInt32(new string(lenBuf), 16);
        var body2 = new char[len2];
        Assert.True(await AdbClient.ReadExactAsync(reader, body2, CancellationToken.None));
        Assert.Equal(frame2Body, new string(body2));

        Assert.False(await AdbClient.ReadExactAsync(reader, lenBuf, CancellationToken.None));
    }
}
