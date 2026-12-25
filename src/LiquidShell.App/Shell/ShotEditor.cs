using System.IO;
using System.Runtime.InteropServices;
using LiquidShell.Core.Imaging;
using LiquidShell.Core.Settings;
using LiquidShell.Native.Shell;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace LiquidShell.App.Shell;

/// <summary>
/// Разметка снимка: стрелка, рамка, карандаш, замазывание и чтение текста.
/// Замазанное исчезает из самих точек картинки, а не закрывается сверху.
/// </summary>
internal sealed class ShotEditor : GlassPanel
{
    private const float Toolbar = 54f;
    private const float Side = 12f;
    private const float MinWidth = 776f;
    private const float LineWidth = 4f;
    private const int Escape = 0x1B;

    private static readonly int[] Colors = [0xFF3B30, 0xFFCC00, 0x34C759, 0x007AFF, 0xFFFFFF];

    private readonly ShellController _shell;
    private readonly List<ShotMark> _marks = [];
    private readonly List<ShotPoint> _points = [];
    private Pixels? _source;
    private Pixels? _picture;
    private Box _place;
    private ShotTool _tool = ShotTool.Arrow;
    private int _color = Colors[0];
    private bool _reading;

    public ShotEditor(ShellController shell)
        : base(shell.Host, "LiquidShell.ShotEditor", activatable: true) => _shell = shell;

    protected override GlassPreset Preset => Host.Settings.ControlCenter with { CornerRadius = 18f };

    protected override float OverlayStrength => Math.Min(1f, Host.Settings.GlassTint + 0.25f);

    protected override System.Numerics.Vector2 EntranceOrigin => new(0.5f, 0.5f);

    protected override float EntranceScale => 0.94f;

    internal int Marks => _marks.Count;

    /// <summary>Снимок вместе с пометками.</summary>
    internal Pixels? Picture => _picture;

    /// <param name="resume">Продолжить с прежними пометками.</param>
    public void Edit(Pixels picture, bool resume)
    {
        if (!resume || _source is null)
        {
            Reset();
            _source = _picture = picture;
        }

        _shell.ClosePanels();
        var (width, height) = (_source.Width, _source.Height);
        var scale = Math.Min(1f / Host.Scale, Math.Min(
            ((Host.ScreenWidth * 0.86f) - (2f * Side)) / width, ((Host.ScreenHeight * 0.84f) - Toolbar - Side) / height));
        var area = new Box(
            0f, 0f, MathF.Round(Math.Max(MinWidth, (width * scale) + (2f * Side))), MathF.Round(Math.Max(120f, height * scale) + Toolbar + Side));
        SetArea(area with
        {
            X = MathF.Round((Host.ScreenWidth - area.Width) / 2f),
            Y = MathF.Round(Math.Max(TopBar.Height + 8f, (Host.ScreenHeight - area.Height) * 0.42f)),
        });
        _place = Box.Centered(area.Width / 2f, Toolbar + ((area.Height - Toolbar - Side) / 2f), width * scale, height * scale);
        Open();
    }

    /// <summary>Снимок больше не нужен. Открытую разметку это не трогает.</summary>
    public void Forget()
    {
        if (!IsOpen)
        {
            Reset();
        }
    }

    private void Reset()
    {
        if (_picture is not null)
        {
            Host.Canvas.Forget(_picture);
        }

        _marks.Clear();
        _points.Clear();
        (_source, _picture) = (null, null);
    }

    // --- Рисование --------------------------------------------------------------

    protected override void Draw(Canvas canvas)
    {
        Zone(new Box(0f, 0f, Area.Width, Area.Height), "фон", () => { });
        DrawToolbar(canvas);
        if (_picture is not { } picture)
        {
            return;
        }

        canvas.Image(picture, _place);
        canvas.Stroke(_place, 0f, Theme.White(Theme.IsDark ? 0.14f : 0.4f));
        if (_points.Count > 0)
        {
            DrawUnfinished(canvas);
        }

        Zone(_place, "снимок", drag: Extend, released: Finish);
    }

    private void DrawToolbar(Canvas canvas)
    {
        var y = Toolbar / 2f;
        var close = Box.Centered(24f, y, 24f, 24f);
        canvas.Circle(close.CenterX, close.CenterY, 10f, Equals(Hover, "закрыть") ? Theme.ControlStrong : Theme.Control);
        canvas.Glyph(Glyphs.Close, close, 9f, Theme.Text);
        Zone(close, "закрыть", Discard);

        var x = 50f;
        foreach (var tool in Enum.GetValues<ShotTool>())
        {
            var box = new Box(x, y - 16f, 38f, 32f);
            var chosen = tool == _tool;
            canvas.Fill(box, 9f, chosen ? Theme.Accent : Equals(Hover, tool) ? Theme.ControlStrong : Theme.Control);
            DrawTool(canvas, tool, box, chosen ? Theme.OnAccent : Theme.Text);
            Zone(box, tool, () => _tool = tool);
            x = box.Right + 5f;
        }

        x += 12f;
        foreach (var color in Colors)
        {
            var box = Box.Centered(x + 11f, y, 24f, 30f);
            if (color == _color)
            {
                canvas.Stroke(Box.Centered(box.CenterX, y, 22f, 22f), 11f, Theme.Text, 1.8f);
            }

            canvas.Circle(box.CenterX, y, 7.5f, Theme.Rgb(color));
            canvas.Stroke(Box.Centered(box.CenterX, y, 15f, 15f), 7.5f, Theme.Black(0.2f));
            Zone(box, ("цвет", color), () => _color = color);
            x += 26f;
        }

        var undo = new Box(x + 8f, y - 16f, 34f, 32f);
        canvas.Glyph(Glyphs.Undo, undo, 15f, _marks.Count == 0 ? Theme.Tertiary : Equals(Hover, "отменить") ? Theme.Accent : Theme.Text);
        Zone(undo, "отменить", Undo);

        var right = Area.Width - Side;
        Button(Tr("Копировать"), Copy, accent: true);
        Button(Tr("Сохранить"), Save);
        Button(_reading ? Tr("Читаю…") : Tr("Скопировать текст"), ReadText);

        void Button(string text, Action click, bool accent = false)
        {
            var width = canvas.Measure(text, 12.5f, FontWeight.Medium) + 24f;
            var box = new Box(right - width, y - 15f, width, 30f);
            canvas.Fill(box, 15f, accent ? Theme.Accent : Equals(Hover, text) ? Theme.ControlStrong : Theme.Control);
            canvas.Text(text, box, 12.5f, accent ? Theme.OnAccent : Theme.Text, FontWeight.Medium, Align.Center);
            Zone(box, text, click);
            right = box.X - 7f;
        }
    }

    private static void DrawTool(Canvas canvas, ShotTool tool, Box box, Color4 color)
    {
        var (x, y) = (box.CenterX, box.CenterY);
        switch (tool)
        {
            case ShotTool.Arrow:
                canvas.Line(x - 6f, y + 6f, x + 5.5f, y - 5.5f, color, 1.8f);
                canvas.Line(x - 1.5f, y - 6f, x + 6.9f, y - 6f, color, 1.8f);
                canvas.Line(x + 6f, y - 6f, x + 6f, y + 1.5f, color, 1.8f);
                break;
            case ShotTool.Frame:
                canvas.Stroke(Box.Centered(x, y, 16f, 12f), 2f, color, 1.7f);
                break;
            case ShotTool.Pen:
                canvas.Glyph(Glyphs.Pen, box, 15f, color);
                break;
            default:
                for (var i = 0; i < 9; i++)
                {
                    var shade = new Color4(color.R, color.G, color.B, color.A * (0.3f + (i * 5 % 9 / 12f)));
                    canvas.Fill(new Box(x - 7.5f + (i % 3 * 5f), y - 7.5f + (i / 3 * 5f), 5f, 5f), 0f, shade);
                }

                break;
        }
    }

    /// <summary>Пометка, которую ещё ведут: пока поверх картинки, в сами точки она попадёт потом.</summary>
    private void DrawUnfinished(Canvas canvas)
    {
        var mark = CreateMark();
        var scale = _place.Width / _source!.Width;
        var width = mark.Width * scale;
        canvas.PushClip(_place);
        if (mark.Tool == ShotTool.Hide)
        {
            var (from, to) = (mark.Points[0], mark.Points[^1]);
            var box = new Box(
                _place.X + (Math.Min(from.X, to.X) * scale), _place.Y + (Math.Min(from.Y, to.Y) * scale),
                Math.Abs(to.X - from.X) * scale, Math.Abs(to.Y - from.Y) * scale);
            canvas.Fill(box, 0f, Theme.Black(0.45f));
            canvas.Stroke(box, 0f, Theme.White(0.85f));
        }
        else
        {
            var color = Theme.Rgb(mark.Color);
            foreach (var (from, to) in ShotPainter.Segments(mark))
            {
                var (x1, y1) = (_place.X + (from.X * scale), _place.Y + (from.Y * scale));
                var (x2, y2) = (_place.X + (to.X * scale), _place.Y + (to.Y * scale));
                canvas.Line(x1, y1, x2, y2, color, width);
                canvas.Circle(x1, y1, width / 2f, color);
                canvas.Circle(x2, y2, width / 2f, color);
            }
        }

        canvas.PopClip();
    }

    private ShotMark CreateMark() => new(
        _tool, _tool == ShotTool.Pen ? _points.ToArray() : [_points[0], _points[^1]], _color, LineWidth * _source!.Width / _place.Width);

    private void Extend(float x, float y)
    {
        if (_source is not { } source)
        {
            return;
        }

        var scale = source.Width / _place.Width;
        var point = new ShotPoint(
            Math.Clamp((x - _place.X) * scale, 0f, source.Width), Math.Clamp((y - _place.Y) * scale, 0f, source.Height));
        if (_points.Count == 0 || _points[^1] != point)
        {
            _points.Add(point);
        }
    }

    private void Finish()
    {
        if (_points.Count == 0 || _picture is not { } picture)
        {
            return;
        }

        var mark = CreateMark();
        _points.Clear();
        Invalidate();
        var (from, to) = (mark.Points[0], mark.Points[^1]);
        if (_tool != ShotTool.Pen && Math.Abs(from.X - to.X) + Math.Abs(from.Y - to.Y) < 4f)
        {
            return; // случайный щелчок
        }

        _marks.Add(mark);
        Replace(ShotPainter.Render(picture.Data, picture.Width, picture.Height, [mark]));
    }

    private void Undo()
    {
        if (_marks.Count > 0 && _source is { } source)
        {
            _marks.RemoveAt(_marks.Count - 1);
            Replace(ShotPainter.Render(source.Data, source.Width, source.Height, _marks));
        }
    }

    private void Replace(byte[] data)
    {
        Host.Canvas.Forget(_picture!);
        _picture = _picture! with { Data = data };
        Invalidate();
    }

    // --- Действия ---------------------------------------------------------------

    protected override void OnKey(int key)
    {
        if (key == Escape)
        {
            Discard();
        }
    }

    protected override void OnCharacter(char character)
    {
        const char copy = '\x03';
        const char save = '\x13';
        const char undo = '\x1A';
        switch (character)
        {
            case copy:
                Copy();
                break;
            case save:
                Save();
                break;
            case undo:
                Undo();
                break;
        }
    }

    private void Discard()
    {
        _marks.Clear();
        Close();
    }

    private void Copy()
    {
        if (_picture is not { } picture)
        {
            return;
        }

        if (Screenshots.Copy(picture))
        {
            Discard();
        }
        else
        {
            _shell.Notice.Show(Tr("Не удалось скопировать"), Tr("Буфер обмена занят другой программой. Попробуйте ещё раз."));
        }
    }

    private void Save()
    {
        if (_picture is not { } picture)
        {
            return;
        }

        Host.Background(() =>
        {
            try
            {
                return (Path: Screenshots.Save(picture, AppCatalog.ScreenshotsFolder), Problem: "");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return (Path: "", Problem: error.Message);
            }
        }, result =>
        {
            if (result.Problem.Length > 0)
            {
                _shell.Notice.Show(Tr("Не удалось сохранить снимок"), result.Problem);
                return;
            }

            if (_picture == picture)
            {
                Discard(); // новых пометок за это время не появилось
            }

            _shell.Notice.Show(Tr("Снимок сохранён"), result.Path, () => _shell.ShowInFolder(result.Path));
        });
    }

    private void ReadText()
    {
        if (_reading || _picture is not { } picture)
        {
            return;
        }

        _reading = true;
        Host.Background(() =>
        {
            try
            {
                return (Text: TextRecognition.Read(picture.Data, picture.Width, picture.Height), Problem: "");
            }
            catch (Exception error) when (error is InvalidOperationException or COMException)
            {
                return (Text: "", Problem: error.Message);
            }
        }, result =>
        {
            _reading = false;
            Invalidate();
            ShowText(result.Text, result.Problem);
        }, () => _reading = false);
    }

    private void ShowText(string text, string problem)
    {
        if (text.Length == 0)
        {
            _shell.Notice.Show(Tr("Текст не найден"), problem.Length > 0 ? problem : Tr("На снимке нет текста, который удалось бы прочитать."));
            return;
        }

        try
        {
            System.Windows.Clipboard.SetText(text);
            var start = text.ReplaceLineEndings(" ");
            _shell.Notice.Show(Tr("Текст скопирован"), start.Length > 160 ? start[..160] + "…" : start);
        }
        catch (ExternalException)
        {
            _shell.Notice.Show(Tr("Не удалось скопировать"), Tr("Буфер обмена занят другой программой. Попробуйте ещё раз."));
        }
    }

    /// <summary>Пользователь переключился в другую программу: снимок сворачивается в угол, пометки остаются.</summary>
    protected override void OnDeactivated()
    {
        if (!IsOpen || Host.IsSnapshot)
        {
            return;
        }

        Close();
        if (_marks.Count > 0 && _picture is { } picture)
        {
            _shell.Shots.Thumbnail.Show(picture with { Data = (byte[])picture.Data.Clone() }, keep: true);
        }
    }

    protected override void OnClosed() => _points.Clear();

    protected override void OnHidden()
    {
        if (_marks.Count == 0)
        {
            Reset();
        }
    }
}
