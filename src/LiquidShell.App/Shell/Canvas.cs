using System.Numerics;
using System.Text.RegularExpressions;
using LiquidShell.Core.Settings;
using LiquidShell.Rendering.Composition;
using SharpGen.Runtime;
using Vortice.Direct2D1;
using Vortice.Direct3D11;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace LiquidShell.App.Shell;

/// <summary>Прямоугольник в логических пикселях.</summary>
internal readonly record struct Box(float X, float Y, float Width, float Height)
{
    public float Right => X + Width;

    public float Bottom => Y + Height;

    public float CenterX => X + (Width / 2f);

    public float CenterY => Y + (Height / 2f);

    public bool Contains(float x, float y) => x >= X && x < Right && y >= Y && y < Bottom;

    public Box Inset(float x, float y) => new(X + x, Y + y, Width - (2 * x), Height - (2 * y));

    public Rect ToRect() => new(X, Y, Width, Height);

    public System.Drawing.RectangleF ToRectangle() => new(X, Y, Width, Height);

    public static Box Centered(float x, float y, float width, float height) =>
        new(x - (width / 2f), y - (height / 2f), width, height);
}

internal enum Align
{
    Left,
    Center,
    Right,
}

/// <summary>Растровое изображение в памяти: BGRA, цвет умножен на прозрачность.</summary>
internal sealed record Pixels(int Width, int Height, byte[] Data);

/// <summary>Текст, уже разложенный по строкам.</summary>
internal sealed class Paragraph(string text, IDWriteTextLayout layout) : IDisposable
{
    public IDWriteTextLayout Layout => layout;

    public float Height { get; } = layout.Metrics.Height;

    /// <summary>Место курсора перед знаком с этим номером.</summary>
    public Box PlaceOf(int position)
    {
        layout.HitTestTextPosition((uint)position, false, out var x, out var y, out var metrics);
        return new Box(x, y, 0f, metrics.Height);
    }

    /// <summary>Ближайшее к точке место между знаками.</summary>
    public int PositionAt(float x, float y)
    {
        layout.HitTestPoint(x, y, out var trailing, out _, out var metrics);
        var position = (int)metrics.TextPosition;
        return trailing && !(position < text.Length && text[position] == '\n') ? Math.Min(text.Length, position + (int)metrics.Length) : position;
    }

    /// <summary>Прямоугольники, которые занимает часть текста: по одному на строку.</summary>
    public IEnumerable<Box> RangeOf(int start, int length)
    {
        var parts = new HitTestMetrics[layout.Metrics.LineCount + 8];
        layout.HitTestTextRange((uint)start, (uint)length, 0f, 0f, parts, out var count).CheckError();
        return parts.Take((int)count).Select(part => new Box(part.Left, part.Top, part.Width, part.Height));
    }

    public void Dispose() => layout.Dispose();
}

/// <summary>
/// Рисование текста, фигур и значков. Один экземпляр на поток оболочки:
/// форматы текста и загруженные картинки общие для всех панелей.
/// </summary>
internal sealed partial class Canvas(GraphicsDevice graphics) : IDisposable
{
    private const string TextFont = "Segoe UI Variable Text";
    private const string DisplayFont = "Segoe UI Variable Display";
    private const string CodeFont = "Cascadia Mono";
    private const string IconFont = "Segoe Fluent Icons";

    private const float InterScale = 0.95f; // буквы Inter крупнее при том же размере

    private readonly IDWriteFactory _writer = DWrite.DWriteCreateFactory<IDWriteFactory>();
    private readonly Dictionary<(string Font, float Size, FontWeight Weight, Align Align, bool Wrap), IDWriteTextFormat> _formats = [];
    private readonly Dictionary<Pixels, ID2D1Bitmap> _images = [];
    private readonly Dictionary<(string Text, float Size, FontWeight Weight), float> _widths = [];
    private PanelFontFile? _inter;
    private IDWriteTypography? _evenDigits;
    private bool _usesInter;
    private ID2D1DeviceContext _context = null!;
    private ID2D1SolidColorBrush? _brush;
    private ID2D1PathGeometry? _drop;
    private Matrix3x2 _base;

    /// <summary>Выбирает шрифт всех надписей. Если свой шрифт не загрузился, остаётся шрифт Windows.</summary>
    /// <returns>false, если шрифт загрузить не удалось.</returns>
    public bool UseFont(PanelFont font)
    {
        var wanted = font == PanelFont.Inter;
        if (wanted == _usesInter)
        {
            return true;
        }

        if (wanted && _inter is null)
        {
            try
            {
                _inter = new PanelFontFile(_writer, AppFont.Read());
            }
            catch (Exception error) when (error is SharpGenException or InvalidOperationException)
            {
                return false;
            }
        }

        _usesInter = wanted;
        foreach (var format in _formats.Values)
        {
            format.Dispose();
        }

        _formats.Clear();
        _widths.Clear();
        return true;
    }

    /// <summary>Начинает рисование панели. Координаты отсчитываются от её левого верхнего угла.</summary>
    public void Begin(CompositionSurface surface, Vector2 origin, float scale)
    {
        _context = surface.Canvas;
        _brush ??= _context.CreateSolidColorBrush(Theme.White(1f));
        _base = Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(origin);
        _context.BeginDraw();
        _context.Transform = _base;
    }

    public void End() => _context.EndDraw().CheckError();

    /// <summary>Временно масштабирует рисунок относительно точки.</summary>
    public void PushScale(float scale, float x, float y) =>
        _context.Transform = Matrix3x2.CreateScale(scale, new Vector2(x, y)) * _base;

    /// <summary>Сдвигает начало координат до <see cref="PopScale"/>.</summary>
    public void PushShift(float x, float y) => _context.Transform = Matrix3x2.CreateTranslation(x, y) * _base;

    public void PopScale() => _context.Transform = _base;

    public void PushClip(Box box) => _context.PushAxisAlignedClip(box.ToRect(), AntialiasMode.PerPrimitive);

    public void PopClip() => _context.PopAxisAlignedClip();

    /// <summary>Всё нарисованное до <see cref="PopOpacity"/> становится полупрозрачным.</summary>
    public void PushOpacity(Box box, float opacity)
    {
        var layer = new LayerParameters1
        {
            ContentBounds = box.ToRect(), Opacity = opacity, MaskAntialiasMode = AntialiasMode.PerPrimitive, MaskTransform = Matrix3x2.Identity,
        };
        _context.PushLayer(ref layer, null);
    }

    public void PopOpacity() => _context.PopLayer();

    public void Fill(Box box, float radius, Color4 color)
    {
        if (radius <= 0f)
        {
            _context.FillRectangle(box.ToRect(), Brush(color));
            return;
        }

        radius = Math.Min(radius, Math.Min(box.Width, box.Height) / 2f);
        _context.FillRoundedRectangle(new RoundedRectangle(box.ToRectangle(), radius, radius), Brush(color));
    }

    /// <summary>Заливка, которая плавно меняет цвет сверху вниз.</summary>
    public void Gradient(Box box, float radius, Color4 top, Color4 bottom)
    {
        using var stops = _context.CreateGradientStopCollection([new GradientStop(0f, top), new GradientStop(1f, bottom)]);
        using var brush = _context.CreateLinearGradientBrush(new LinearGradientBrushProperties(new Vector2(box.X, box.Y), new Vector2(box.X, box.Bottom)), stops);
        _context.FillRoundedRectangle(new RoundedRectangle(box.ToRectangle(), radius, radius), brush);
    }

    public void Stroke(Box box, float radius, Color4 color, float width = 1f)
    {
        var inner = box.Inset(width / 2f, width / 2f);
        radius = Math.Min(radius, Math.Min(inner.Width, inner.Height) / 2f);
        _context.DrawRoundedRectangle(new RoundedRectangle(inner.ToRectangle(), radius, radius), Brush(color), width);
    }

    public void Circle(float x, float y, float radius, Color4 color) =>
        _context.FillEllipse(new Ellipse(new Vector2(x, y), radius, radius), Brush(color));

    /// <summary>Капля — знак программы. Высота около 15.</summary>
    public void Drop(float x, float y, Color4 color)
    {
        if (_drop is null)
        {
            using var factory = _context.Factory;
            _drop = factory.CreatePathGeometry();
            using var sink = _drop.Open();
            sink.BeginFigure(new Vector2(0f, -8f), FigureBegin.Filled);
            sink.AddBezier(new BezierSegment { Point1 = new(1.4f, -4.6f), Point2 = new(5.2f, -1.4f), Point3 = new(5.2f, 2f) });
            sink.AddArc(new ArcSegment
            {
                Point = new(-5.2f, 2f), Size = new(5.2f, 5.2f), SweepDirection = SweepDirection.Clockwise, ArcSize = ArcSize.Small,
            });
            sink.AddBezier(new BezierSegment { Point1 = new(-5.2f, -1.4f), Point2 = new(-1.4f, -4.6f), Point3 = new(0f, -8f) });
            sink.EndFigure(FigureEnd.Closed);
            sink.Close();
        }

        _context.Transform = Matrix3x2.CreateTranslation(x, y) * _base;
        _context.FillGeometry(_drop, Brush(color));
        _context.Transform = _base;
    }

    /// <summary>Мягкое пятно, которое от середины к краям сходит на нет.</summary>
    public void Shade(float x, float y, float radiusX, float radiusY, Color4 color)
    {
        using var stops = _context.CreateGradientStopCollection(
            [new GradientStop(0f, color), new GradientStop(0.6f, color), new GradientStop(1f, new Color4(color.R, color.G, color.B, 0f))]);
        using var brush = _context.CreateRadialGradientBrush(new RadialGradientBrushProperties(new Vector2(x, y), default, radiusX, radiusY), stops);
        _context.FillRectangle(new Box(x - radiusX, y - radiusY, 2f * radiusX, 2f * radiusY).ToRect(), brush);
    }

    public void Line(float x1, float y1, float x2, float y2, Color4 color, float width = 1f) =>
        _context.DrawLine(new Vector2(x1, y1), new Vector2(x2, y2), Brush(color), width);

    /// <summary>Строка с многоточием, если не помещается. По вертикали стоит по центру.</summary>
    public void Text(
        string text, Box box, float size, Color4 color, FontWeight weight = FontWeight.Normal, Align align = Align.Left,
        bool wrap = false)
    {
        if (text.Length == 0 || box.Width <= 0f)
        {
            return;
        }

        if (HasTicking(text))
        {
            using var layout = Layout(text, size, weight, align, wrap, box.Width, box.Height);
            _context.PushAxisAlignedClip(box.ToRect(), AntialiasMode.PerPrimitive);
            _context.DrawTextLayout(new Vector2(box.X, box.Y), layout, Brush(color), DrawTextOptions.EnableColorFont);
            _context.PopAxisAlignedClip();
        }
        else
        {
            _context.DrawText(
                text, Format(size >= 20f ? DisplayFont : TextFont, size, weight, align, wrap), box.ToRect(), Brush(color),
                DrawTextOptions.Clip | DrawTextOptions.EnableColorFont, Vortice.DCommon.MeasuringMode.Natural);
        }
    }

    /// <summary>
    /// Часы и таймеры: в Inter цифры разной ширины, и строка дёргалась бы каждую секунду.
    /// Для таких строк включаются цифры одной ширины.
    /// </summary>
    private bool HasTicking(string text) => _usesInter && Time().IsMatch(text);

    [GeneratedRegex(@"\d:\d\d")]
    private static partial Regex Time();

    private IDWriteTextLayout Layout(string text, float size, FontWeight weight, Align align, bool wrap, float width, float height)
    {
        var layout = _writer.CreateTextLayout(text, Format(size >= 20f ? DisplayFont : TextFont, size, weight, align, wrap), width, height);
        if (HasTicking(text))
        {
            if (_evenDigits is null)
            {
                _evenDigits = _writer.CreateTypography();
                _evenDigits.AddFontFeature(new FontFeature { NameTag = FontFeatureTag.TabularFigures, Parameter = 1 });
            }

            layout.SetTypography(_evenDigits, new TextRange(0, (uint)text.Length));
        }

        return layout;
    }

    public void Glyph(string glyph, Box box, float size, Color4 color)
    {
        if (glyph == Glyphs.Snowflake)
        {
            Snowflake(box.CenterX, box.CenterY, size * 0.52f, color);
            return;
        }

        DrawGlyph(glyph, box, size, color);
    }

    private void Snowflake(float x, float y, float radius, Color4 color)
    {
        var width = Math.Max(1.1f, radius * 0.17f);
        for (var i = 0; i < 6; i++)
        {
            var angle = (i * MathF.PI / 3f) + (MathF.PI / 6f);
            var (ray, fork) = (Point(angle, radius), Point(angle, radius * 0.52f));
            Line(x, y, ray.X, ray.Y, color, width);
            foreach (var side in (float[])[-1f, 1f])
            {
                var (dx, dy) = (MathF.Cos(angle + (side * 0.95f)) * radius * 0.36f, MathF.Sin(angle + (side * 0.95f)) * radius * 0.36f);
                Line(fork.X, fork.Y, fork.X + dx, fork.Y + dy, color, width);
            }
        }

        (float X, float Y) Point(float angle, float distance) => (x + (MathF.Cos(angle) * distance), y + (MathF.Sin(angle) * distance));
    }

    private void DrawGlyph(string glyph, Box box, float size, Color4 color) => _context.DrawText(
        glyph, Format(IconFont, size, FontWeight.Normal, Align.Center, false), box.ToRect(), Brush(color),
        DrawTextOptions.None, Vortice.DCommon.MeasuringMode.Natural);

    /// <summary>Ширина строки. Значения запоминаются: одни и те же подписи измеряются каждый кадр.</summary>
    public float Measure(string text, float size, FontWeight weight = FontWeight.Normal)
    {
        if (_widths.TryGetValue((text, size, weight), out var width))
        {
            return width;
        }

        if (_widths.Count > 2000)
        {
            _widths.Clear();
        }

        using var layout = Layout(text, size, weight, Align.Left, wrap: false, 10000f, 1000f);
        return _widths[(text, size, weight)] = layout.Metrics.WidthIncludingTrailingWhitespace;
    }

    /// <summary>Высота текста с переносами, но не больше указанного числа строк.</summary>
    public float MeasureHeight(string text, float size, float width, int maxLines, FontWeight weight = FontWeight.Normal)
    {
        using var layout = _writer.CreateTextLayout(
            text, Format(size >= 20f ? DisplayFont : TextFont, size, weight, Align.Left, true), width, 10000f);
        var metrics = layout.Metrics;
        return MathF.Ceiling(metrics.Height / Math.Max(1, metrics.LineCount) * Math.Min(maxLines, metrics.LineCount));
    }

    /// <summary>Освобождает видеопамять картинки, которая больше не нужна.</summary>
    public void Forget(Pixels pixels)
    {
        if (_images.Remove(pixels, out var bitmap))
        {
            bitmap.Dispose();
        }
    }

    public void Image(Pixels pixels, Box box, float opacity = 1f)
    {
        if (!_images.TryGetValue(pixels, out var bitmap))
        {
            if (_images.Count > 600)
            {
                ClearImages();
            }

            bitmap = Upload(pixels);
            _images[pixels] = bitmap;
        }

        _context.DrawBitmap(bitmap, box.ToRect(), opacity, InterpolationMode.HighQualityCubic, null, null);
    }

    /// <summary>Картинка, заполняющая скруглённый прямоугольник; выступающее обрезается.</summary>
    public void RoundImage(Pixels pixels, Box box, float radius)
    {
        if (!_images.TryGetValue(pixels, out var bitmap))
        {
            bitmap = _images[pixels] = Upload(pixels);
        }

        var scale = Math.Max(box.Width / pixels.Width, box.Height / pixels.Height);
        using var brush = _context.CreateBitmapBrush(
            bitmap, new BitmapBrushProperties1(ExtendMode.Clamp, ExtendMode.Clamp, InterpolationMode.HighQualityCubic),
            new BrushProperties(1f, Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(
                box.CenterX - (pixels.Width * scale / 2f), box.CenterY - (pixels.Height * scale / 2f))));
        _context.FillRoundedRectangle(new RoundedRectangle(box.ToRectangle(), radius, radius), brush);
    }

    /// <summary>Кадр видео из видеопамяти.</summary>
    public void Frame(ID3D11Texture2D texture, Box box)
    {
        using var surface = texture.QueryInterface<IDXGISurface>();
        using var bitmap = _context.CreateBitmapFromDxgiSurface(surface, new BitmapProperties1(
            new Vortice.DCommon.PixelFormat(Vortice.DXGI.Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Ignore)));
        _context.DrawBitmap(bitmap, box.ToRect(), 1f, InterpolationMode.Linear, null, null);
    }

    /// <summary>Готовит длинный текст: раскладка по строкам считается один раз, а не каждый кадр.</summary>
    /// <param name="plain">Обычный шрифт вместо моноширинного.</param>
    public Paragraph CreateParagraph(string text, float size, float width, bool plain = false) =>
        new(text, _writer.CreateTextLayout(text, Format(plain ? TextFont : CodeFont, size, FontWeight.Normal, Align.Left, true), width, float.MaxValue));

    public void Paragraph(Paragraph paragraph, float x, float y, Color4 color) =>
        _context.DrawTextLayout(new Vector2(x, y), paragraph.Layout, Brush(color), DrawTextOptions.EnableColorFont);

    private unsafe ID2D1Bitmap Upload(Pixels pixels)
    {
        fixed (byte* data = pixels.Data)
        {
            return _context.CreateBitmap(
                new SizeI(pixels.Width, pixels.Height), (nint)data, (uint)pixels.Width * 4,
                new BitmapProperties(new Vortice.DCommon.PixelFormat(
                    Vortice.DXGI.Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied)));
        }
    }

    private ID2D1SolidColorBrush Brush(Color4 color)
    {
        _brush!.Color = color;
        return _brush;
    }

    private IDWriteTextFormat Format(string font, float size, FontWeight weight, Align align, bool wrap)
    {
        var key = (font, size, weight, align, wrap);
        if (_formats.TryGetValue(key, out var format))
        {
            return format;
        }

        format = _usesInter && font != CodeFont && font != IconFont
            ? _writer.CreateTextFormat(AppFont.Name, _inter!.Collection, weight, FontStyle.Normal, FontStretch.Normal, size * InterScale, "")
            : _writer.CreateTextFormat(font, weight, FontStyle.Normal, FontStretch.Normal, size);
        format.ParagraphAlignment = wrap ? ParagraphAlignment.Near : ParagraphAlignment.Center;
        format.TextAlignment = align switch
        {
            Align.Center => TextAlignment.Center,
            Align.Right => TextAlignment.Trailing,
            _ => TextAlignment.Leading,
        };
        format.WordWrapping = wrap ? WordWrapping.Wrap : WordWrapping.NoWrap;
        using var ellipsis = _writer.CreateEllipsisTrimmingSign(format);
        format.SetTrimming(new Trimming { Granularity = TrimmingGranularity.Character }, ellipsis);
        return _formats[key] = format;
    }

    private void ClearImages()
    {
        foreach (var image in _images.Values)
        {
            image.Dispose();
        }

        _images.Clear();
    }

    public void Dispose()
    {
        _ = graphics;
        ClearImages();
        _brush?.Dispose();
        _drop?.Dispose();
        foreach (var format in _formats.Values)
        {
            format.Dispose();
        }

        _evenDigits?.Dispose();
        _inter?.Dispose();
        _writer.Dispose();
    }
}
