using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using LiquidShell.App.Shell;
using LiquidShell.Core.Settings;
using static LiquidShell.App.Settings.Look;

namespace LiquidShell.App.Setup;

/// <summary>Кусок рабочего стола на обоях пользователя: строка меню, остров, окно и Dock.</summary>
internal sealed class SetupPreview : Grid
{
    private static readonly int[] Icons = [0x0A84FF, 0x30D158, 0xFF9F0A, 0xBF5AF2, 0xFF453A];

    private readonly Grid _layer = new();
    private readonly ImageBrush _wallpaper = new() { Stretch = Stretch.UniformToFill };

    public SetupPreview()
    {
        Background = new LinearGradientBrush(Color.FromRgb(0x5B, 0x7C, 0xA6), Color.FromRgb(0xD9, 0xA9, 0x8A), 70);
        Children.Add(new Border { Background = _wallpaper });
        Children.Add(_layer);
        LoadWallpaper();
    }

    public bool HasWallpaper => _wallpaper.ImageSource is not null;

    /// <param name="plain">Показать обычную Windows: так всё будет после удаления.</param>
    public void Update(bool dark, ShellSettings shell, bool plain)
    {
        _layer.Children.Clear();
        AddWindow(dark, plain);
        if (plain || !shell.HideTaskbar)
        {
            AddTaskbar(dark);
        }

        if (!plain)
        {
            AddMenuBar(dark, shell.Island);
            AddDock(dark, shell.HideTaskbar ? 14 : 58);
        }
    }

    private static SolidColorBrush Glass(bool dark) => dark ? Fill(0x1C1C1E, 0.72) : Fill(0xFFFFFF, 0.74);

    private static SolidColorBrush Ink(bool dark, double opacity = 1) => Fill(dark ? 0xFFFFFF : 0x000000, opacity);

    private static SolidColorBrush Edge(bool dark) => Fill(0xFFFFFF, dark ? 0.16 : 0.6);

    /// <summary>Полоска вместо слова.</summary>
    private static Border Bar(double width, double height, Brush brush, double left = 0, double right = 0) => new()
    {
        Width = width, Height = height, CornerRadius = new CornerRadius(height / 2), Background = brush, VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(left, 0, right, 0),
    };

    private void AddMenuBar(bool dark, IslandSettings island)
    {
        var left = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 0, 0, 0) };
        left.Children.Add(new TextBlock
        {
            Text = "\uEB42", FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = 12, Foreground = Ink(dark), VerticalAlignment = VerticalAlignment.Center,
        });
        left.Children.Add(Bar(34, 5, Ink(dark, 0.8), left: 11));
        left.Children.Add(Bar(22, 5, Ink(dark, 0.4), left: 11));

        var content = new Grid();
        content.Children.Add(left);
        content.Children.Add(new TextBlock
        {
            Text = DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Ink(dark),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0),
        });
        if (island.Enabled)
        {
            content.Children.Add(CreateIsland(dark, island.Black));
        }

        _layer.Children.Add(new Border { Height = 30, VerticalAlignment = VerticalAlignment.Top, Background = Glass(dark), Child = content });
    }

    private static Border CreateIsland(bool dark, bool black)
    {
        var ink = dark || black;
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(new Border
        {
            Width = 14, Height = 14, CornerRadius = new CornerRadius(4),
            Background = new LinearGradientBrush(Color.FromRgb(0xFF, 0x9F, 0x0A), Color.FromRgb(0xBF, 0x5A, 0xF2), 45),
        });
        row.Children.Add(Bar(48, 5, Ink(ink, 0.85), left: 8, right: 8));
        foreach (var height in (double[])[6, 11, 8, 4])
        {
            row.Children.Add(Bar(2, height, Ink(ink), right: 2));
        }

        return new Border
        {
            Height = 24, CornerRadius = new CornerRadius(12), Padding = new Thickness(9, 0, 7, 0), Child = row,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Background = black ? Brushes.Black : Fill(dark ? 0x48484A : 0xFFFFFF, 0.8), BorderThickness = new Thickness(1), BorderBrush = black ? Brushes.Black : Edge(dark),
        };
    }

    private void AddWindow(bool dark, bool plain)
    {
        const double width = 300;
        const double height = 220;
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 14, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
        };
        foreach (var glyph in (string[])["\uE921", "\uE922", "\uE8BB"])
        {
            buttons.Children.Add(new TextBlock
            {
                Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = 8, Foreground = Ink(dark, 0.6), Margin = new Thickness(16, 0, 0, 0),
            });
        }

        var header = new Grid { Height = 34, Background = plain ? Fill(dark ? 0x202020 : 0xF3F3F3) : Fill(dark ? 0x2C2C2E : 0xF6F6F8, 0.7) };
        header.Children.Add(buttons);
        var lines = new StackPanel { Margin = new Thickness(20, 20, 20, 0) };
        lines.Children.Add(Line(120, 9, Ink(dark, 0.7), 18));
        foreach (var length in (double[])[236, 214, 180])
        {
            lines.Children.Add(Line(length, 6, Ink(dark, 0.18), 12));
        }

        var body = new DockPanel();
        DockPanel.SetDock(header, System.Windows.Controls.Dock.Top);
        body.Children.Add(header);
        body.Children.Add(new Border { Background = Fill(dark ? 0x1C1C1E : 0xFFFFFF), Child = lines });
        var radius = plain ? 8 : 14;
        var stack = new Grid
        {
            Width = width, Height = height, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 50),
        };
        stack.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(radius), Background = Fill(dark ? 0x1C1C1E : 0xFFFFFF, 0.5),
            Effect = new DropShadowEffect { BlurRadius = 46, ShadowDepth = 14, Direction = 270, Opacity = 0.42 },
        });
        stack.Children.Add(new Border { Child = body, Clip = new RectangleGeometry(new Rect(0, 0, width, height), radius, radius) });
        _layer.Children.Add(stack);

        static Border Line(double length, double thickness, Brush brush, double bottom) => new()
        {
            Width = length, Height = thickness, CornerRadius = new CornerRadius(thickness / 2), Background = brush,
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, bottom),
        };
    }

    private void AddDock(bool dark, double bottom) => _layer.Children.Add(new Border
    {
        CornerRadius = new CornerRadius(18), Padding = new Thickness(5), Margin = new Thickness(0, 0, 0, bottom), Child = CreateIcons(36, 9, 5),
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
        Background = dark ? Fill(0x1C1C1E, 0.55) : Fill(0xFFFFFF, 0.5), BorderThickness = new Thickness(1), BorderBrush = Edge(dark),
    });

    private void AddTaskbar(bool dark) => _layer.Children.Add(new Border
    {
        Height = 44, VerticalAlignment = VerticalAlignment.Bottom, Background = Fill(dark ? 0x202020 : 0xEEF1F6, 0.94), Child = CreateIcons(20, 4, 8),
    });

    private static StackPanel CreateIcons(double size, double radius, double gap)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        foreach (var color in Icons)
        {
            var bright = Fill(color).Color;
            row.Children.Add(new Border
            {
                Width = size, Height = size, CornerRadius = new CornerRadius(radius), Margin = new Thickness(gap),
                Background = new LinearGradientBrush(Color.FromRgb(Light(bright.R), Light(bright.G), Light(bright.B)), bright, 90),
            });
        }

        return row;

        static byte Light(byte part) => (byte)(part + ((255 - part) / 3));
    }

    /// <summary>Обои читаются в фоне: окно не должно ждать большую картинку.</summary>
    private void LoadWallpaper() => Task.Run(() =>
    {
        const int width = 1280;
        const int height = 800;
        try
        {
            var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, Wallpaper.Read(width, height), width * 4);
            image.Freeze();
            Dispatcher.BeginInvoke(() => _wallpaper.ImageSource = image);
        }
        catch (Exception error)
        {
            Log.Write($"Обои для окна установки не прочитаны: {error.Message}"); // останется цветной переход
        }
    });
}
