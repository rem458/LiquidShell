namespace LiquidShell.Core.Media;

/// <summary>
/// Делит звук на басы, низкую середину, верхнюю середину и верха и говорит, насколько громка каждая часть.
/// Громкость считается относительно недавней, поэтому тихая песня двигает полоски так же, как громкая.
/// </summary>
public sealed class SoundBands(int rate)
{
    public const int Count = 4;
    private const int Size = 2048; // 46 мс при 44,1 кГц: хватает, чтобы отличить бас от середины
    private const float Range = 26f; // дБ от низа полоски до верха
    private const float Quietest = -62f; // дБ: всё, что тише, считается тишиной
    private const float Spread = 36f; // дБ: часть, которая намного тише самой громкой, до верха не достаёт
    private const float Forget = 1.5f; // дБ в секунду: за тихим куплетом полоски вырастают снова
    private const float Fall = 0.13f; // секунды, за которые полоска опускается примерно втрое

    private static readonly float[] Edges = [40f, 160f, 700f, 3200f, 14000f];

    private readonly float[] _samples = new float[Size];
    private readonly float[] _real = new float[Size];
    private readonly float[] _imaginary = new float[Size];
    private readonly float[] _peaks = [Quietest, Quietest, Quietest, Quietest];
    private readonly float[] _levels = new float[Count];
    private int _next;

    /// <summary>Добавляет звук: 16 бит, левый и правый канал по очереди.</summary>
    public void Add(ReadOnlySpan<short> stereo)
    {
        for (var i = 0; i + 1 < stereo.Length; i += 2)
        {
            _samples[_next] = (stereo[i] + stereo[i + 1]) / 65536f;
            _next = (_next + 1) % Size;
        }
    }

    /// <summary>Добавляет тишину.</summary>
    public void AddSilence(int frames)
    {
        for (var i = 0; i < Math.Min(frames, Size); i++)
        {
            _samples[_next] = 0f;
            _next = (_next + 1) % Size;
        }
    }

    /// <param name="seconds">Сколько прошло с прошлого раза.</param>
    /// <returns>Уровни от 0 до 1, от басов к верхам.</returns>
    public float[] Read(float seconds)
    {
        for (var i = 0; i < Size; i++)
        {
            // Окно Блэкмана: сильный бас почти не просачивается в соседнюю часть
            var angle = MathF.Tau * i / (Size - 1);
            var window = 0.42f - (0.5f * MathF.Cos(angle)) + (0.08f * MathF.Cos(2f * angle));
            _real[i] = _samples[(_next + i) % Size] * window;
            _imaginary[i] = 0f;
        }

        Transform(_real, _imaginary);
        var kept = MathF.Exp(-seconds / Fall);
        Span<float> loudness = stackalloc float[Count];
        for (var band = 0; band < Count; band++)
        {
            var from = Math.Max(1, (int)MathF.Round(Edges[band] * Size / rate));
            var to = Math.Min(Size / 2, (int)MathF.Round(Edges[band + 1] * Size / rate));
            var power = 0f;
            for (var i = from; i < to; i++)
            {
                power += (_real[i] * _real[i]) + (_imaginary[i] * _imaginary[i]);
            }

            loudness[band] = 10f * MathF.Log10((power * 10f / ((float)Size * Size)) + 1e-12f);
            _peaks[band] = Math.Max(Math.Max(loudness[band], Quietest + (Range / 2f)), _peaks[band] - (Forget * seconds));
        }

        var loudest = _peaks.Max();
        for (var band = 0; band < Count; band++)
        {
            var peak = Math.Max(_peaks[band], loudest - Spread);
            var level = loudness[band] < Quietest ? 0f : Math.Clamp(1f - ((peak - loudness[band]) / Range), 0f, 1f);
            _levels[band] = Math.Max(level * level, _levels[band] * kept);
            if (_levels[band] < 0.004f)
            {
                _levels[band] = 0f;
            }
        }

        return [.. _levels];
    }

    /// <summary>Быстрое преобразование Фурье на месте.</summary>
    private static void Transform(float[] real, float[] imaginary)
    {
        var size = real.Length;
        for (int i = 1, j = 0; i < size; i++)
        {
            var bit = size >> 1;
            for (; (j & bit) != 0; bit >>= 1)
            {
                j ^= bit;
            }

            j ^= bit;
            if (i < j)
            {
                (real[i], real[j]) = (real[j], real[i]);
                (imaginary[i], imaginary[j]) = (imaginary[j], imaginary[i]);
            }
        }

        for (var length = 2; length <= size; length <<= 1)
        {
            var (stepY, stepX) = MathF.SinCos(-MathF.Tau / length);
            for (var start = 0; start < size; start += length)
            {
                var (x, y) = (1f, 0f);
                for (var i = start; i < start + (length / 2); i++)
                {
                    var other = i + (length / 2);
                    var a = (real[other] * x) - (imaginary[other] * y);
                    var b = (real[other] * y) + (imaginary[other] * x);
                    (real[other], imaginary[other]) = (real[i] - a, imaginary[i] - b);
                    (real[i], imaginary[i]) = (real[i] + a, imaginary[i] + b);
                    (x, y) = ((x * stepX) - (y * stepY), (x * stepY) + (y * stepX));
                }
            }
        }
    }
}