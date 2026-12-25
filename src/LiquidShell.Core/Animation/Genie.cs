namespace LiquidShell.Core.Animation;

/// <summary>
/// Форма окна, которое втягивается в Dock, как джинн в лампу. Сначала низ окна вытягивается
/// к значку и сужается, затем всё окно соскальзывает по этому изгибу внутрь.
/// </summary>
/// <param name="Bend">Насколько строки уже изогнуты к значку: 0 — окно прямое.</param>
/// <param name="Bottom">Где низ окна без учёта сдвига.</param>
/// <param name="Shift">Насколько содержимое соскользнуло вниз.</param>
/// <param name="Opacity">Окно растворяется только у самого значка.</param>
public readonly record struct Genie(float Bend, float Bottom, float Shift, float Opacity)
{
    /// <param name="progress">0 — окно на месте, 1 — целиком в значке.</param>
    /// <param name="spot">Высота значка на экране.</param>
    public static Genie At(float top, float bottom, float spot, double progress)
    {
        var bend = Smooth(progress / 0.45);
        return new Genie(
            (float)bend,
            (float)(bottom + ((spot - bottom) * bend)),
            (float)((spot - top) * Smooth((progress - 0.18) / 0.82)),
            (float)(1 - Smooth((progress - 0.86) / 0.14)));
    }

    /// <summary>Плавный разгон и торможение; за пределами 0–1 стоит на месте.</summary>
    public static double Smooth(double value)
    {
        var x = Math.Clamp(value, 0, 1);
        return x * x * (3 - (2 * x));
    }
}