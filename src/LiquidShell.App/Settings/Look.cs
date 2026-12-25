using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LiquidShell.App.Settings;

/// <summary>Цвета и строки, общие для окна настроек и окна установки.</summary>
internal static class Look
{
    public static void Paint(ResourceDictionary resources, bool dark)
    {
        Set("Page", dark ? 0x1E1E1E : 0xF5F5F7);
        Set("Sidebar", dark ? 0x282829 : 0xE9E9EC);
        Set("Card", dark ? 0x2A2A2C : 0xFFFFFF);
        Set("Text", dark ? 0xF2F2F2 : 0x1D1D1F);
        Set("Secondary", dark ? 0x9A9A9F : 0x6E6E73);
        Set("Line", dark ? 0x3A3A3C : 0xE0E0E3);
        Set("Control", dark ? 0x3A3A3C : 0xE9E9EC);
        Set("Selected", dark ? 0x636366 : 0xFFFFFF);
        Set("Track", dark ? 0x545458 : 0xC7C7CC);
        Set("Accent", dark ? 0x0A84FF : 0x007AFF);
        Set("OnAccent", 0xFFFFFF);

        void Set(string name, int color) => resources[name] = Fill(color);
    }

    public static SolidColorBrush Fill(int color, double opacity = 1)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(color >> 16), (byte)(color >> 8), (byte)color)) { Opacity = opacity };
        brush.Freeze();
        return brush;
    }

    /// <summary>Название с пояснением слева и переключатель справа.</summary>
    public static Grid Row(string title, string? hint, UIElement control)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        text.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
        if (hint is not null)
        {
            var note = new TextBlock { Text = hint, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            note.SetResourceReference(TextBlock.ForegroundProperty, "Secondary");
            text.Children.Add(note);
        }

        var grid = new Grid { MinHeight = 44, Margin = new Thickness(14, 6, 14, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(control, 1);
        grid.Children.Add(text);
        grid.Children.Add(control);
        if (control is FrameworkElement element)
        {
            element.VerticalAlignment = VerticalAlignment.Center;
            System.Windows.Automation.AutomationProperties.SetName(element, title);
        }

        return grid;
    }

    public static Border Card(params UIElement[] rows)
    {
        var stack = new StackPanel();
        foreach (var row in rows)
        {
            if (stack.Children.Count > 0)
            {
                var line = new Border { Height = 1, Margin = new Thickness(14, 0, 14, 0) };
                line.SetResourceReference(Border.BackgroundProperty, "Line");
                stack.Children.Add(line);
            }

            stack.Children.Add(row);
        }

        var card = new Border { CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 0, 14), BorderThickness = new Thickness(1), Child = stack };
        card.SetResourceReference(Border.BackgroundProperty, "Card");
        card.SetResourceReference(Border.BorderBrushProperty, "Line");
        return card;
    }

    public static CheckBox Switch(FrameworkElement owner, bool value, Action<bool> changed)
    {
        var box = new CheckBox { Style = (Style)owner.FindResource("Switch"), IsChecked = value };
        box.Click += (_, _) =>
        {
            Motion.Toggle(box);
            changed(box.IsChecked == true);
        };
        return box;
    }

    public static Border Segments<T>(FrameworkElement owner, IReadOnlyList<(string Title, T Value)> options, T current, Action<T> changed)
    {
        var panel = new SlidePanel { Mark = "Selected", MarkRadius = 5 };
        var group = Guid.NewGuid().ToString();
        foreach (var (title, value) in options)
        {
            var button = new RadioButton
            {
                Style = (Style)owner.FindResource("Segment"), Content = title, GroupName = group,
                IsChecked = EqualityComparer<T>.Default.Equals(value, current),
            };
            button.Checked += (_, _) => changed(value);
            panel.Children.Add(button);
        }

        var border = new Border { CornerRadius = new CornerRadius(7), Padding = new Thickness(2), Child = panel };
        border.SetResourceReference(Border.BackgroundProperty, "Control");
        return border;
    }
}
