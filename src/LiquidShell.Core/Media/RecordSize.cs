namespace LiquidShell.Core.Media;

/// <summary>Размер и качество видео.</summary>
public static class RecordSize
{
    private const int MaxWidth = 3840; // больше аппаратные кодировщики H.264 берут не все
    private const int MaxHeight = 2160;
    private const int Least = 64;

    /// <summary>Размер кадра: стороны чётные, как требует H.264, а слишком большой экран уменьшается.</summary>
    public static (int Width, int Height) Fit(int width, int height)
    {
        var scale = Math.Min(1.0, Math.Min(MaxWidth / (double)width, MaxHeight / (double)height));
        return (Even(width * scale), Even(height * scale));

        static int Even(double value) => Math.Max(Least, (int)Math.Round(value) / 2 * 2);
    }

    /// <summary>Бит в секунду: текст на экране должен оставаться чётким.</summary>
    public static uint Bitrate(int width, int height, int rate) => (uint)Math.Clamp(width * (long)height * rate / 9, 3_000_000L, 50_000_000L);
}
