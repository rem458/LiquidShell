namespace LiquidShell.Core.Media;

/// <summary>Делит длинную строку песни на ряды примерно одной ширины.</summary>
public static class LineBreaker
{
    /// <param name="measure">Ширина текста.</param>
    /// <param name="most">Больше рядов не бывает: остаток целиком уходит в последний.</param>
    public static IReadOnlyList<string> Split(string text, float width, int most, Func<string, float> measure)
    {
        if (text.Length == 0 || measure(text) <= width)
        {
            return [text];
        }

        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var best = Fill(words, width, most, measure);

        // Одинокое слово во втором ряду некрасиво: сужаем ряды, пока их число не растёт
        for (var narrow = width * 0.95f; narrow > width * 0.4f; narrow -= width * 0.05f)
        {
            var next = Fill(words, narrow, most, measure);
            if (next.Count > best.Count || next.Any(row => measure(row) > narrow))
            {
                break;
            }

            best = next;
        }

        return best;
    }

    private static List<string> Fill(string[] words, float width, int most, Func<string, float> measure)
    {
        var rows = new List<string>();
        foreach (var word in words)
        {
            if (rows.Count > 0 && (rows.Count == most || measure($"{rows[^1]} {word}") <= width))
            {
                rows[^1] += " " + word;
            }
            else
            {
                rows.Add(word);
            }
        }

        return rows;
    }
}
