using LiquidShell.Core.Settings;

namespace LiquidShell.Rendering.Glass;

/// <summary>Расчёты формы и размытия, которые выполняются до запуска шейдеров.</summary>
public static class GlassGeometry
{
    /// <summary>Сигма размытия исходной библиотеки при blurAmount = 1, в логических пикселях.</summary>
    public const float FullBlurSigma = 10.3f;

    /// <summary>Наибольшее число уменьшений вдвое.</summary>
    public const int MaxDownsamples = 4;

    /// <summary>
    /// Подбирает радиус и показатель суперэллипса. Угол начинается раньше, чем у дуги
    /// окружности, но срезан ровно настолько же, поэтому на вид радиус не меняется.
    /// У «пилюли» запаса длины нет, и угол остаётся дугой.
    /// </summary>
    public static (float Radius, float Exponent) Corner(float radius, float halfExtent, float smoothing)
    {
        const double circleInset = 0.29289321881345254; // 1 − 1/√2
        var limited = Math.Clamp(radius, 0f, halfExtent);
        if (limited <= 0f)
        {
            return (0f, 2f);
        }

        var extended = Math.Min(limited * (1f + (0.28f * smoothing)), halfExtent);
        var exponent = -1.0 / Math.Log2(1.0 - (circleInset * limited / extended));
        return (extended, (float)exponent);
    }

    /// <summary>Поле вокруг панели, в котором помещается тень, в логических пикселях.</summary>
    public static float ShadowPadding(GlassPreset preset) =>
        preset.ShadowOpacity <= 0f
            ? 2f
            : MathF.Ceiling((Math.Max(preset.ShadowSpread, 1f) * 2.6f) + Math.Abs(preset.ShadowOffsetY) + 2f);

    /// <summary>Делит размытие на уменьшение и проход Гаусса по уменьшенной картинке.</summary>
    public static BlurPlan PlanBlur(float blur, float scale)
    {
        var sigma = blur * FullBlurSigma * scale;
        if (sigma < 0.3f)
        {
            return new BlurPlan(0, 0f, 0f, []);
        }

        // После уменьшения сигма остаётся не меньше двух пикселей: иначе видны квадраты
        var downsamples = Math.Clamp((int)MathF.Floor(MathF.Log2(sigma / 2f)), 0, MaxDownsamples);
        var factor = 1 << downsamples;

        // Само уменьшение тоже немного размывает: вычитаем этот вклад
        var remaining = MathF.Sqrt((sigma * sigma) - (((factor * factor) - 1) / 12f)) / factor;
        var (center, taps) = GaussianTaps(remaining);
        return new BlurPlan(downsamples, sigma, center, taps);
    }

    /// <summary>
    /// Веса Гаусса. Пары соседних пикселей объединены: одна выборка между ними
    /// заменяет две.
    /// </summary>
    private static (float Center, BlurTap[] Taps) GaussianTaps(float sigma)
    {
        var radius = Math.Clamp((int)MathF.Ceiling(sigma * 3f), 1, 16);
        var weights = new double[radius + 2];
        double total = 0;
        for (var i = 0; i <= radius; i++)
        {
            weights[i] = Math.Exp(-(i * i) / (2.0 * sigma * sigma));
            total += i == 0 ? weights[i] : 2 * weights[i];
        }

        var taps = new List<BlurTap>();
        for (var i = 1; i <= radius; i += 2)
        {
            var pair = weights[i] + weights[i + 1];
            taps.Add(new BlurTap((float)(i + (weights[i + 1] / pair)), (float)(pair / total)));
        }

        return ((float)(weights[0] / total), [.. taps]);
    }
}

/// <summary>Одна выборка размытия: смещение в пикселях и вес.</summary>
public readonly record struct BlurTap(float Offset, float Weight);

/// <summary>План размытия.</summary>
/// <param name="Downsamples">Сколько раз уменьшить картинку вдвое.</param>
/// <param name="Sigma">Итоговая сигма в физических пикселях; 0 — размытие не нужно.</param>
/// <param name="CenterWeight">Вес центральной выборки.</param>
/// <param name="Taps">Боковые выборки, до восьми.</param>
public sealed record BlurPlan(int Downsamples, float Sigma, float CenterWeight, BlurTap[] Taps)
{
    public bool IsEmpty => Taps.Length == 0;
}
