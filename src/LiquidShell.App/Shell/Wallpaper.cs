using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiquidShell.Native;

namespace LiquidShell.App.Shell;

/// <summary>Обои рабочего стола в том виде, в каком их показывает Windows при заполнении экрана.</summary>
internal static class Wallpaper
{
    /// <summary>Читает обои и подгоняет под размер. Если файла нет, возвращает ровный серый фон.</summary>
    public static byte[] Read(int width, int height, string? path = null)
    {
        path ??= CurrentPath();
        var pixels = new byte[width * height * 4];
        try
        {
            if (File.Exists(path))
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.UriSource = new Uri(path);
                image.EndInit();

                // Заполнение с обрезкой краёв
                var scale = Math.Max(width / (double)image.PixelWidth, height / (double)image.PixelHeight);
                var (drawnWidth, drawnHeight) = (image.PixelWidth * scale, image.PixelHeight * scale);
                var visual = new DrawingVisual();
                RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
                using (var context = visual.RenderOpen())
                {
                    context.DrawImage(image, new Rect((width - drawnWidth) / 2, (height - drawnHeight) / 2, drawnWidth, drawnHeight));
                }

                var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                target.Render(visual);
                target.CopyPixels(pixels, width * 4, 0);
                return pixels;
            }
        }
        catch (Exception error) when (error is NotSupportedException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Write($"Не удалось прочитать обои: {error.Message}");
        }

        for (var i = 0; i < pixels.Length; i++)
        {
            pixels[i] = (i & 3) == 3 ? (byte)255 : (byte)96;
        }

        return pixels;
    }

    /// <summary>Меняется вместе с обоями: файл и время его записи.</summary>
    public static string Stamp()
    {
        var path = CurrentPath();
        return path.Length == 0 ? "" : $"{path}|{File.GetLastWriteTimeUtc(path).Ticks}"; // у пропавшего файла время просто постоянное
    }

    private static unsafe string CurrentPath()
    {
        const uint getWallpaper = 0x0073;
        const int capacity = 520;
        var path = stackalloc char[capacity];
        var file = Win32.SystemParametersInfo(getWallpaper, capacity, path, 0) ? new string(path) : "";

        // У мониторов разные обои: в общем файле лежат прошлые, а нынешние — в отдельных, начиная с нуля
        var first = Path.Combine(Path.GetDirectoryName(file) ?? "", "Transcoded_000");
        return Path.GetFileName(file).Equals("TranscodedWallpaper", StringComparison.OrdinalIgnoreCase) && File.Exists(first) ? first : file;
    }
}
