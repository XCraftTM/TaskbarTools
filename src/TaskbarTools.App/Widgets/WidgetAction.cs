namespace TaskbarTools.App.Widgets;

/// <summary>An entry in a widget's right-click menu.</summary>
/// <param name="Text">Label.</param>
/// <param name="Glyph">Segoe Fluent Icons character, e.g. "". Empty = no icon.</param>
/// <param name="Execute">Runs on the UI thread after the menu has closed.</param>
public sealed record WidgetAction(string Text, string Glyph, Func<Task>? Execute, bool IsEnabled = true, bool IsChecked = false, bool IsSeparator = false)
{
    public static WidgetAction Separator { get; } = new(string.Empty, string.Empty, null, IsSeparator: true);

    /// <summary>Shorthand for synchronous actions.</summary>
    public static WidgetAction Create(string text, string glyph, Action execute, bool isEnabled = true, bool isChecked = false) =>
        new(text, glyph, () =>
        {
            execute();
            return Task.CompletedTask;
        }, isEnabled, isChecked);
}
