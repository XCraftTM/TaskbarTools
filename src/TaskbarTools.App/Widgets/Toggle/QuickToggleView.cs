using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TaskbarTools.Core.Toggles;

namespace TaskbarTools.App.Widgets.Toggle;

/// <summary>
/// Kompakte Ansicht eines Schnellschalters: ein runder Knopf mit Symbol.
/// An = Akzentfarbe (wie im Info-Center), aus = transparent, unbekannt = blass.
/// </summary>
public sealed partial class QuickToggleView : UserControl
{
    private readonly QuickToggle _toggle;
    private readonly Button _button;
    private readonly FontIcon _icon;
    private bool _busy;

    public QuickToggleView(QuickToggle toggle)
    {
        _toggle = toggle;
        _icon = new FontIcon { Glyph = toggle.Glyph, FontSize = 15 };
        _button = new Button
        {
            Content = _icon,
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(16),
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _button.Click += OnClick;
        AutomationProperties.SetName(_button, toggle.Name);
        Content = _button;

        Loaded += (_, _) =>
        {
            _toggle.Changed += OnToggleChanged;
            ActualThemeChanged += OnThemeChanged;
            Apply();
        };
        Unloaded += (_, _) =>
        {
            _toggle.Changed -= OnToggleChanged;
            ActualThemeChanged -= OnThemeChanged;
        };
    }

    private void OnThemeChanged(FrameworkElement sender, object args) => Apply();

    private void OnToggleChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(Apply);

    private async void OnClick(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        _button.Opacity = 0.6;
        try
        {
            await _toggle.ToggleAsync();
        }
        finally
        {
            _busy = false;
            Apply();
        }
    }

    private void Apply()
    {
        var on = _toggle.IsOn;
        _button.Opacity = on is null ? 0.45 : 1.0;

        if (on == true && Application.Current.Resources.TryGetValue("SystemAccentColor", out var accent) && accent is Windows.UI.Color color)
        {
            _button.Background = new SolidColorBrush(color);
            // Akzentfarbe ist kräftig: Symbol in Hell bzw. Dunkel je nach Helligkeit der Farbe.
            var luminance = (0.299 * color.R + 0.587 * color.G + 0.114 * color.B) / 255;
            _icon.Foreground = new SolidColorBrush(luminance > 0.6 ? Microsoft.UI.Colors.Black : Microsoft.UI.Colors.White);
        }
        else
        {
            _button.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            _icon.ClearValue(IconElement.ForegroundProperty);
        }

        var state = on switch { true => "an", false => "aus", _ => "nicht verfügbar" };
        var admin = _toggle.RequiresElevation ? Environment.NewLine + "Umschalten fragt nach Admin-Rechten." : string.Empty;
        ToolTipService.SetToolTip(_button, $"{_toggle.Name}: {state}{Environment.NewLine}{_toggle.Description}{admin}");
    }
}
