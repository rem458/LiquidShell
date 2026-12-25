namespace LiquidShell.Core.Imaging;

/// <summary>Инструмент разметки снимка.</summary>
public enum ShotTool
{
    Arrow,
    Frame,
    Pen,

    /// <summary>Закрывает область так, что прочитать её нельзя.</summary>
    Hide,
}

/// <summary>Точка снимка в его пикселях.</summary>
public readonly record struct ShotPoint(float X, float Y);

/// <summary>Одна пометка на снимке.</summary>
/// <param name="Points">Начало и конец, а у карандаша — весь путь.</param>
/// <param name="Color">Цвет 0xRRGGBB.</param>
/// <param name="Width">Толщина линии в пикселях снимка.</param>
public sealed record ShotMark(ShotTool Tool, IReadOnlyList<ShotPoint> Points, int Color, float Width);

/// <summary>Рисует пометки прямо по точкам снимка: BGRA, 4 байта на точку.</summary>
public static class ShotPainter
{
    /// <summary>Снимок со всеми пометками. Исходный не меняется.</summary>
    public static byte[] Render(byte[] source, int width, int height, IEnumerable<ShotMark> marks)
    {
        var data = (byte[])source.Clone();
        foreach (var mark in marks)
        {
            Apply(data, width, height, mark);
        }

        return data;
    }

    public static void Apply(byte[] data, int width, int height, ShotMark mark)
    {
        if (mark.Points.Count == 0)
        {
            return;
        }

        if (mark.Tool == ShotTool.Hide)
        {
            Hide(data, width, height, mark.Points[0], mark.Points[^1]);
        }
        else
        {
            Stroke(data, width, height, Segments(mark), mark.Color, mark.Width);
        }
    }

    /// <summary>Отрезки со скруглёнными концами, из которых состоит пометка.</summary>
    public static IReadOnlyList<(ShotPoint From, ShotPoint To)> Segments(ShotMark mark)
    {
        if (mark.Points.Count == 0)
        {
            return [];
        }

        var (from, to) = (mark.Points[0], mark.Points[^1]);
        switch (mark.Tool)
        {
            case ShotTool.Arrow:
                var length = MathF.Sqrt(MathF.Pow(to.X - from.X, 2f) + MathF.Pow(to.Y - from.Y, 2f));
                if (length < 1f)
                {
                    return [(from, to)];
                }

                var head = Math.Min(length * 0.6f, mark.Width * 5f);
                var angle = MathF.Atan2(from.Y - to.Y, from.X - to.X);
                return [(from, to), (to, Turn(0.52f)), (to, Turn(-0.52f))];
                ShotPoint Turn(float by) => new(to.X + (MathF.Cos(angle + by) * head), to.Y + (MathF.Sin(angle + by) * head));

            case ShotTool.Frame or ShotTool.Hide:
                var (second, fourth) = (new ShotPoint(to.X, from.Y), new ShotPoint(from.X, to.Y));
                return [(from, second), (second, to), (to, fourth), (fourth, from)];

            default:
                return mark.Points.Count == 1
                    ? [(from, from)]
                    : [.. Enumerable.Range(1, mark.Points.Count - 1).Select(i => (mark.Points[i - 1], mark.Points[i]))];
        }
    }

    private static void Stroke(byte[] data, int width, int height, IReadOnlyList<(ShotPoint From, ShotPoint To)> segments, int color, float thickness)
    {
        // Сначала покрытие, потом цвет: на стыках отрезков полупрозрачный край не должен темнеть
        var radius = Math.Max(thickness, 1f) / 2f;
        var margin = radius + 1f;
        var left = Math.Clamp((int)(segments.Min(line => Math.Min(line.From.X, line.To.X)) - margin), 0, width);
        var top = Math.Clamp((int)(segments.Min(line => Math.Min(line.From.Y, line.To.Y)) - margin), 0, height);
        var right = Math.Clamp((int)MathF.Ceiling(segments.Max(line => Math.Max(line.From.X, line.To.X)) + margin), 0, width);
        var bottom = Math.Clamp((int)MathF.Ceiling(segments.Max(line => Math.Max(line.From.Y, line.To.Y)) + margin), 0, height);
        if (right <= left || bottom <= top)
        {
            return;
        }

        var stride = right - left;
        var cover = new byte[stride * (bottom - top)];
        foreach (var (from, to) in segments)
        {
            var x1 = Math.Clamp((int)(Math.Min(from.X, to.X) - margin), left, right);
            var x2 = Math.Clamp((int)MathF.Ceiling(Math.Max(from.X, to.X) + margin), left, right);
            var y1 = Math.Clamp((int)(Math.Min(from.Y, to.Y) - margin), top, bottom);
            var y2 = Math.Clamp((int)MathF.Ceiling(Math.Max(from.Y, to.Y) + margin), top, bottom);
            for (var y = y1; y < y2; y++)
            {
                for (var x = x1; x < x2; x++)
                {
                    var value = (byte)(Math.Clamp(radius - Distance(x + 0.5f, y + 0.5f, from, to) + 0.5f, 0f, 1f) * 255f);
                    ref var known = ref cover[((y - top) * stride) + x - left];
                    known = Math.Max(known, value);
                }
            }
        }

        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < right; x++)
            {
                var share = cover[((y - top) * stride) + x - left];
                if (share == 0)
                {
                    continue;
                }

                var at = ((y * width) + x) * 4;
                data[at] = Mix(data[at], color & 255, share);
                data[at + 1] = Mix(data[at + 1], (color >> 8) & 255, share);
                data[at + 2] = Mix(data[at + 2], (color >> 16) & 255, share);
                data[at + 3] = Mix(data[at + 3], 255, share);
            }
        }

        static byte Mix(int under, int over, int share) => (byte)(((under * (255 - share)) + (over * share) + 127) / 255);
    }

    /// <summary>Расстояние от точки до отрезка.</summary>
    internal static float Distance(float x, float y, ShotPoint from, ShotPoint to)
    {
        var (dx, dy) = (to.X - from.X, to.Y - from.Y);
        var length = (dx * dx) + (dy * dy);
        var share = length <= 0f ? 0f : Math.Clamp((((x - from.X) * dx) + ((y - from.Y) * dy)) / length, 0f, 1f);
        var (ox, oy) = (x - from.X - (dx * share), y - from.Y - (dy * share));
        return MathF.Sqrt((ox * ox) + (oy * oy));
    }

    /// <summary>
    /// Мозаика. Обычную по цветам клеток иногда удаётся восстановить, поэтому здесь клетки почти сливаются
    /// со средним цветом области, а остаток перемешан случайным шумом.
    /// </summary>
    private static void Hide(byte[] data, int width, int height, ShotPoint from, ShotPoint to)
    {
        var left = Math.Clamp((int)Math.Min(from.X, to.X), 0, width);
        var right = Math.Clamp((int)MathF.Ceiling(Math.Max(from.X, to.X)), 0, width);
        var top = Math.Clamp((int)Math.Min(from.Y, to.Y), 0, height);
        var bottom = Math.Clamp((int)MathF.Ceiling(Math.Max(from.Y, to.Y)), 0, height);
        if (right <= left || bottom <= top)
        {
            return;
        }

        var whole = Average(data, width, left, top, right, bottom);
        var cell = Math.Max(12, Math.Min(right - left, bottom - top) / 4);
        var columns = Math.Max(1, (right - left) / cell); // узких клеток по краям не остаётся: по ним текст был бы заметнее
        var rows = Math.Max(1, (bottom - top) / cell);
        for (var i = 0; i < rows; i++)
        {
            for (var j = 0; j < columns; j++)
            {
                var (x, x2) = (left + ((right - left) * j / columns), left + ((right - left) * (j + 1) / columns));
                var (y, y2) = (top + ((bottom - top) * i / rows), top + ((bottom - top) * (i + 1) / rows));
                var own = Average(data, width, x, y, x2, y2);
                var noise = Random.Shared.Next(-14, 15);
                var blue = Blend(own.Blue, whole.Blue);
                var green = Blend(own.Green, whole.Green);
                var red = Blend(own.Red, whole.Red);
                for (var row = y; row < y2; row++)
                {
                    for (var column = x; column < x2; column++)
                    {
                        var at = ((row * width) + column) * 4;
                        (data[at], data[at + 1], data[at + 2], data[at + 3]) = (blue, green, red, 255);
                    }
                }

                byte Blend(int part, int all) => (byte)Math.Clamp((((part * 2) + (all * 8)) / 10) + noise, 0, 255);
            }
        }
    }

    private static (int Blue, int Green, int Red) Average(byte[] data, int width, int left, int top, int right, int bottom)
    {
        long blue = 0;
        long green = 0;
        long red = 0;
        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < right; x++)
            {
                var at = ((y * width) + x) * 4;
                blue += data[at];
                green += data[at + 1];
                red += data[at + 2];
            }
        }

        var count = Math.Max(1L, (long)(right - left) * (bottom - top));
        return ((int)(blue / count), (int)(green / count), (int)(red / count));
    }

    /// <summary>Увеличивает снимок вдвое: мелкий текст распознаётся заметно лучше.</summary>
    public static byte[] Double(byte[] source, int width, int height)
    {
        var data = new byte[width * height * 16];
        for (var y = 0; y < height * 2; y++)
        {
            var (y1, y2) = Near(y, height);
            for (var x = 0; x < width * 2; x++)
            {
                var (x1, x2) = Near(x, width);
                var at = ((y * width * 2) + x) * 4;
                for (var channel = 0; channel < 4; channel++)
                {
                    // Ближняя точка весит втрое больше дальней
                    data[at + channel] = (byte)(((9 * Point(x1, y1)) + (3 * Point(x2, y1)) + (3 * Point(x1, y2)) + Point(x2, y2) + 8) / 16);
                    int Point(int px, int py) => source[(((py * width) + px) * 4) + channel];
                }
            }
        }

        return data;

        static (int Near, int Far) Near(int value, int limit)
        {
            var near = value / 2;
            return (near, Math.Clamp(near + (value % 2 == 0 ? -1 : 1), 0, limit - 1));
        }
    }
}