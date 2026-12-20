using TaskbarTools.Core.Taskbar;

namespace TaskbarTools.Core.Tests;

public class TaskbarLocatorTests
{
    [Theory]
    // Bottom taskbar (2560x1440 monitor)
    [InlineData(0, 1438, 2560, 1486, 0, 0, 2560, 1440, true)]   // auto-hidden (2 px visible)
    [InlineData(0, 1430, 2560, 1478, 0, 0, 2560, 1440, false)]  // sliding up (10 px visible)
    [InlineData(0, 1392, 2560, 1440, 0, 0, 2560, 1440, false)]  // fully visible (48 px)
    // Secondary monitor on the left (-2560..0)
    [InlineData(-2560, 1438, 0, 1486, -2560, 0, 0, 1440, true)]
    [InlineData(-2560, 1392, 0, 1440, -2560, 0, 0, 1440, false)]
    // Top taskbar
    [InlineData(0, -46, 2560, 2, 0, 0, 2560, 1440, true)]
    [InlineData(0, 0, 2560, 48, 0, 0, 2560, 1440, false)]
    // Left vertical taskbar
    [InlineData(-46, 0, 2, 1440, 0, 0, 2560, 1440, true)]
    [InlineData(0, 0, 48, 1440, 0, 0, 2560, 1440, false)]
    // Right vertical taskbar
    [InlineData(2558, 0, 2606, 1440, 0, 0, 2560, 1440, true)]
    [InlineData(2512, 0, 2560, 1440, 0, 0, 2560, 1440, false)]
    public void IsCollapsed_DetectsAutoHiddenStripOnAllEdges(
        int tbL, int tbT, int tbR, int tbB,
        int monL, int monT, int monR, int monB,
        bool expectedCollapsed)
    {
        Assert.Equal(expectedCollapsed, TaskbarLocator.IsCollapsed(tbL, tbT, tbR, tbB, monL, monT, monR, monB));
    }
}
