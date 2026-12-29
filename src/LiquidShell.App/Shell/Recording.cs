using System.IO;
using LiquidShell.Core.Media;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Shell;
using LiquidShell.Native.Windows;
using LiquidShell.Rendering.Capture;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace LiquidShell.App.Shell;

/// <summary>
/// Запись экрана по Win+Shift+R: выбор области или окна, время и «Стоп» в острове,
/// готовое видео миниатюрой в углу, как снимок.
/// </summary>
internal sealed class Recording : IDisposable
{
    private readonly ShellController _shell;
    private readonly ShellTimer _tick;
    private readonly RecordFrame _frame;
    private IScreenRecorder? _recorder;
    private string _shownTime = "";

    public Recording(ShellController shell)
    {
        _shell = shell;
        Picker = new RecordPicker(shell);
        _frame = new RecordFrame(shell);
        _tick = shell.Host.Every(0.2, Tick);
        _tick.Enabled = false;
    }

    /// <summary>Запись началась, закончилась или прошла секунда.</summary>
    public event Action? Changed;

    public RecordPicker Picker { get; }

    public bool IsOn { get; private set; }

    public string Time => QuickLook.TimeText(_recorder?.Elapsed ?? default);

    /// <summary>Куда складываются записи.</summary>
    internal string Folder { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);

    /// <summary>Создаёт запись: тесты подставляют свою.</summary>
    internal Func<nint, NativeRect, string, IScreenRecorder>? Create { get; set; }

    /// <summary>Начинает выбор области, а если запись уже идёт — заканчивает её.</summary>
    public void Toggle()
    {
        if (IsOn)
        {
            Stop();
        }
        else if (Picker.IsOpen)
        {
            Picker.Close();
        }
        else
        {
            _shell.ClosePanels();
            Picker.Open();
        }
    }

    /// <param name="window">Окно или 0, если записывается область.</param>
    /// <param name="area">Физические пиксели рабочего стола.</param>
    public void Start(nint window, NativeRect area)
    {
        if (IsOn)
        {
            return;
        }

        var path = FreePath();
        var recorder = Create is { } create ? create(window, area, path)
            : new ScreenRecorder(window, area, path, _shell.Host.Settings.Shell.Lively.RecordSound, _shell.Log);
        (_recorder, IsOn, _shownTime) = (recorder, true, "");
        _tick.Enabled = true;
        _shell.Sounds.Play(Sound.RecordStart);
        if (window == 0 && (area.Width < _shell.Host.Screen.Width || area.Height < _shell.Host.Screen.Height))
        {
            _frame.Show(area);
        }

        recorder.Finished.ContinueWith(result => _shell.Host.Post(() => Finish(recorder, path, result.Result)), TaskScheduler.Default);
        Changed?.Invoke();
    }

    public void Stop() => _recorder?.Stop();

    private string FreePath()
    {
        Directory.CreateDirectory(Folder);
        var name = Path.Combine(Folder, Trf($"Запись экрана {DateTime.Now:yyyy-MM-dd HHmmss}"));
        var path = name + ".mp4";
        for (var i = 2; File.Exists(path); i++)
        {
            path = $"{name} ({i}).mp4";
        }

        return path;
    }

    private void Tick()
    {
        if (Time is var time && time != _shownTime)
        {
            _shownTime = time;
            Changed?.Invoke();
        }
    }

    private void Finish(IScreenRecorder recorder, string path, string? error)
    {
        if (_recorder != recorder)
        {
            return;
        }

        var length = recorder.Elapsed;
        (_recorder, IsOn, _tick.Enabled) = (null, false, false);
        _frame.Close();
        _shell.Sounds.Play(Sound.RecordStop);
        Changed?.Invoke();
        if (error is not null)
        {
            _shell.Host.Background(() => DeleteBroken(path));
            Tell(Tr("Запись не удалась"), Glyphs.Warning, null);
            return;
        }

        _shell.Host.Background(() => AppCatalog.LoadThumbnail(path, 512), picture =>
        {
            if (picture is not null && _shell.Host.Settings.Shell.ScreenshotThumbnail && !_shell.Host.IsSuspended)
            {
                _shell.Shots.Thumbnail.Show(new Pixels(picture.Width, picture.Height, picture.Pixels), path, QuickLook.TimeText(length));
            }
            else
            {
                Tell(Tr("Запись готова"), Glyphs.Video, () => _shell.ShowInFolder(path));
            }
        }, () => Tell(Tr("Запись готова"), Glyphs.Video, () => _shell.ShowInFolder(path)));
    }

    private void Tell(string text, string glyph, Action? click)
    {
        if (_shell.Host.Settings.Shell.Island.Enabled)
        {
            _shell.Island.Show(new IslandNote("запись", glyph, text, 5) { Button = click is null ? null : Tr("Показать"), Click = click, Tint = _shell.Host.Theme.Accent });
        }
        else
        {
            _shell.Notice.Show(Tr("Запись экрана"), text, click);
        }
    }

    /// <summary>Недописанный файл проиграть нельзя.</summary>
    private static void DeleteBroken(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Останется в папке: вреда от него нет
        }
    }

    public void Dispose() => _recorder?.Dispose();
}

/// <summary>Выбор того, что записывать: щелчок по окну, растянутая область или весь экран.</summary>
internal sealed class RecordPicker : GlassPanel
{
    private const float Least = 40f;
    private const float Threshold = 6f;
    private const int Enter = 0x0D;
    private const int Escape = 0x1B;

    private readonly ShellController _shell;
    private IReadOnlyList<(nint Handle, Box Place, string Title)> _windows = [];
    private (float X, float Y)? _from;
    private (float X, float Y) _cursor;
    private (nint Window, NativeRect Area)? _chosen;

    public RecordPicker(ShellController shell)
        : base(shell.Host, "LiquidShell.Recorder", activatable: true) => _shell = shell;

    protected override bool HasGlass => false;

    protected override GlassPreset Preset => Host.Settings.ControlCenter with { ShadowOpacity = 0f };

    protected override float EntranceScale => 1f;

    private Box Screen => new(0f, 0f, Host.ScreenWidth, Host.ScreenHeight);

    private Box? Selection => _from is not { } from || (Math.Abs(from.X - _cursor.X) < Threshold && Math.Abs(from.Y - _cursor.Y) < Threshold) ? null
        : new Box(Math.Min(from.X, _cursor.X), Math.Min(from.Y, _cursor.Y), Math.Abs(from.X - _cursor.X), Math.Abs(from.Y - _cursor.Y));

    public override void Open()
    {
        (_from, _chosen) = (null, null);
        if (!Host.IsHeadless)
        {
            Win32.GetCursorPos(out var cursor);
            _cursor = ((cursor.X - Host.Screen.Left) / Host.Scale, (cursor.Y - Host.Screen.Top) / Host.Scale);
            _windows = [.. WindowActions.TaskWindows().Where(window => !window.Minimized)
                .Select(window => WindowInspector.TryGetFrame(window.Handle, out var frame) ? (window.Handle, FromPixels(frame), window.Title) : default)
                .Where(window => window.Handle != 0)];
        }

        SetArea(Screen);
        base.Open();
    }

    /// <summary>Подставляет окна и курсор: нужно для снимков в тестах.</summary>
    internal void SetSample((float X, float Y) cursor, params (nint, Box, string)[] windows) => (_cursor, _windows) = (cursor, windows);

    private Box FromPixels(NativeRect rect) => new(
        (rect.Left - Host.Screen.Left) / Host.Scale, (rect.Top - Host.Screen.Top) / Host.Scale, rect.Width / Host.Scale, rect.Height / Host.Scale);

    private NativeRect ToPixels(Box box)
    {
        var (left, top) = (Host.Screen.Left + (int)MathF.Round(box.X * Host.Scale), Host.Screen.Top + (int)MathF.Round(box.Y * Host.Scale));
        return new NativeRect
        {
            Left = Math.Max(left, Host.Screen.Left), Top = Math.Max(top, Host.Screen.Top),
            Right = Math.Min(left + (int)MathF.Round(box.Width * Host.Scale), Host.Screen.Right),
            Bottom = Math.Min(top + (int)MathF.Round(box.Height * Host.Scale), Host.Screen.Bottom),
        };
    }

    private (nint Handle, Box Place, string Title)? Under => _windows.Where(window => window.Place.Contains(_cursor.X, _cursor.Y)).Select(window => ((nint, Box, string)?)window).FirstOrDefault();

    protected override void OnHover(float x, float y, bool inside)
    {
        _cursor = (x, y);
        Invalidate();
    }

    protected override void Draw(Canvas canvas)
    {
        Zone(Screen, "экран", () => { }, Close, (x, y) =>
        {
            _from ??= (x, y);
            _cursor = (x, y);
        }, released: Choose);

        var selection = Selection;
        var under = selection is null ? Under : null;
        var light = selection ?? under?.Place ?? Screen;
        var hole = new Box(Math.Max(0f, light.X), Math.Max(0f, light.Y), 0f, 0f);
        hole = hole with { Width = Math.Min(light.Right, Screen.Right) - hole.X, Height = Math.Min(light.Bottom, Screen.Bottom) - hole.Y };
        var dim = Theme.Black(0.45f);
        canvas.Fill(new Box(0f, 0f, Screen.Width, hole.Y), 0f, dim);
        canvas.Fill(new Box(0f, hole.Bottom, Screen.Width, Screen.Height - hole.Bottom), 0f, dim);
        canvas.Fill(new Box(0f, hole.Y, hole.X, hole.Height), 0f, dim);
        canvas.Fill(new Box(hole.Right, hole.Y, Screen.Width - hole.Right, hole.Height), 0f, dim);
        if (light == Screen)
        {
            canvas.Fill(Screen, 0f, Theme.Black(0.2f));
        }

        canvas.Stroke(hole.Inset(1f, 1f), selection is null && under is not null ? 8f : 0f, Theme.Accent, 2f);
        var size = ToPixels(light);
        Label(canvas, under is { } window ? window.Title : $"{size.Width} × {size.Height}", hole);
        Hint(canvas);
    }

    private void Label(Canvas canvas, string text, Box hole)
    {
        var width = Math.Min(canvas.Measure(text, 13f, FontWeight.SemiBold), 360f) + 26f;
        var box = Box.Centered(hole.CenterX, hole.CenterY, width, 30f);
        canvas.Fill(box, 15f, Theme.Black(0.72f));
        canvas.Text(text, box.Inset(12f, 0f), 13f, Theme.White(1f), FontWeight.SemiBold, Align.Center);
    }

    private void Hint(Canvas canvas)
    {
        (string Key, string Action)[] keys = [(Tr("Щелчок"), Tr("окно")), (Tr("Мышь с кнопкой"), Tr("область")), ("Enter", Tr("весь экран")), ("Esc", Tr("отмена"))];
        var width = keys.Sum(item => Math.Max(18f, canvas.Measure(item.Key, 10.5f, FontWeight.SemiBold) + 10f) + 8f + canvas.Measure(item.Action, 11.5f) + 14f) + 16f;
        var box = Box.Centered(Screen.CenterX, Screen.Height - 60f, width, 38f);
        var theme = Theme.Dark;
        canvas.Fill(box, 19f, Theme.Black(0.78f));
        Parts.Keys(canvas, theme with { Tertiary = Theme.White(0.85f), Secondary = Theme.White(1f) }, box.X + 15f, box.CenterY, box.Width, keys);
    }

    private void Choose()
    {
        var selection = Selection;
        _from = null;
        if (selection is { } box)
        {
            if (box.Width >= Least && box.Height >= Least)
            {
                Begin(0, ToPixels(box));
            }
        }
        else if (Under is { } window)
        {
            Begin(window.Handle, ToPixels(window.Place));
        }
        else
        {
            Begin(0, Host.Screen);
        }
    }

    private void Begin(nint window, NativeRect area)
    {
        _chosen = (window, area);
        Close();
        if (Host.IsHeadless)
        {
            OnHidden();
        }
    }

    /// <summary>Запись начинается, когда затемнение исчезло: в видео его быть не должно.</summary>
    protected override void OnHidden()
    {
        if (_chosen is var (window, area))
        {
            _chosen = null;
            if (window != 0)
            {
                WindowActions.Activate(window);
            }

            _shell.Recording.Start(window, area);
        }
    }

    protected override void OnKey(int key)
    {
        if (key == Escape)
        {
            Close();
        }
        else if (key == Enter)
        {
            Begin(0, Host.Screen);
        }
    }

    protected override void OnDeactivated() => Close();
}

/// <summary>Тонкая рамка вокруг записываемой области. Лежит снаружи неё, поэтому в видео не попадает.</summary>
internal sealed class RecordFrame(ShellController shell) : GlassPanel(shell.Host, "LiquidShell.RecordFrame")
{
    private const float Width = 3f;

    protected override bool HasGlass => false;

    protected override GlassPreset Preset => Host.Settings.ControlCenter with { ShadowOpacity = 0f };

    protected override float EntranceScale => 1f;

    public void Show(NativeRect area)
    {
        var scale = Host.Scale;
        SetArea(new Box(
            ((area.Left - Host.Screen.Left) / scale) - Width, ((area.Top - Host.Screen.Top) / scale) - Width,
            (area.Width / scale) + (2f * Width), (area.Height / scale) + (2f * Width)));
        SetInputArea(new Box(0f, 0f, 0f, 0f));
        Open();
    }

    protected override void Draw(Canvas canvas)
    {
        var color = Theme.Rgb(0xFF453A);
        const float line = Width - 1f; // запас в точку на округление при дробном масштабе
        canvas.Fill(new Box(0f, 0f, Area.Width, line), 0f, color);
        canvas.Fill(new Box(0f, Area.Height - line, Area.Width, line), 0f, color);
        canvas.Fill(new Box(0f, 0f, line, Area.Height), 0f, color);
        canvas.Fill(new Box(Area.Width - line, 0f, line, Area.Height), 0f, color);
    }
}
