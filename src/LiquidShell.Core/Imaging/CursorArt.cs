namespace LiquidShell.Core.Imaging;

/// <summary>Вид курсора. Числа — номера системных курсоров Windows.</summary>
public enum CursorShape
{
    Arrow = 32512,
    Text = 32513,
    Wait = 32514,
    Cross = 32515,
    Up = 32516,
    SizeFalling = 32642,
    SizeRising = 32643,
    SizeHorizontal = 32644,
    SizeVertical = 32645,
    Move = 32646,
    Forbidden = 32648,
    Hand = 32649,
    Working = 32650,
    Help = 32651,
}

/// <summary>
/// Курсоры в духе macOS: чёрная стрелка с белой каймой и мягкой тенью. Нарисованы формулами:
/// файлы Apple распространять нельзя. Координаты — на поле 32×32.
/// </summary>
public static class CursorArt
{
    private const int Black = 0x000000;
    private const int White = 0xFFFFFF;
    private const int Frames = 12;
    private const float Border = 1.15f;

    private static readonly int[] Sizes = [32, 40, 48, 64, 96, 128];

    private static readonly ShotPoint[] ArrowOutline =
        [new(0f, 0f), new(0f, 16f), new(3.7f, 12.6f), new(6.3f, 18.5f), new(8.7f, 17.45f), new(6.2f, 11.7f), new(11.4f, 11.7f)];

    /// <summary>Слой рисунка: где он сплошной, решает расстояние до фигуры.</summary>
    /// <param name="Grow">Насколько фигура толще, чем задано.</param>
    /// <param name="Soft">Ширина размытого края.</param>
    private readonly record struct Layer(Func<float, float, float> Distance, int Color, float Alpha = 1f, float Grow = 0f, float Soft = 0f);

    /// <summary>Содержимое файла .cur или, если курсор движется, .ani.</summary>
    public static byte[] CreateFile(CursorShape shape) => IsAnimated(shape)
        ? Animation([.. Enumerable.Range(0, Frames).Select(frame => Still(shape, frame))])
        : Still(shape, 0);

    public static bool IsAnimated(CursorShape shape) => shape is CursorShape.Wait or CursorShape.Working;

    /// <summary>Точка курсора, которой он указывает.</summary>
    public static ShotPoint HotSpot(CursorShape shape) => shape switch
    {
        CursorShape.Arrow or CursorShape.Working or CursorShape.Help => new(5f, 4f),
        CursorShape.Hand => new(12.4f, 4f),
        CursorShape.Up => new(16f, 5f),
        _ => new(16f, 16f),
    };

    /// <summary>Рисунок: BGRA, цвет не умножен на прозрачность.</summary>
    public static byte[] Draw(CursorShape shape, int size, int frame = 0)
    {
        var layers = Layers(shape, frame);
        var scale = size / 32f;
        var data = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var (px, py) = ((x + 0.5f) / scale, (y + 0.5f) / scale);
                var (red, green, blue, alpha) = (0f, 0f, 0f, 0f);
                foreach (var layer in layers)
                {
                    var edge = (layer.Distance(px, py) - layer.Grow) * scale;
                    var cover = Math.Clamp(0.5f - (edge / Math.Max(1f, layer.Soft * scale)), 0f, 1f) * layer.Alpha;
                    if (cover <= 0f)
                    {
                        continue;
                    }

                    red = (red * (1f - cover)) + (((layer.Color >> 16) & 255) * cover);
                    green = (green * (1f - cover)) + (((layer.Color >> 8) & 255) * cover);
                    blue = (blue * (1f - cover)) + ((layer.Color & 255) * cover);
                    alpha = (alpha * (1f - cover)) + cover;
                }

                if (alpha > 0.002f)
                {
                    var at = ((y * size) + x) * 4;
                    data[at] = (byte)Math.Clamp(blue / alpha, 0f, 255f);
                    data[at + 1] = (byte)Math.Clamp(green / alpha, 0f, 255f);
                    data[at + 2] = (byte)Math.Clamp(red / alpha, 0f, 255f);
                    data[at + 3] = (byte)MathF.Round(alpha * 255f);
                }
            }
        }

        return data;
    }

    private static List<Layer> Layers(CursorShape shape, int frame)
    {
        var spot = HotSpot(shape);
        float Pointer(float x, float y) => Polygon(ArrowOutline, x - spot.X, y - spot.Y);
        switch (shape)
        {
            case CursorShape.Arrow:
                return Outlined(Pointer);

            case CursorShape.Working:
                return [.. Outlined(Pointer), .. Spinner(22.5f, 22.5f, 0.52f, frame)];

            case CursorShape.Wait:
                return Spinner(16f, 16f, 1f, frame);

            case CursorShape.Help:
                float Badge(float x, float y) => Circle(x, y, 22f, 22.5f) - 5.4f;
                float Question(float x, float y) => Math.Min(
                    Math.Min(Path(x, y, 0.62f, new(20.3f, 20.9f), new(20.8f, 19.8f), new(22f, 19.4f), new(23.3f, 19.9f), new(23.6f, 21.1f), new(22.9f, 22.2f), new(22f, 23f), new(22f, 23.7f)),
                        Circle(x, y, 22f, 25.6f) - 0.75f), 99f);
                return [.. Outlined(Pointer), .. Outlined(Badge), new(Question, White)];

            case CursorShape.Text:
                return Crisp((x, y) => Math.Min(
                    Path(x, y, 0.6f, new(16f, 8.6f), new(16f, 23.4f)),
                    Math.Min(
                        Path(x, y, 0.6f, new(12.9f, 7f), new(14.8f, 7.3f), new(16f, 8.6f), new(17.2f, 7.3f), new(19.1f, 7f)),
                        Path(x, y, 0.6f, new(12.9f, 25f), new(14.8f, 24.7f), new(16f, 23.4f), new(17.2f, 24.7f), new(19.1f, 25f)))));

            case CursorShape.Cross:
                return Crisp((x, y) => Math.Min(Path(x, y, 0.55f, new(16f, 6f), new(16f, 26f)), Path(x, y, 0.55f, new(6f, 16f), new(26f, 16f))));

            case CursorShape.Up:
                return Outlined((x, y) => Polygon(
                    [new(16f, 5f), new(22f, 12f), new(17.7f, 12f), new(17.7f, 26f), new(14.3f, 26f), new(14.3f, 12f), new(10f, 12f)], x, y));

            case CursorShape.SizeHorizontal:
                return Outlined((x, y) => DoubleArrow(x, y, 0f, 11f));

            case CursorShape.SizeVertical:
                return Outlined((x, y) => DoubleArrow(x, y, MathF.PI / 2f, 11f));

            case CursorShape.SizeFalling:
                return Outlined((x, y) => DoubleArrow(x, y, MathF.PI / 4f, 11f));

            case CursorShape.SizeRising:
                return Outlined((x, y) => DoubleArrow(x, y, -MathF.PI / 4f, 11f));

            case CursorShape.Move:
                return Outlined((x, y) => Math.Min(DoubleArrow(x, y, 0f, 12f), DoubleArrow(x, y, MathF.PI / 2f, 12f)));

            case CursorShape.Forbidden:
                return Outlined((x, y) => Math.Min(
                    Math.Abs(Circle(x, y, 16f, 16f) - 8f) - 1.5f, Path(x, y, 1.5f, new(10.4f, 10.4f), new(21.6f, 21.6f))));

            case CursorShape.Hand:
                return
                [
                    new((x, y) => Hand(x, y - 0.9f), Black, 0.3f, 1f, 3.2f),
                    new(Hand, Black, Grow: 1.05f),
                    new(Hand, White),
                    new((x, y) => Math.Min(
                        Path(x, y, 0.42f, new(14.4f, 13.4f), new(14.4f, 17f)),
                        Math.Min(Path(x, y, 0.42f, new(17.8f, 14f), new(17.8f, 17.2f)), Path(x, y, 0.42f, new(21.1f, 15f), new(21.1f, 17.6f)))), Black),
                ];

            default:
                throw new ArgumentOutOfRangeException(nameof(shape));
        }
    }

    /// <summary>Тонкие линии проходят по середине точки экрана, а не между точками, поэтому не бледнеют.</summary>
    private static List<Layer> Crisp(Func<float, float, float> figure) => Outlined((x, y) => figure(x - 0.5f, y - 0.5f), 0.9f);

    private static List<Layer> Outlined(Func<float, float, float> figure, float border = Border) =>
    [
        new((x, y) => figure(x, y - 0.9f), Black, 0.3f, border, 3.2f),
        new(figure, White, Grow: border),
        new(figure, Black),
    ];

    /// <summary>Кисть с вытянутым указательным пальцем.</summary>
    private static float Hand(float x, float y)
    {
        var fingers = Math.Min(
            Math.Min(Path(x, y, 1.75f, new(12.4f, 5.8f), new(12.4f, 17f)), Path(x, y, 1.7f, new(16.1f, 12.4f), new(16.1f, 18f))),
            Math.Min(Path(x, y, 1.65f, new(19.5f, 13.1f), new(19.5f, 18f)), Path(x, y, 1.5f, new(22.6f, 14.4f), new(22.6f, 19f))));
        var thumb = Path(x, y, 1.7f, new(7.6f, 16.6f), new(9.3f, 17.6f), new(12.4f, 22f));

        // Ладонь — скруглённый прямоугольник
        const float radius = 4.6f;
        var (qx, qy) = (Math.Abs(x - 17.4f) - 6.75f + radius, Math.Abs(y - 21f) - 5.4f + radius);
        var palm = MathF.Sqrt(MathF.Pow(Math.Max(qx, 0f), 2f) + MathF.Pow(Math.Max(qy, 0f), 2f)) + Math.Min(Math.Max(qx, qy), 0f) - radius;
        return Math.Min(Math.Min(fingers, thumb), palm);
    }

    private static float DoubleArrow(float x, float y, float angle, float reach)
    {
        var (sin, cos) = MathF.SinCos(angle);
        var (dx, dy) = (x - 16f, y - 16f);
        var (u, v) = (Math.Abs((dx * cos) + (dy * sin)), (dy * cos) - (dx * sin));
        return Polygon([new(reach, 0f), new(reach - 5f, 5f), new(reach - 5f, 1.35f), new(-1f, 1.35f), new(-1f, -1.35f), new(reach - 5f, -1.35f), new(reach - 5f, -5f)], u, v);
    }

    /// <summary>Лепестки ожидания: самый тёмный бежит по кругу.</summary>
    private static List<Layer> Spinner(float x, float y, float scale, int frame)
    {
        var layers = new List<Layer>();
        for (var i = 0; i < Frames; i++)
        {
            var (sin, cos) = MathF.SinCos(i * 2f * MathF.PI / Frames);
            ShotPoint from = new(x + (sin * 4.6f * scale), y - (cos * 4.6f * scale));
            ShotPoint to = new(x + (sin * 9f * scale), y - (cos * 9f * scale));
            var age = (frame - i + Frames) % Frames / (float)Frames;
            float Petal(float px, float py) => Path(px, py, 1.05f * scale, from, to);
            layers.Add(new Layer(Petal, White, 0.85f, 0.75f));
            layers.Add(new Layer(Petal, 0x1C1C1E, 1f - (0.82f * age)));
        }

        return layers;
    }

    // --- Расстояния до фигур: внутри отрицательные -------------------------------

    private static float Circle(float x, float y, float centerX, float centerY) =>
        MathF.Sqrt(((x - centerX) * (x - centerX)) + ((y - centerY) * (y - centerY)));

    private static float Path(float x, float y, float radius, params ReadOnlySpan<ShotPoint> points)
    {
        var best = float.MaxValue;
        for (var i = 1; i < points.Length; i++)
        {
            best = Math.Min(best, ShotPainter.Distance(x, y, points[i - 1], points[i]));
        }

        return best - radius;
    }

    private static float Polygon(ReadOnlySpan<ShotPoint> points, float x, float y)
    {
        var best = float.MaxValue;
        var inside = false;
        for (int i = 0, previous = points.Length - 1; i < points.Length; previous = i++)
        {
            var (a, b) = (points[previous], points[i]);
            best = Math.Min(best, ShotPainter.Distance(x, y, a, b));
            if ((a.Y > y) != (b.Y > y) && x < ((b.X - a.X) * (y - a.Y) / (b.Y - a.Y)) + a.X)
            {
                inside = !inside;
            }
        }

        return inside ? -best : best;
    }

    // --- Файлы курсоров ----------------------------------------------------------

    private static byte[] Still(CursorShape shape, int frame)
    {
        // У движущегося курсора много кадров, поэтому размеров меньше
        var sizes = IsAnimated(shape) ? [32, 48, 64] : Sizes;
        var spot = HotSpot(shape);
        var images = sizes.Select(size => Bitmap(Draw(shape, size, frame), size)).ToArray();
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((ushort)0);
        writer.Write((ushort)2); // курсор
        writer.Write((ushort)sizes.Length);
        var offset = 6 + (16 * sizes.Length);
        for (var i = 0; i < sizes.Length; i++)
        {
            writer.Write((byte)sizes[i]);
            writer.Write((byte)sizes[i]);
            writer.Write((ushort)0);
            writer.Write((ushort)(spot.X * sizes[i] / 32f));
            writer.Write((ushort)(spot.Y * sizes[i] / 32f));
            writer.Write(images[i].Length);
            writer.Write(offset);
            offset += images[i].Length;
        }

        foreach (var image in images)
        {
            writer.Write(image);
        }

        return stream.ToArray();
    }

    private static byte[] Bitmap(byte[] pixels, int size)
    {
        var maskStride = (size + 31) / 32 * 4;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(40);
        writer.Write(size);
        writer.Write(size * 2); // картинка вместе с маской
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(0);
        writer.Write((size * size * 4) + (maskStride * size));
        writer.Write(0L);
        writer.Write(0L);
        for (var y = size - 1; y >= 0; y--)
        {
            writer.Write(pixels, y * size * 4, size * 4);
        }

        writer.Write(new byte[maskStride * size]); // прозрачность берётся из самой картинки
        return stream.ToArray();
    }

    private static byte[] Animation(IReadOnlyList<byte[]> frames)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(0); // длина станет известна в конце
        writer.Write("ACONanih"u8);
        writer.Write(36);
        writer.Write(36);
        writer.Write(frames.Count);
        writer.Write(frames.Count);
        writer.Write(0L);
        writer.Write(0L);
        writer.Write(5); // кадр держится 5/60 секунды
        writer.Write(1); // кадры — готовые файлы курсоров
        writer.Write("LIST"u8);
        writer.Write(4 + frames.Sum(frame => 8 + frame.Length + (frame.Length % 2)));
        writer.Write("fram"u8);
        foreach (var frame in frames)
        {
            writer.Write("icon"u8);
            writer.Write(frame.Length);
            writer.Write(frame);
            if (frame.Length % 2 == 1)
            {
                writer.Write((byte)0);
            }
        }

        writer.Seek(4, SeekOrigin.Begin);
        writer.Write((int)stream.Length - 8);
        return stream.ToArray();
    }
}