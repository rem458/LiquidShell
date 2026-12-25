using System.Numerics;
using LiquidShell.Native.Windows;

namespace LiquidShell.App.Shell;

/// <summary>Раскладка живых миниатюр рядами: крупно, без искажений и без наложений.</summary>
internal static class WindowGrid
{
    private const float UnknownRatio = 1.4f;

    /// <summary>
    /// Миниатюра окна. Свёрнутые окна тоже её дают: Windows хранит их последний кадр.
    /// null, если картинки нет, например окно ни разу не показывалось.
    /// </summary>
    public static WindowThumbnail? Picture(nint destination, nint window)
    {
        const int smallest = 60; // меньше бывает только заглушка вместо окна
        var picture = WindowThumbnail.Create(destination, window);
        if (picture is null || picture.SourceSize is { Width: >= smallest, Height: >= smallest })
        {
            return picture;
        }

        picture.Dispose();
        return null;
    }

    /// <summary>Отношение ширины к высоте. Вытянутые окна ограничены, чтобы остались видны соседние.</summary>
    public static float Ratio(WindowThumbnail? picture) =>
        picture?.SourceSize is { Height: > 0 } size ? Math.Clamp((float)size.Width / size.Height, 0.5f, 2.2f) : UnknownRatio;

    /// <summary>Вписывает окно в отведённое место, не искажая пропорции.</summary>
    public static Box Fit(Box place, (int Width, int Height) source)
    {
        if (source.Width <= 0 || source.Height <= 0)
        {
            return place;
        }

        var scale = Math.Min(place.Width / source.Width, place.Height / source.Height);
        return Box.Centered(place.CenterX, place.CenterY, source.Width * scale, source.Height * scale);
    }

    /// <summary>
    /// Делит окна на ряды так, чтобы картинки вышли как можно крупнее.
    /// </summary>
    /// <param name="gap">Промежуток между соседями; половина остаётся и по краям.</param>
    /// <param name="caption">Место под каждым рядом для подписи.</param>
    /// <param name="maxHeight">Крупнее картинки не делаются.</param>
    /// <returns>Места картинок от левого верхнего угла и общий размер.</returns>
    public static (IReadOnlyList<Box> Places, Vector2 Size) Pack(
        IReadOnlyList<float> ratios, float width, float height, float gap, float caption, float maxHeight)
    {
        List<List<int>> best = [];
        var picture = 0f;
        for (var count = 1; count <= ratios.Count; count++)
        {
            var rows = Split(ratios, count);
            var size = Math.Min(maxHeight, (height / rows.Count) - caption);
            foreach (var row in rows)
            {
                size = Math.Min(size, (width - (row.Count * gap)) / row.Sum(index => ratios[index]));
            }

            if (size > picture + 0.5f)
            {
                (best, picture) = (rows, size);
            }
        }

        var places = new Box[ratios.Count];
        float RowWidth(List<int> row) => (row.Sum(index => ratios[index]) * picture) + (row.Count * gap);
        var total = best.Count == 0 ? 0f : best.Max(RowWidth);
        var y = 0f;
        foreach (var row in best)
        {
            var x = (total - RowWidth(row)) / 2f;
            foreach (var index in row)
            {
                places[index] = new Box(x + (gap / 2f), y, ratios[index] * picture, picture);
                x += places[index].Width + gap;
            }

            y += picture + caption;
        }

        return (places, new Vector2(total, y));
    }

    /// <summary>Раскладывает по рядам примерно равной ширины, сохраняя порядок.</summary>
    private static List<List<int>> Split(IReadOnlyList<float> ratios, int count)
    {
        var target = ratios.Sum() / count;
        List<List<int>> rows = [[]];
        var filled = 0f;
        for (var i = 0; i < ratios.Count; i++)
        {
            // Окно переходит в следующий ряд, если больше чем наполовину выступает за границу
            if (rows[^1].Count > 0 && rows.Count < count && filled + (ratios[i] / 2f) > target * rows.Count)
            {
                rows.Add([]);
            }

            rows[^1].Add(i);
            filled += ratios[i];
        }

        return rows;
    }
}
