using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TaskbarTools.Core.Diagnostics;
using TaskbarTools.Core.Toggles;

namespace TaskbarTools.App.Widgets.Toggle;

/// <summary>
/// Compact view of a quick toggle: a round button with an icon.
/// On = accent color (as in the Action Center), off = transparent, unknown = faded.
/// </summary>
public sealed partial class QuickToggleView : UserControl
{
    private static readonly SolidColorBrush TransparentBrush = new(Microsoft.UI.Colors.Transparent);
    private static readonly SolidColorBrush BlackBrush = new(Microsoft.UI.Colors.Black);
    private static readonly SolidColorBrush WhiteBrush = new(Microsoft.UI.Colors.White);

    private readonly QuickToggle _toggle;
    private readonly Button _button;
    private readonly FontIcon _icon;
    private Windows.UI.Color? _cachedAccentColor;
    private SolidColorBrush? _cachedAccentBrush;
    private bool _isLoaded;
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
            _isLoaded = true;
            _toggle.Changed += OnToggleChanged;
            ActualThemeChanged += OnThemeChanged;
            Apply();
        };
        Unloaded += (_, _) =>
        {
            _isLoaded = false;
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
        catch (Exception ex)
        {
            Log.Warn($"Quick toggle '{_toggle.Name}' failed", ex);
        }
        finally
        {
            _busy = false;
            Apply();
        }
    }

    private void Apply()
    {
        if (!_isLoaded) return;
        var on = _toggle.IsOn;
        _button.Opacity = on is null ? 0.45 : 1.0;

        if (on == true && Application.Current.Resources.TryGetValue("SystemAccentColor", out var accent) && accent is Windows.UI.Color color)
        {
            if (_cachedAccentColor != color || _cachedAccentBrush is null)
            {
                _cachedAccentColor = color;
                _cachedAccentBrush = new SolidColorBrush(color);
            }
            _button.Background = _cachedAccentBrush;
            // The accent color is strong: light or dark icon depending on the color's brightness.
            var luminance = (0.299 * color.R + 0.587 * color.G + 0.114 * color.B) / 255;
            _icon.Foreground = luminance > 0.6 ? BlackBrush : WhiteBrush;
        }
        else
        {
            _button.Background = TransparentBrush;
            _icon.ClearValue(IconElement.ForegroundProperty);
        }

        var state = on switch { true => "on", false => "off", _ => "unavailable" };
        var admin = _toggle.RequiresElevation ? Environment.NewLine + "Toggling asks for admin rights." : string.Empty;
        ToolTipService.SetToolTip(_button, $"{_toggle.Name}: {state}{Environment.NewLine}{_toggle.Description}{admin}");
    }
}
