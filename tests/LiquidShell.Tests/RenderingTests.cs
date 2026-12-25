using System.IO;
using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiquidShell.Core.Settings;
using LiquidShell.Rendering.Composition;
using LiquidShell.Rendering.Glass;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Xunit;

namespace LiquidShell.Tests;

/// <summary>
/// Стекло рисуется в память над искусственным фоном. Чтобы посмотреть результат,
/// задайте LIQUIDSHELL_SNAPSHOTS (папка для PNG) и, при желании,
/// LIQUIDSHELL_SNAPSHOT_IMAGE (картинка для фона).
/// </summary>
public sealed class RenderingTests : IDisposable
{
    private const int Width = 800;
    private const int Height = 420;

    private readonly GraphicsDevice _graphics = new();

    public static TheoryData<string> PresetNames => ["Regular", "Frosted", "Dark", "Bar", "Lens"];

    [Theory]
    [MemberData(nameof(PresetNames))]
    public void Панель_непрозрачна_внутри_и_прозрачна_снаружи(string name)
    {
        var preset = Preset(name);
        var (panelWidth, panelHeight) = name switch
        {
            "Lens" => (180, 180),
            "Bar" => (720, 44),
            _ => (560, 180),
        };
        var pixels = Render(preset, panelWidth, panelHeight, SnapshotBackground());

        Assert.Equal(255, Alpha(pixels, Width / 2, Height / 2));
        Assert.Equal(0, Alpha(pixels, 1, 1));

        // Угол прямоугольника срезан скруглением: там видна только тень
        var corner = Alpha(pixels, (Width - panelWidth) / 2, (Height - panelHeight) / 2);
        Assert.InRange(corner, name == "Lens" ? 0 : 1, 100); // у круга угол дальше, чем тянется тень

        // Цвет умножен на прозрачность, иначе DirectComposition даст светлую кайму
        for (var i = 0; i < pixels.Length; i += 4)
        {
            Assert.True(Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2])) <= pixels[i + 3] + 1);
        }

        Save(name, pixels);
    }

    [Fact]
    public void Размытие_сглаживает_фон_не_меняя_среднюю_яркость()
    {
        var flat = new GlassPreset
        {
            Refraction = 0, ChromaticAberration = 0, EdgeHighlight = 0, Fresnel = 0, ShadowOpacity = 0, CornerRadius = 40,
        };
        var sharp = CenterStatistics(Render(flat, 560, 180, Checkerboard()));
        var blurred = CenterStatistics(Render(flat with { Blur = 1f }, 560, 180, Checkerboard()));

        Assert.True(sharp.Deviation > 60, $"Резкий фон: {sharp}");
        Assert.True(blurred.Deviation < sharp.Deviation / 8, $"Размытый фон: {blurred}");
        Assert.InRange(blurred.Mean - sharp.Mean, -4, 4);
    }

    [Fact]
    public void Неизменный_фон_не_перерисовывается_а_одна_точка_замечается()
    {
        var device = _graphics.Device;
        var description = new Texture2DDescription(
            Format.B8G8R8A8_UNorm, Width, Height, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource);
        var background = Checkerboard();
        using var source = device.CreateTexture2D(description);
        using var view = device.CreateShaderResourceView(source);
        using var output = device.CreateTexture2D(description);
        using var target = device.CreateRenderTargetView(output);
        using var renderer = new GlassRenderer(_graphics);

        Assert.True(Draw());
        Assert.False(Draw());

        background[((((Height / 2) * Width) + (Width / 2)) * 4) + 1] ^= 1;
        Assert.True(Draw());
        Assert.False(Draw());

        background[0] ^= 255; // далеко от панели
        Assert.False(Draw());

        bool Draw()
        {
            _graphics.Context.UpdateSubresource(background, source, 0, Width * 4);
            return renderer.Render(target, Width, Height, new Backdrop(view, Width, Height, 0, 0), new GlassFrame(
                GlassPresets.Frosted, 0, 0, 560, 180, 1f, new Vector2(0f, -1f)), force: false);
        }
    }

    [Fact]
    public void Без_искажений_фон_под_стеклом_не_сдвигается()
    {
        var clear = new GlassPreset
        {
            Refraction = 0, ChromaticAberration = 0, EdgeHighlight = 0, Fresnel = 0, ShadowOpacity = 0,
            CornerRadius = 10, BevelDepth = 1000, Blur = 0,
        };
        var background = Checkerboard();
        var pixels = Render(clear, 560, 180, background);
        for (var x = 200; x < 600; x += 7)
        {
            var at = ((((Height / 2) + 3) * Width) + x) * 4;
            Assert.InRange(pixels[at] - background[at], -3, 16); // стекло чуть светлее в глубине
        }
    }

    [Fact]
    public void Тёмная_панель_остаётся_тёмной_над_светлым_фоном_а_тёмный_фон_не_меняется()
    {
        var preset = new GlassPreset { Blur = 0.4f, ShadowOpacity = 0 };
        var overlay = new Vector4(0.11f, 0.11f, 0.118f, 0.366f);
        const float ceiling = 0.24f;
        var white = Center(Solid(255), ceiling);
        var gray = Center(Solid(150), ceiling);
        Assert.InRange(white, 40, ceiling * 255);
        Assert.InRange(gray, 40, white); // рисунок фона не пропадает: светлое остаётся светлее
        Assert.True(Center(Solid(255), 0f) > 160, "Без ограничения панель должна быть светлой");
        Assert.InRange(Center(Solid(30), ceiling) - Center(Solid(30), 0f), -2, 2);

        double Center(byte[] background, float limit) =>
            CenterStatistics(Render(preset, 560, 180, background, overlay, limit)).Mean;

        static byte[] Solid(byte value)
        {
            var pixels = new byte[Width * Height * 4];
            Array.Fill(pixels, value);
            return pixels;
        }
    }

    private byte[] Render(
        GlassPreset preset, int panelWidth, int panelHeight, byte[] background, Vector4 overlay = default, float ceiling = 0f)
    {
        var device = _graphics.Device;
        var description = new Texture2DDescription(
            Format.B8G8R8A8_UNorm, Width, Height, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource);
        using var source = device.CreateTexture2D(description);
        _graphics.Context.UpdateSubresource(background, source, 0, Width * 4);
        using var view = device.CreateShaderResourceView(source);
        using var output = device.CreateTexture2D(description);
        using var target = device.CreateRenderTargetView(output);
        using var renderer = new GlassRenderer(_graphics);

        // Окно смещено относительно фона, чтобы проверить пересчёт координат
        renderer.Render(target, Width, Height, new Backdrop(view, Width, Height, 100, 50), new GlassFrame(
            preset, 100, 50, panelWidth, panelHeight, 1f, new Vector2(-0.4f, -0.9f), overlay, ceiling), force: true);
        return TexturePixels.Read(_graphics, output);
    }

    private static byte[] SnapshotBackground() =>
        Environment.GetEnvironmentVariable("LIQUIDSHELL_SNAPSHOT_IMAGE") is { Length: > 0 } image
            ? LoadImage(image)
            : Checkerboard();

    private static byte[] Checkerboard()
    {
        var pixels = new byte[Width * Height * 4];
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var value = (byte)(((x / 8) + (y / 8)) % 2 == 0 ? 40 : 200);
                var at = ((y * Width) + x) * 4;
                pixels[at] = pixels[at + 1] = pixels[at + 2] = value;
                pixels[at + 3] = 255;
            }
        }

        return pixels;
    }

    private static byte[] LoadImage(string path)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.UriSource = new Uri(path);
        image.DecodePixelWidth = Width;
        image.EndInit();
        var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[Width * Height * 4];
        var rows = Math.Min(Height, converted.PixelHeight);
        converted.CopyPixels(new System.Windows.Int32Rect(0, 0, Width, rows), pixels, Width * 4, 0);
        return pixels;
    }

    private static void Save(string name, byte[] pixels)
    {
        if (Environment.GetEnvironmentVariable("LIQUIDSHELL_SNAPSHOTS") is not { Length: > 0 } folder)
        {
            return;
        }

        // Накладываем панель на фон так же, как это сделает DWM
        var result = SnapshotBackground();
        for (var i = 0; i < result.Length; i += 4)
        {
            var rest = 255 - pixels[i + 3];
            for (var channel = 0; channel < 3; channel++)
            {
                result[i + channel] = (byte)Math.Min(255, pixels[i + channel] + (result[i + channel] * rest / 255));
            }

            result[i + 3] = 255;
        }

        Directory.CreateDirectory(folder);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(
            BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgra32, null, result, Width * 4)));
        using var stream = File.Create(Path.Combine(folder, name + ".png"));
        encoder.Save(stream);
    }

    private static (double Mean, double Deviation) CenterStatistics(byte[] pixels)
    {
        var values = new List<double>();
        for (var y = (Height / 2) - 20; y < (Height / 2) + 20; y++)
        {
            for (var x = (Width / 2) - 100; x < (Width / 2) + 100; x++)
            {
                values.Add(pixels[((y * Width) + x) * 4]);
            }
        }

        var mean = values.Average();
        return (mean, Math.Sqrt(values.Average(value => (value - mean) * (value - mean))));
    }

    private static int Alpha(byte[] pixels, int x, int y) => pixels[(((y * Width) + x) * 4) + 3];

    private static GlassPreset Preset(string name) => name switch
    {
        "Regular" => GlassPresets.Regular,
        "Frosted" => GlassPresets.Frosted,
        "Dark" => GlassPresets.Dark,
        "Bar" => GlassPresets.Bar,
        "Lens" => GlassPresets.Lens,
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    public void Dispose() => _graphics.Dispose();
}

/// <summary>Копирует текстуру из видеопамяти.</summary>
internal static class TexturePixels
{
    public static unsafe byte[] Read(GraphicsDevice graphics, ID3D11Texture2D texture)
    {
        var description = texture.Description;
        description.BindFlags = BindFlags.None;
        description.MiscFlags = ResourceOptionFlags.None;
        description.Usage = ResourceUsage.Staging;
        description.CPUAccessFlags = CpuAccessFlags.Read;
        using var staging = graphics.Device.CreateTexture2D(description);
        graphics.Context.CopyResource(staging, texture);

        var rowBytes = (int)description.Width * 4;
        var result = new byte[rowBytes * (int)description.Height];
        var mapped = graphics.Context.Map(staging, 0, MapMode.Read);
        for (var y = 0; y < (int)description.Height; y++)
        {
            new ReadOnlySpan<byte>((byte*)mapped.DataPointer + (y * (long)mapped.RowPitch), rowBytes)
                .CopyTo(result.AsSpan(y * rowBytes));
        }

        graphics.Context.Unmap(staging, 0);
        return result;
    }
}
