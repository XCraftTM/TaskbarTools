namespace TaskbarTools.App.Widgets;

/// <summary>Ein Eintrag im Rechtsklick-Menü eines Widgets.</summary>
/// <param name="Text">Beschriftung.</param>
/// <param name="Glyph">Segoe-Fluent-Icons-Zeichen, z. B. "". Leer = kein Symbol.</param>
/// <param name="Execute">Wird nach dem Schließen des Menüs auf dem UI-Thread ausgeführt.</param>
public sealed record WidgetAction(string Text, string Glyph, Func<Task>? Execute, bool IsEnabled = true, bool IsChecked = false, bool IsSeparator = false)
{
    public static WidgetAction Separator { get; } = new(string.Empty, string.Empty, null, IsSeparator: true);

    /// <summary>Kurzform für synchrone Aktionen.</summary>
    public static WidgetAction Create(string text, string glyph, Action execute, bool isEnabled = true, bool isChecked = false) =>
        new(text, glyph, () =>
        {
            execute();
            return Task.CompletedTask;
        }, isEnabled, isChecked);
}
