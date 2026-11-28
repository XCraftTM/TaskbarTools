namespace TaskbarTools.App.Editor;

/// <summary>A widget shown as a "chip" in the editor's mock taskbar.</summary>
public sealed class EditorItem
{
    public required string Id { get; init; }

    public required string Title { get; init; }

    public required string Glyph { get; init; }

    /// <summary>Hidden widgets appear faded.</summary>
    public double Opacity { get; init; } = 1.0;

    /// <summary>Width roughly matching the real taskbar (half scale).</summary>
    public double ChipWidth { get; init; } = 96;

    public string ToolTip { get; init; } = string.Empty;

    /// <summary>The ListView uses this as the name for screen readers and UI Automation.</summary>
    public override string ToString() => ToolTip.Length > 0 ? ToolTip : Title;
}
