using System.IO;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Shell;
using LiquidShell.Rendering.Capture;
using Vortice.DirectWrite;

namespace LiquidShell.App.Shell;

/// <summary>
/// Быстрый просмотр: пробел показывает выбранный в Проводнике файл, не открывая программу.
/// Фокус остаётся у Проводника, поэтому стрелки там выбирают следующий файл, а просмотр идёт за ними.
/// </summary>
internal sealed class QuickLook : GlassPanel
{
    private const float Header = 44f;
    private const float Controls = 46f;
    private const float Side = 12f;

    private readonly ShellController _shell;
    private readonly ShellTimer _watch;
    private readonly ScrollArea _scroll = new();
    private readonly Poller<string?> _selection;
    private nint _source;
    private string _path = "";
    private Content _content = Content.Empty;
    private Paragraph? _text;
    private VideoSurface? _video;
    private (int Width, int Height) _videoSize;
    private int _version;
    private int _page;
    private bool _turning;

    public QuickLook(ShellController shell)
        : base(shell.Host, "LiquidShell.QuickLook")
    {
        _shell = shell;
        _selection = new Poller<string?>(Host, () => FileSelection.Read(_source), Follow);
        Host.GraphicsReleasing += () => _video?.ReleaseGraphics();
        _watch = Host.Every(0.25, Watch);
        _watch.Enabled = false;
    }

    /// <param name="Details">Размер и дата под названием.</param>
    private sealed record Content(PreviewKind Kind, string Details, Pixels? Image = null, string? Text = null, int Pages = 0, string? Problem = null)
    {
        public static Content Empty { get; } = new(PreviewKind.Icon, "");
    }

    protected override GlassPreset Preset => Host.Settings.ControlCenter with { CornerRadius = 18f };

    protected override float OverlayStrength => Math.Min(1f, Host.Settings.GlassTint + 0.25f);

    protected override System.Numerics.Vector2 EntranceOrigin => new(0.5f, 0.5f);

    protected override float EntranceScale => 0.94f;

    /// <summary>Показанный файл, если он уже прочитан.</summary>
    internal string? Shown => _content == Content.Empty ? null : _path;

    internal string? Problem => _content.Problem ?? _video?.Error;

    private float MaxWidth => Host.ScreenWidth * 0.72f;

    private float MaxHeight => (Host.ScreenHeight * 0.78f) - Header;

    /// <summary>Пробел: показать выбранный файл или закрыть просмотр.</summary>
    public void Peek()
    {
        if (IsOpen)
        {
            _shell.Popups.CloseAll();
            return;
        }

        _source = Win32.GetForegroundWindow();
        _selection.Run();
    }

    /// <summary>Показывает файл, выбранный в другой нашей панели: фокус остаётся у неё.</summary>
    public void ShowOver(string path, nint source)
    {
        _source = source;
        Show(path);
    }

    private void Follow(string? path)
    {
        if (path is not null && (!IsOpen || path != _path))
        {
            Show(path);
        }
    }

    private void Watch()
    {
        var active = Win32.GetForegroundWindow();
        if (active != _source && active != 0 && active != Window.Input)
        {
            _shell.Popups.CloseAll(); // пользователь перешёл в другую программу
            return;
        }

        _selection.Run();
        if (_video is not null)
        {
            Invalidate(); // время идёт и без новых кадров
        }
    }

    internal void Show(string path)
    {
        var version = ++_version;
        var kind = FilePreview.KindOf(path);
        var (width, height) = ((int)(MaxWidth * Host.Scale), (int)(MaxHeight * Host.Scale));
        Host.Background(() => Read(path, kind, 0, width, height), content =>
        {
            if (version == _version)
            {
                Display(path, content);
            }
        });
    }

    private static Content Read(string path, PreviewKind kind, int page, int width, int height)
    {
        var details = Describe(path, kind);
        try
        {
            switch (kind)
            {
                case PreviewKind.Image:
                    return new Content(kind, details, ToPixels(FilePreview.ReadImage(path, width, height)));
                case PreviewKind.Text:
                    return new Content(kind, details, Text: FilePreview.ReadText(path));
                case PreviewKind.Pdf:
                    var (sheet, pages) = FilePreview.ReadPdf(path, page, width, height);
                    return new Content(kind, details, ToPixels(sheet), Pages: pages);
            }
        }
        catch (Exception error)
        {
            // Повреждённый, защищённый или незнакомый файл: показываем значок
            return new Content(PreviewKind.Icon, details, Icon(path), Problem: error.Message.ReplaceLineEndings(" "));
        }

        return new Content(kind, details, Icon(path));
    }

    private static Pixels? Icon(string path) => AppCatalog.LoadThumbnail(path, 256) is { } icon ? ToPixels(icon) : null;

    private static Pixels ToPixels(IconImage image) => new(image.Width, image.Height, image.Pixels);

    private static string Describe(string path, PreviewKind kind)
    {
        try
        {
            if (kind == PreviewKind.Folder)
            {
                var count = Directory.EnumerateFileSystemEntries(path).Take(10_000).Count();
                return Trf($"Папка, объектов: {count}");
            }

            var file = new FileInfo(path);
            return $"{SizeText(file.Length)}, {Lang.Format(file.LastWriteTime, "d MMMM yyyy, HH:mm")}";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Tr("Нет доступа");
        }
    }

    internal static string SizeText(long bytes)
    {
        string[] units = [Tr("байт"), Tr("КБ"), Tr("МБ"), Tr("ГБ"), Tr("ТБ")];
        var (value, unit) = ((double)bytes, 0);
        while (value >= 1024 && unit < units.Length - 1)
        {
            (value, unit) = (value / 1024, unit + 1);
        }

        return $"{value.ToString(unit == 0 || value >= 100 ? "0" : "0.#", Texts.Culture)} {units[unit]}";
    }

    private void Display(string path, Content content)
    {
        ReleaseContent();
        (_path, _content, _page) = (path, content, 0);
        _scroll.Reset();
        if (content.Kind == PreviewKind.Text)
        {
            _text = Host.Canvas.CreateParagraph(content.Text!, 13f, Math.Min(760f, MaxWidth) - (2f * Side) - 24f);
        }
        else if (content.Kind == PreviewKind.Media && !Host.IsHeadless)
        {
            _video = new VideoSurface(path, () => Host.Post(OnVideo));
        }

        Arrange();
        if (!IsOpen)
        {
            _shell.Popups.Open(this, "просмотр");
        }
    }

    private void OnVideo()
    {
        if (_video is not null)
        {
            if (_video.Size != _videoSize)
            {
                _videoSize = _video.Size;
                Arrange();
            }

            Invalidate();
        }
    }

    private void Arrange()
    {
        var (width, height) = _content.Kind switch
        {
            PreviewKind.Text => (Math.Min(760f, MaxWidth), Math.Clamp((_text?.Height ?? 0f) + 32f, 160f, MaxHeight)),
            PreviewKind.Media when _videoSize.Width > 0 => FitSize(_videoSize.Width, _videoSize.Height, MaxHeight - Controls, Controls),
            PreviewKind.Media => (420f, 220f + Controls),
            PreviewKind.Image or PreviewKind.Pdf when _content.Image is { } image =>
                FitSize(image.Width, image.Height, MaxHeight, _content.Kind == PreviewKind.Pdf ? 30f : 0f),
            _ => (420f, 250f),
        };
        var area = new Box(0f, 0f, MathF.Round(Math.Max(width, 320f)), MathF.Round(height + Header + Side));
        SetArea(area with
        {
            X = MathF.Round((Host.ScreenWidth - area.Width) / 2f),
            Y = MathF.Round(Math.Max(TopBar.Height + 8f, (Host.ScreenHeight - area.Height) * 0.42f)),
        });
        _scroll.Layout(new Box(Side, Header, area.Width - (2f * Side), area.Height - Header - Side), (_text?.Height ?? 0f) + 32f);
    }

    /// <summary>Картинка показывается не крупнее, чем она есть.</summary>
    private (float Width, float Height) FitSize(float width, float height, float limit, float extra)
    {
        var scale = Math.Min(1f, Math.Min((MaxWidth - (2f * Side)) * Host.Scale / width, limit * Host.Scale / height));
        return ((width * scale / Host.Scale) + (2f * Side), Math.Max(120f, height * scale / Host.Scale) + extra);
    }

    public override void Open()
    {
        base.Open();
        _shell.SetPreviewing(true);
        _watch.Enabled = !Host.IsHeadless && _source != 0;
    }

    protected override void OnClosed()
    {
        _version++;
        _watch.Enabled = false;
        _shell.SetPreviewing(false);
        if (_video?.IsPlaying == true)
        {
            _video.Toggle(); // звук замолкает сразу, а не когда панель растворится
        }
    }

    protected override void OnHidden() => ReleaseContent();

    private void ReleaseContent()
    {
        if (_content.Image is { } image)
        {
            Host.Canvas.Forget(image);
        }

        _text?.Dispose();
        _video?.Dispose();
        (_text, _video, _videoSize, _content) = (null, null, default, Content.Empty);
    }

    protected override bool Step(double seconds) => _scroll.Step(seconds);

    protected override void Draw(Canvas canvas)
    {
        Zone(new Box(0f, 0f, Area.Width, Area.Height), "фон", () => { });
        DrawHeader(canvas);
        var body = new Box(Side, Header, Area.Width - (2f * Side), Area.Height - Header - Side);
        switch (_content.Kind)
        {
            case PreviewKind.Text when _text is { } text:
                canvas.Fill(body, 10f, Theme.IsDark ? Theme.Black(0.28f) : Theme.White(0.55f));
                canvas.PushClip(body);
                canvas.Paragraph(text, body.X + 12f, _scroll.Top + 16f, Theme.Text);
                canvas.PopClip();
                _scroll.DrawBar(canvas, Theme);
                Zone(body, "текст", () => { }, wheel: _scroll.Wheel);
                break;

            case PreviewKind.Media:
                DrawMedia(canvas, body with { Height = body.Height - Controls });
                break;

            case PreviewKind.Pdf when _content.Image is { } sheet:
                var page = Fit(sheet, body with { Height = body.Height - 30f });
                canvas.Image(sheet, page);
                canvas.Text(
                    Trf($"Страница {_page + 1} из {_content.Pages}"), new Box(body.X, body.Bottom - 26f, body.Width, 26f), 12f, Theme.Secondary,
                    align: Align.Center);
                Zone(body, "страницы", () => Turn(1), wheel: delta => Turn(delta > 0 ? -1 : 1));
                break;

            case PreviewKind.Image when _content.Image is { } image:
                canvas.Image(image, Fit(image, body));
                break;

            default:
                var size = Math.Min(128f, body.Height - 60f);
                var place = Box.Centered(body.CenterX, body.CenterY - 16f, size, size);
                if (_content.Image is { } icon)
                {
                    canvas.Image(icon, Fit(icon, place));
                }

                canvas.Text(
                    _content.Problem ?? _content.Details, new Box(body.X, place.Bottom + 12f, body.Width, 36f), 12.5f, Theme.Secondary,
                    align: Align.Center, wrap: true);
                break;
        }
    }

    private void DrawHeader(Canvas canvas)
    {
        var close = new Box(10f, 10f, 24f, 24f);
        canvas.Circle(close.CenterX, close.CenterY, 10f, Equals(Hover, "закрыть") ? Theme.ControlStrong : Theme.Control);
        canvas.Glyph(Glyphs.Close, close, 9f, Theme.Text);
        Zone(close, "закрыть", _shell.Popups.CloseAll);

        var label = Tr("Открыть");
        var width = canvas.Measure(label, 12.5f, FontWeight.Medium) + 24f;
        var open = new Box(Area.Width - Side - width, 9f, width, 26f);
        canvas.Fill(open, 13f, Equals(Hover, "открыть") ? Theme.ControlStrong : Theme.Control);
        canvas.Text(label, open, 12.5f, Theme.Text, FontWeight.Medium, Align.Center);
        Zone(open, "открыть", () =>
        {
            var path = _path;
            _shell.Popups.CloseAll();
            _shell.Launch(path);
        });

        var title = new Box(close.Right + 10f, 5f, open.X - close.Right - 20f, 19f);
        canvas.Text(Path.GetFileName(_path) is { Length: > 0 } name ? name : _path, title, 13.5f, Theme.Text, FontWeight.SemiBold);
        canvas.Text(_content.Details, title with { Y = 22f, Height = 16f }, 11f, Theme.Secondary);
    }

    private void DrawMedia(Canvas canvas, Box body)
    {
        if (_video is { Error: null } video && _videoSize.Width > 0)
        {
            var picture = WindowGrid.Fit(body, _videoSize);
            video.Update(Host.Graphics, (int)(picture.Width * Host.Scale), (int)(picture.Height * Host.Scale));
            canvas.Fill(picture, 0f, Theme.Black(1f));
            if (video.Texture is { } frame)
            {
                canvas.Frame(frame, picture);
            }
        }
        else if (_content.Image is { } cover)
        {
            var size = Math.Min(170f, body.Height - 10f);
            canvas.Image(cover, Fit(cover, Box.Centered(body.CenterX, body.CenterY, size, size)));
        }

        Zone(body, "видео", () => _video?.Toggle());
        var line = new Box(body.X, body.Bottom + 8f, body.Width, Controls - 8f);
        if (_video?.Error is { } error)
        {
            canvas.Text(Tr("Не удалось воспроизвести: ") + error, line, 12f, Theme.Secondary, align: Align.Center);
            return;
        }

        var play = new Box(line.X, line.Y, 34f, line.Height);
        canvas.Glyph(_video?.IsPlaying == true ? Glyphs.Pause : Glyphs.Play, play, 16f, Theme.Text);
        Zone(play, "играть", () => _video?.Toggle());
        var (position, duration) = (_video?.Position ?? default, _video?.Duration ?? default);
        var time = $"{TimeText(position)} / {TimeText(duration)}";
        var width = canvas.Measure("0:00:00 / 0:00:00", 11.5f);
        canvas.Text(time, new Box(line.Right - width, line.Y, width, line.Height), 11.5f, Theme.Secondary, align: Align.Right);
        var track = new Box(play.Right + 6f, line.CenterY - 2.5f, line.Width - width - 54f, 5f);
        DrawTrack(canvas, Theme, track, duration > TimeSpan.Zero ? (float)(position / duration) : 0f);
        Zone(track.Inset(0f, -9f), "время", drag: (x, _) =>
        {
            if (_video is { } current && current.Duration > TimeSpan.Zero)
            {
                current.Position = current.Duration * Math.Clamp((x - track.X) / track.Width, 0f, 1f);
            }
        });
    }

    /// <summary>Полоса времени.</summary>
    internal static void DrawTrack(Canvas canvas, Theme theme, Box track, float share)
    {
        share = Math.Clamp(share, 0f, 1f);
        canvas.Fill(track, track.Height / 2f, theme.ControlStrong);
        canvas.Fill(track with { Width = Math.Max(track.Height, track.Width * share) }, track.Height / 2f, theme.Text);
    }

    internal static string TimeText(TimeSpan time) =>
        time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}" : $"{time.Minutes}:{time.Seconds:00}";

    private static Box Fit(Pixels image, Box place)
    {
        var fitted = WindowGrid.Fit(place, (image.Width, image.Height));
        return new Box(MathF.Round(fitted.X), MathF.Round(fitted.Y), fitted.Width, fitted.Height);
    }

    private void Turn(int step)
    {
        var page = Math.Clamp(_page + step, 0, Math.Max(0, _content.Pages - 1));
        if (page == _page || _turning)
        {
            return;
        }

        _turning = true;
        var (version, path) = (_version, _path);
        var (width, height) = ((int)(MaxWidth * Host.Scale), (int)(MaxHeight * Host.Scale));
        Host.Background(() => Read(path, PreviewKind.Pdf, page, width, height), content =>
        {
            _turning = false;
            if (version == _version && content.Image is not null)
            {
                Host.Canvas.Forget(_content.Image!);
                (_content, _page) = (content, page);
                Arrange();
            }
        }, () => _turning = false);
    }

    public override void Dispose()
    {
        ReleaseContent();
        base.Dispose();
    }
}
