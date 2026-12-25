namespace LiquidShell.Core.Imaging;

/// <summary>Цвет: тон от 0 до 1, насыщенность и светлота.</summary>
public readonly record struct Hsl(float Hue, float Saturation, float Lightness)
{
    public (float Red, float Green, float Blue) ToRgb()
    {
        var (hue, saturation, lightness) = this;
        var amplitude = saturation * Math.Min(lightness, 1f - lightness);
        return (Channel(0f), Channel(8f), Channel(4f));

        float Channel(float shift)
        {
            var k = (shift + (hue * 12f)) % 12f;
            return lightness - (amplitude * Math.Max(-1f, Math.Min(Math.Min(k - 3f, 9f - k), 1f)));
        }
    }

    public static Hsl FromRgb(float red, float green, float blue)
    {
        var max = Math.Max(red, Math.Max(green, blue));
        var min = Math.Min(red, Math.Min(green, blue));
        var lightness = (max + min) / 2f;
        var spread = max - min;
        if (spread < 1e-5f)
        {
            return new Hsl(0f, 0f, lightness);
        }

        var hue = max == red ? ((green - blue) / spread) + (green < blue ? 6f : 0f)
            : max == green ? ((blue - red) / spread) + 2f
            : ((red - green) / spread) + 4f;
        return new Hsl(hue / 6f, spread / (1f - Math.Abs((2f * lightness) - 1f)), lightness);
    }
}

/// <summary>Находит главный цвет картинки и подбирает по нему цвета интерфейса.</summary>
public static class WallpaperColor
{
    private const int Bins = 24;

    /// <summary>Главный цвет или null, если картинка почти серая.</summary>
    /// <param name="pixels">BGRA; хватает уменьшенной картинки.</param>
    public static Hsl? Find(ReadOnlySpan<byte> pixels)
    {
        Span<float> weights = stackalloc float[Bins];
        weights.Clear();
        var count = pixels.Length / 4;
        for (var i = 0; i < count; i++)
        {
            var (color, weight) = Read(pixels, i);
            weights[Bin(color.Hue)] += weight;
        }

        // Соседние тона складываются: цвет на границе двух долей иначе проиграл бы
        var (best, most) = (0, 0f);
        for (var i = 0; i < Bins; i++)
        {
            var sum = weights[i] + (0.6f * (weights[(i + 1) % Bins] + weights[(i + Bins - 1) % Bins]));
            if (sum > most)
            {
                (best, most) = (i, sum);
            }
        }

        if (count == 0 || most / count < 0.02f)
        {
            return null;
        }

        var (x, y, saturation, total) = (0f, 0f, 0f, 0f);
        for (var i = 0; i < count; i++)
        {
            var (color, weight) = Read(pixels, i);
            var distance = Math.Abs(Bin(color.Hue) - best);
            if (Math.Min(distance, Bins - distance) <= 1)
            {
                var (sine, cosine) = MathF.SinCos(color.Hue * MathF.Tau);
                (x, y, saturation, total) = (x + (cosine * weight), y + (sine * weight), saturation + (color.Saturation * weight), total + weight);
            }
        }

        return new Hsl(((MathF.Atan2(y, x) / MathF.Tau) + 1f) % 1f, saturation / total, 0.5f);
    }

    /// <summary>Цвет выделения того же тона: белый текст на нём остаётся разборчивым.</summary>
    public static Hsl Accent(Hsl color)
    {
        var accent = new Hsl(color.Hue, Math.Clamp(color.Saturation, 0.6f, 0.9f), 0.6f);
        while (Contrast(accent) < 3.6f && accent.Lightness > 0.2f)
        {
            accent = accent with { Lightness = accent.Lightness - 0.01f };
        }

        return accent;
    }

    /// <summary>Во сколько раз белый светлее цвета, по правилам доступности.</summary>
    public static float Contrast(Hsl color)
    {
        var (red, green, blue) = color.ToRgb();
        return 1.05f / ((0.2126f * Linear(red)) + (0.7152f * Linear(green)) + (0.0722f * Linear(blue)) + 0.05f);

        static float Linear(float value) => value <= 0.04045f ? value / 12.92f : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);
    }

    private static int Bin(float hue) => (int)(hue * Bins) % Bins;

    /// <summary>Яркие и насыщенные точки важнее: почти чёрные и белые цвета не задают.</summary>
    private static (Hsl Color, float Weight) Read(ReadOnlySpan<byte> pixels, int index)
    {
        var at = index * 4;
        var color = Hsl.FromRgb(pixels[at + 2] / 255f, pixels[at + 1] / 255f, pixels[at] / 255f);
        return (color, color.Saturation * (1f - Math.Abs((2f * color.Lightness) - 1f)));
    }
}