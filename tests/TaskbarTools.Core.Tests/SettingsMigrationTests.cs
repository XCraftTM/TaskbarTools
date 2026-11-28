using TaskbarTools.Core.Settings;

namespace TaskbarTools.Core.Tests;

public class SettingsMigrationTests
{
    [Fact]
    public void FreshSettings_GetDefaultWidgets()
    {
        var settings = new AppSettings();

        Assert.True(SettingsStore.Migrate(settings));
        Assert.Equal([WidgetTypes.Spotify, WidgetTypes.Battery, WidgetTypes.Quest], settings.Widgets.Select(w => w.Type));
        Assert.All(settings.Widgets, w => Assert.True(w.Enabled));
    }

#pragma warning disable CS0618
    [Fact]
    public void LegacySettings_AreCarriedOver()
    {
        var settings = new AppSettings
        {
            HeadsetAddress = "AABBCCDDEEFF",
            DisabledWidgets = ["spotify"],
            WidgetOrder = ["quest", "spotify", "headset"],
            WidgetLayouts = new() { ["quest"] = new WidgetLayoutSettings { Placement = WidgetPlacement.NextToTray, Monitors = WidgetMonitors.PrimaryOnly } },
        };

        Assert.True(SettingsStore.Migrate(settings));

        Assert.Equal(["quest", "spotify", "headset"], settings.Widgets.Select(w => w.Id));
        Assert.False(settings.Widgets.Single(w => w.Id == "spotify").Enabled);
        var quest = settings.Widgets.Single(w => w.Id == "quest");
        Assert.Equal(WidgetPlacement.NextToTray, quest.Placement);
        Assert.Equal(WidgetMonitors.PrimaryOnly, quest.Monitors);
        Assert.Equal("AABBCCDDEEFF", settings.Widgets.Single(w => w.Type == WidgetTypes.Battery).Get("device"));
        Assert.Null(settings.HeadsetAddress);
        Assert.Null(settings.WidgetLayouts);
    }
#pragma warning restore CS0618

    [Fact]
    public void ExistingWidgets_AreLeftAlone()
    {
        var settings = new AppSettings { Widgets = [new WidgetInstanceSettings { Type = WidgetTypes.Toggle }] };
        Assert.False(SettingsStore.Migrate(settings));
        Assert.Single(settings.Widgets);
    }
}
