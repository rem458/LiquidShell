using System.Numerics;

namespace LiquidShell.Core.Animation;

/// <summary>
/// Форма окна, которое Dock засасывает изнутри. Первой проваливается полоса прямо над значком: из неё вытягивается
/// язычок до самого Dock. Потом бока собираются в горлышко, и окно стекает в него — середина раньше, края последними.
/// </summary>
/// <param name="Squeeze">Насколько сошлись бока: 0 — окно прямое, 1 — внизу осталось только горлышко.</param>
/// <param name="Neck">Где начинается горлышко: доля пути от верха окна до значка.</param>
/// <param name="Opacity">Окно растворяется только у самого значка.</param>
public readonly record struct Genie(float Squeeze, float Neck, float Opacity)
{
    private const double SinkDelay = 0.28;
    private const double SinkTime = 0.24;
    private const double SlideStart = 0.1;
    private const double SlideDelay = 0.24;
    private const double SlideTime = 1 - SlideStart;

    /// <summary>Времена из <see cref="Sink"/> и <see cref="Slide"/> для шейдера.</summary>
    public static (Vector4 Sink, Vector4 Slide) Timing(double progress) =>
        (new(0, (float)SinkDelay, (float)SinkTime, 0), new((float)SlideStart, (float)Lag(progress), (float)SlideTime, 0));

    /// <param name="progress">0 — окно на месте, 1 — целиком в значке.</param>
    public static Genie At(double progress) => new(
        (float)Smooth((progress - 0.1) / 0.42),
        (float)(0.8 * (1 - Smooth((progress - 0.08) / 0.44))),
        (float)(1 - Smooth((progress - 0.9) / 0.1)));

    /// <summary>Какую часть пути до значка прошёл нижний край.</summary>
    /// <param name="distance">Как далеко эта полоса окна от значка: 0 — прямо над ним, 1 — самый дальний край.</param>
    public static double Sink(double distance, double progress) => Smooth((progress - (SinkDelay * distance)) / SinkTime);

    /// <summary>Какую часть пути до значка прошёл верхний край.</summary>
    public static double Slide(double distance, double progress) => Smooth((progress - SlideStart - (Lag(progress) * distance)) / SlideTime);

    /// <summary>Края догоняют середину к концу пути, иначе от окна остались бы два острых уголка.</summary>
    private static double Lag(double progress) => SlideDelay * (1 - Smooth((progress - 0.35) / 0.45));

    /// <summary>Плавный разгон и торможение; за пределами 0–1 стоит на месте.</summary>
    public static double Smooth(double value)
    {
        var x = Math.Clamp(value, 0, 1);
        return x * x * (3 - (2 * x));
    }
}
