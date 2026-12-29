using System.Buffers.Binary;

namespace LiquidShell.Core.Media;

/// <summary>Короткий звук оболочки.</summary>
public enum Sound
{
    /// <summary>Щелчок затвора: сделан снимок экрана.</summary>
    Shutter,
    RecordStart,
    RecordStop,

    /// <summary>Шорох бумаги: корзину очистили или что-то в неё положили.</summary>
    Trash,

    /// <summary>Тихий щелчок при изменении громкости.</summary>
    Tick,

    /// <summary>Колокольчики в новогоднюю полночь.</summary>
    Bells,
}

/// <summary>
/// Звуки оболочки. Файлов с записями нет: каждый звук вычисляется, поэтому ничего чужого программа не содержит.
/// </summary>
public static class Chime
{
    public const int Rate = 44100;
    private const int Header = 44;

    /// <summary>Готовый файл WAV: один канал, 16 бит.</summary>
    public static byte[] Create(Sound sound)
    {
        var samples = sound switch
        {
            Sound.Shutter => Shutter(),
            Sound.RecordStart => Notes(0.3, (0, 659.3), (0.09, 987.8)),
            Sound.RecordStop => Notes(0.3, (0, 987.8), (0.09, 659.3)),
            Sound.Trash => Rustle(),
            Sound.Tick => Notes(0.16, 0.05, (0, 880)),
            _ => Notes(2.2, (0, 1046.5), (0.16, 1318.5), (0.32, 1568), (0.48, 2093), (0.9, 1568), (1.06, 2093), (1.22, 2637)),
        };
        return Pack(samples);
    }

    private static double[] Notes(double length, params ReadOnlySpan<(double At, double Tone)> notes) => Notes(length, length * 0.3, notes);

    /// <summary>Мягкие ноты с призвуками, как у колокольчика.</summary>
    /// <param name="length">Сколько звучит последняя нота, секунды.</param>
    /// <param name="fade">За сколько секунд нота стихает втрое.</param>
    private static double[] Notes(double length, double fade, params ReadOnlySpan<(double At, double Tone)> notes)
    {
        var samples = new double[(int)((notes[^1].At + length) * Rate)];
        foreach (var (at, tone) in notes)
        {
            var start = (int)(at * Rate);
            for (var i = start; i < samples.Length; i++)
            {
                var time = (i - start) / (double)Rate;
                var attack = Math.Min(1, time / 0.004);
                samples[i] += attack * 0.2 * ((Math.Sin(Math.Tau * tone * time) * Math.Exp(-time / fade))
                    + (0.28 * Math.Sin(Math.Tau * tone * 2.76 * time) * Math.Exp(-time / fade * 2.4)));
            }
        }

        return Settle(samples);
    }

    private static double[] Shutter()
    {
        var samples = new double[(int)(0.17 * Rate)];
        var random = new Random(3);
        foreach (var (at, strength) in ((double, double)[])[(0, 0.5), (0.075, 0.36)])
        {
            var smooth = 0.0;
            var start = (int)(at * Rate);
            for (var i = start; i < samples.Length; i++)
            {
                var time = (i - start) / (double)Rate;
                smooth += 0.45 * ((random.NextDouble() * 2) - 1 - smooth);
                samples[i] += strength * ((smooth * Math.Exp(-time / 0.009)) + (0.35 * Math.Sin(Math.Tau * 310 * time) * Math.Exp(-time / 0.012)));
            }
        }

        return Settle(samples);
    }

    private static double[] Rustle()
    {
        var samples = new double[(int)(0.42 * Rate)];
        var random = new Random(11);
        var (smooth, strength, next) = (0.0, 0.0, 0);
        for (var i = 0; i < samples.Length; i++)
        {
            if (i == next)
            {
                strength = 0.12 + (0.5 * random.NextDouble());
                next += (int)((0.012 + (0.04 * random.NextDouble())) * Rate);
            }

            strength *= 0.9988;
            smooth += 0.3 * ((random.NextDouble() * 2) - 1 - smooth);
            var place = i / (double)samples.Length;
            samples[i] = smooth * strength * Math.Sin(Math.PI * Math.Sqrt(place)) * 1.1;
        }

        return Settle(samples);
    }

    /// <summary>Сводит конец к тишине: оборванный звук щёлкает.</summary>
    private static double[] Settle(double[] samples)
    {
        const int tail = Rate / 100;
        for (var i = 0; i < tail; i++)
        {
            samples[^(i + 1)] *= i / (double)tail;
        }

        return samples;
    }

    private static byte[] Pack(double[] samples)
    {
        var file = new byte[Header + (samples.Length * 2)];
        var span = file.AsSpan();
        "RIFF"u8.CopyTo(span);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], file.Length - 8);
        "WAVEfmt "u8.CopyTo(span[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(span[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(span[22..], 1);
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], Rate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], Rate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(span[32..], 2);
        BinaryPrimitives.WriteInt16LittleEndian(span[34..], 16);
        "data"u8.CopyTo(span[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..], samples.Length * 2);
        for (var i = 0; i < samples.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(span[(Header + (i * 2))..], (short)(Math.Clamp(samples[i], -1, 1) * short.MaxValue));
        }

        return file;
    }
}
