using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TaskbarTools.App.Widgets;

namespace TaskbarTools.App.Popups;

/// <summary>A widget's context menu: a list of flat buttons with icon, text and an optional check mark.</summary>
public sealed partial class ActionMenuView : UserControl
{
    private const double ItemHeight = 36;
    private const double SeparatorHeight = 9;
    private const double VerticalPadding = 4;

    public ActionMenuView(IReadOnlyList<WidgetAction> actions, Action<WidgetAction> onInvoked)
    {
        Width = 280;

        var panel = new StackPanel { Padding = new Thickness(4, VerticalPadding, 4, VerticalPadding) };
        double height = VerticalPadding * 2;

        foreach (var action in actions)
        {
            if (action.IsSeparator)
            {
                panel.Children.Add(new Border
                {
                    Height = 1,
                    Margin = new Thickness(-4, 4, -4, 4),
                    // Semi-transparent gray works in both light and dark.
                    Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x33, 0x80, 0x80, 0x80)),
                });
                height += SeparatorHeight;
                continue;
            }

            panel.Children.Add(CreateItem(action, onInvoked));
            height += ItemHeight;
        }

        Height = height;
        Content = panel;
    }

    private static Button CreateItem(WidgetAction action, Action<WidgetAction> onInvoked)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });

        if (!string.IsNullOrEmpty(action.Glyph))
        {
            grid.Children.Add(new FontIcon { Glyph = action.Glyph, FontSize = 14 });
        }

        var text = new TextBlock
        {
            Text = action.Text,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        if (action.IsChecked)
        {
            var check = new FontIcon { Glyph = "", FontSize = 12 };
            Grid.SetColumn(check, 2);
            grid.Children.Add(check);
        }

        var button = new Button
        {
            Content = grid,
            Height = ItemHeight - 2,
            Margin = new Thickness(0, 1, 0, 1),
            Padding = new Thickness(12, 0, 12, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(4),
            IsEnabled = action.IsEnabled && action.Execute is not null,
        };
        button.Click += (_, _) => onInvoked(action);
        return button;
    }
}
