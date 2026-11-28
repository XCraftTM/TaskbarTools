namespace TaskbarTools.App.Editor;

/// <summary>Ein Widget als "Chip" in der nachgebauten Taskbar des Editors.</summary>
public sealed class EditorItem
{
    public required string Id { get; init; }

    public required string Title { get; init; }

    public required string Glyph { get; init; }

    /// <summary>Ausgeschaltete Widgets erscheinen blass.</summary>
    public double Opacity { get; init; } = 1.0;

    /// <summary>Breite ungefähr wie in der echten Taskbar (halber Maßstab).</summary>
    public double ChipWidth { get; init; } = 96;

    public string ToolTip { get; init; } = string.Empty;

    /// <summary>Die ListView nutzt das als Namen für Screenreader und UI Automation.</summary>
    public override string ToString() => ToolTip.Length > 0 ? ToolTip : Title;
}
