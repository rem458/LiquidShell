namespace LiquidShell.Core.Imaging;

/// <summary>Какие обои лежат под строкой меню: от этого зависит цвет её текста.</summary>
/// <param name="Light">Средняя яркость от 0 до 1.</param>
/// <param name="Spread">Насколько яркость разная: на пёстром месте тексту нужна лёгкая подложка.</param>
public readonly record struct BarTone(float Light, float Spread)
{
    /// <summary>Текст должен быть тёмным.</summary>
    public bool IsLight => Light > 0.58f;

    /// <summary>Плотность подложки: 0 на ровном фоне.</summary>
    public float Scrim => Math.Clamp((Spread - 0.08f) * 2.4f, 0f, 0.45f);

    /// <param name="pixels">Картинка BGRA.</param>
    /// <param name="width">Её ширина.</param>
    /// <param name="rows">Сколько строк сверху занимает строка меню.</param>
    /// <param name="from">Какая часть ширины нужна: начало и конец в долях.</param>
    public static BarTone Read(ReadOnlySpan<byte> pixels, int width, int rows, float from, float to)
    {
        var (sum, squares, count) = (0f, 0f, 0);
        for (var y = 0; y < rows; y++)
        {
            for (var x = (int)(from * width); x < (int)(to * width); x++)
            {
                var pixel = pixels.Slice(((y * width) + x) * 4, 4);
                var light = ((pixel[2] * 0.299f) + (pixel[1] * 0.587f) + (pixel[0] * 0.114f)) / 255f;
                sum += light;
                squares += light * light;
                count++;
            }
        }

        var mean = count == 0 ? 0f : sum / count;
        return count == 0 ? default : new BarTone(mean, MathF.Sqrt(Math.Max(0f, (squares / count) - (mean * mean))));
    }
}
