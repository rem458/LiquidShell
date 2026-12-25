using System.Globalization;
using System.Text.RegularExpressions;

namespace LiquidShell.Core.Media;

/// <summary>Строка песни и момент, когда её поют.</summary>
public readonly record struct LyricLine(TimeSpan Time, string Text);

/// <summary>Разбирает текст песни с метками времени (формат LRC).</summary>
public static partial class Lyrics
{
    /// <summary>Строки по порядку. Строка без метки пропускается: неизвестно, когда её показать.</summary>
    public static IReadOnlyList<LyricLine> Parse(string? text)
    {
        var lines = new List<LyricLine>();
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var line = raw.Trim();
            var times = new List<TimeSpan>();
            for (var mark = Mark().Match(line); mark.Success; mark = Mark().Match(line))
            {
                var seconds = double.Parse(mark.Groups[2].Value.Replace(':', '.'), CultureInfo.InvariantCulture);
                times.Add(TimeSpan.FromSeconds((int.Parse(mark.Groups[1].Value, CultureInfo.InvariantCulture) * 60) + seconds));
                line = line[mark.Length..].TrimStart();
            }

            lines.AddRange(times.Select(time => new LyricLine(time, line)));
        }

        return [.. lines.OrderBy(line => line.Time)];
    }

    /// <summary>Номер строки, которую поют в этот момент; −1 до начала.</summary>
    public static int IndexAt(IReadOnlyList<LyricLine> lines, TimeSpan position)
    {
        var (low, high) = (0, lines.Count);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (lines[middle].Time <= position)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low - 1;
    }

    [GeneratedRegex(@"^\[(\d{1,3}):(\d{1,2}(?:[.:]\d{1,3})?)\]")]
    private static partial Regex Mark();
}