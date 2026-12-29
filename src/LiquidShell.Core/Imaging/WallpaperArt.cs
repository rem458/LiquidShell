using System.Numerics;
using LiquidShell.Core.Festive;

namespace LiquidShell.Core.Imaging;

/// <summary>Рисует обои: холмы в дымке под небом, которое зависит от времени суток. Одно и то же место, меняется только свет.</summary>
public static class WallpaperArt
{
    private const int Layers = 6;

    private sealed record Palette(
        Vector3 Top, Vector3 Middle, Vector3 Horizon, Vector3 Far, Vector3 Near, Vector3 Light, Vector2 LightPlace, float Glow, float Disc, float Stars);

    private static Palette For(DayPart part) => part switch
    {
        DayPart.Morning => new(
            Rgb(0x5E93CF), Rgb(0xF0BFB6), Rgb(0xFFE6C4), Rgb(0xC3AFCB), Rgb(0x35456B), Rgb(0xFFF1D0), new(0.27f, 0.5f), 0.75f, 0.030f, 0f),
        DayPart.Day => new(
            Rgb(0x2B78CC), Rgb(0x74B4EA), Rgb(0xDDF0F8), Rgb(0xA3C9DD), Rgb(0x1F5A55), Rgb(0xFFFFFF), new(0.74f, 0.12f), 0.5f, 0.026f, 0f),
        DayPart.Evening => new(
            Rgb(0x2A2A62), Rgb(0xB84E7E), Rgb(0xFFAF66), Rgb(0xA25C86), Rgb(0x1F1738), Rgb(0xFFD9A0), new(0.68f, 0.54f), 0.85f, 0.034f, 0.15f),
        _ => new(
            Rgb(0x050A1E), Rgb(0x11224A), Rgb(0x2F4E7E), Rgb(0x2C4674), Rgb(0x050915), Rgb(0xE8EEFF), new(0.76f, 0.2f), 0.24f, 0.022f, 1f),
    };

    /// <returns>Точки BGRA.</returns>
    public static byte[] Draw(DayPart part, int width, int height)
    {
        var palette = For(part);
        var pixels = new byte[width * height * 4];
        var ridges = new float[Layers][];
        for (var layer = 0; layer < Layers; layer++)
        {
            ridges[layer] = new float[width];
            for (var x = 0; x < width; x++)
            {
                ridges[layer][x] = Ridge(layer, x / (float)width) * height;
            }
        }

        var aspect = width / (float)height;
        Parallel.For(0, height, y =>
        {
            var v = y / (float)height;
            for (var x = 0; x < width; x++)
            {
                var u = x / (float)width;
                var color = Sky(palette, u, v, aspect, x, y);
                for (var layer = 0; layer < Layers; layer++)
                {
                    var depth = y - ridges[layer][x];
                    var cover = Math.Clamp(depth + 0.5f, 0f, 1f);
                    if (cover > 0f)
                    {
                        color = Vector3.Lerp(color, Hill(palette, layer, depth / height, u), cover);
                    }
                }

                // Лёгкая зернистость убирает ступеньки на плавных переходах
                var grain = (Noise(x, y) - 0.5f) * 1.6f / 255f;
                var at = ((y * width) + x) * 4;
                pixels[at] = Byte(color.Z + grain);
                pixels[at + 1] = Byte(color.Y + grain);
                pixels[at + 2] = Byte(color.X + grain);
                pixels[at + 3] = 255;
            }
        });
        return pixels;
    }

    private static Vector3 Sky(Palette palette, float u, float v, float aspect, int x, int y)
    {
        const float horizon = 0.66f;
        var height = Math.Clamp(v / horizon, 0f, 1f);
        var color = height < 0.55f
            ? Vector3.Lerp(palette.Top, palette.Middle, Smooth(height / 0.55f))
            : Vector3.Lerp(palette.Middle, palette.Horizon, Smooth((height - 0.55f) / 0.45f));
        if (palette.Stars > 0f && Noise((x / 2) + 911, (y / 2) + 577) is var star && star > 0.9986f)
        {
            color += new Vector3((star - 0.9986f) / 0.0014f * 0.85f * palette.Stars * (1f - height));
        }

        var distance = new Vector2((u - palette.LightPlace.X) * aspect, v - palette.LightPlace.Y).Length();
        color = Vector3.Lerp(color, palette.Light, palette.Glow * MathF.Exp(-distance * distance * 14f) * 0.75f);
        return Vector3.Lerp(color, palette.Light, Smooth(Math.Clamp((palette.Disc - distance) / (palette.Disc * 0.12f), 0f, 1f)));
    }

    /// <summary>Дальние холмы светлые, к подножию каждого собирается дымка.</summary>
    private static Vector3 Hill(Palette palette, int layer, float depth, float u)
    {
        var near = layer / (Layers - 1f);
        var color = Vector3.Lerp(palette.Far, palette.Near, MathF.Pow(near, 0.8f));
        var mist = Smooth(Math.Clamp(depth / 0.2f, 0f, 1f)) * (0.5f * (1f - near));
        var lit = MathF.Exp(-MathF.Pow((u - palette.LightPlace.X) * 2.6f, 2f)) * palette.Glow * 0.22f * (1f - near) * MathF.Exp(-depth * 18f);
        return Vector3.Lerp(Vector3.Lerp(color, palette.Horizon, mist), palette.Light, lit);
    }

    private static float Ridge(int layer, float u)
    {
        var near = layer / (Layers - 1f);
        var shift = (layer * 2.37f) + 0.6f;
        var size = float.Lerp(0.045f, 0.075f, near);
        var wave = MathF.Sin((u * float.Lerp(7.5f, 3.2f, near)) + shift)
            + (0.45f * MathF.Sin((u * float.Lerp(17f, 6.1f, near)) + (shift * 1.7f)))
            + (0.16f * MathF.Sin((u * float.Lerp(41f, 12.5f, near)) + (shift * 2.9f)) * (1f - (0.7f * near)));
        return float.Lerp(0.57f, 0.9f, near) - (size * wave);
    }

    private static float Smooth(float value) => value * value * (3f - (2f * value));

    private static float Noise(int x, int y)
    {
        var hash = unchecked(((uint)x * 374761393u) + ((uint)y * 668265263u));
        hash = unchecked((hash ^ (hash >> 13)) * 1274126177u);
        return (hash ^ (hash >> 16)) / (float)uint.MaxValue;
    }

    private static byte Byte(float value) => (byte)Math.Clamp((value * 255f) + 0.5f, 0f, 255f);

    private static Vector3 Rgb(int value) => new(((value >> 16) & 255) / 255f, ((value >> 8) & 255) / 255f, (value & 255) / 255f);
}
