using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiquidShell.Core.Safety;
using LiquidShell.Core.Settings;
using LiquidShell.Native.Shell;

namespace LiquidShell.App.Shell;

/// <summary>
/// Замечает новый снимок в буфере обмена. Сам снимок делает Windows: мы только ждём,
/// пока он появится, и лишь после нажатия Print Screen или Win+Shift+S.
/// </summary>
internal sealed partial class Screenshots
{
    private static readonly TimeSpan Late = TimeSpan.FromSeconds(1.5);

    private readonly ShellController _shell;
    private readonly ShellTimer _watch;
    private uint _known;
    private DateTime _deadline;
    private DateTime _taken;

    public Screenshots(ShellController shell)
    {
        _shell = shell;
        Thumbnail = new ShotThumbnail(shell);
        Editor = new ShotEditor(shell);
        _watch = shell.Host.Every(0.15, Check);
        _watch.Enabled = false;
        shell.Host.SnapshotStarted += Begin;
    }

    public ShotThumbnail Thumbnail { get; }

    public ShotEditor Editor { get; }

    /// <summary>Снимок уже показан нами, и сообщение Windows о нём было бы вторым.</summary>
    public bool IsNoticeNeedless(string? appId, string sender) =>
        DateTime.UtcNow - _taken < TimeSpan.FromSeconds(12)
        && (appId?.Contains("ScreenSketch", StringComparison.OrdinalIgnoreCase) == true || sender is "Ножницы" or "Snipping Tool");

    private void Begin(uint sequence)
    {
        if (_shell.OwnsDesktop && _shell.Host.Settings.Shell.ScreenshotThumbnail)
        {
            (_known, _watch.Enabled) = (sequence, true);
            _deadline = DateTime.UtcNow + Late;
        }
    }

    private void Check()
    {
        var now = DateTime.UtcNow;
        if (_shell.Host.IsSnapshot)
        {
            _deadline = now + Late; // снимок бывает готов чуть позже, чем закроется программа для снимков
        }
        else if (now > _deadline)
        {
            _watch.Enabled = false;
        }

        if (CurrentSequence() == _known || _shell.Host.IsSuspended)
        {
            return;
        }

        var (picture, png) = Read();
        if (png is not null)
        {
            Remember();
            _shell.Host.Background(
                () => ClipboardHistory.Decode(png, int.MaxValue, int.MaxValue),
                image => Show(new Pixels(image.Width, image.Height, Opaque(image.Pixels))));
        }
        else if (picture is not null)
        {
            Remember();
            Show(picture);
        }

        void Remember() => (_known, _taken) = (CurrentSequence(), now);
    }

    private void Show(Pixels picture)
    {
        if (!_shell.Host.IsSuspended)
        {
            _taken = DateTime.UtcNow;
            _shell.Sounds.Play(Core.Media.Sound.Shutter);
            Thumbnail.Show(picture, keep: false);
        }
    }

    /// <summary>Номер содержимого буфера: растёт при каждом изменении.</summary>
    internal static uint CurrentSequence() => GetClipboardSequenceNumber();

    private static (Pixels? Picture, byte[]? Png) Read()
    {
        try
        {
            if (Clipboard.GetDataObject() is not { } data)
            {
                return default;
            }

            if (data.GetDataPresent("PNG") && data.GetData("PNG") is MemoryStream png)
            {
                return (null, png.ToArray());
            }

            return data.GetDataPresent(DataFormats.Bitmap) && Clipboard.GetImage() is { } image ? (FromBitmap(image), null) : default;
        }
        catch (Exception error) when (error is ExternalException or OutOfMemoryException)
        {
            return default; // буфер занят другой программой: следующая проверка через мгновение
        }
    }

    internal static Pixels FromBitmap(BitmapSource image)
    {
        var plain = new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0);
        var data = new byte[plain.PixelWidth * plain.PixelHeight * 4];
        plain.CopyPixels(data, plain.PixelWidth * 4, 0);
        return new Pixels(plain.PixelWidth, plain.PixelHeight, Opaque(data));
    }

    private static byte[] Opaque(byte[] data)
    {
        for (var i = 3; i < data.Length; i += 4)
        {
            data[i] = 255;
        }

        return data;
    }

    internal static byte[] ToPng(Pixels picture)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(ToBitmap(picture)));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static BitmapSource ToBitmap(Pixels picture) =>
        BitmapSource.Create(picture.Width, picture.Height, 96, 96, PixelFormats.Bgr32, null, picture.Data, picture.Width * 4);

    /// <returns>Путь к новому файлу: существующие не затрагиваются.</returns>
    internal static string Save(Pixels picture, string folder)
    {
        var name = Path.Combine(folder, Trf($"Снимок экрана {DateTime.Now:yyyy-MM-dd HHmmss}"));
        var path = name + ".png";
        for (var i = 2; File.Exists(path); i++)
        {
            path = $"{name} ({i}).png";
        }

        AtomicFile.WriteAllBytes(path, ToPng(picture));
        return path;
    }

    /// <summary>Кладёт снимок в буфер. Вызывать в потоке оболочки.</summary>
    /// <returns>false, если буфер занят другой программой.</returns>
    internal static bool Copy(Pixels picture)
    {
        try
        {
            var data = new DataObject();
            data.SetImage(ToBitmap(picture));
            data.SetData("PNG", new MemoryStream(ToPng(picture)));
            Clipboard.SetDataObject(data, copy: true);
            return true;
        }
        catch (ExternalException)
        {
            return false;
        }
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetClipboardSequenceNumber();
}

/// <summary>Миниатюра нового снимка в правом нижнем углу, как в macOS. Щелчок открывает разметку.</summary>
internal sealed class ShotThumbnail : GlassPanel
{
    private const float MaxWidth = 236f;
    private const float MaxHeight = 156f;
    private const float Frame = 5f;
    private const float Margin = 18f;

    private readonly ShellController _shell;
    private readonly ShellTimer _hide;
    private Pixels? _picture;
    private string? _video;
    private string _length = "";
    private bool _keep;
    private bool _dragging;
    private (float X, float Y)? _press;

    public ShotThumbnail(ShellController shell)
        : base(shell.Host, "LiquidShell.Shot")
    {
        _shell = shell;
        _hide = Host.Every(5, () =>
        {
            if (Hover is null && !Host.IsSnapshot && !_dragging)
            {
                Dismiss();
            }
        });
        _hide.Enabled = false;
    }

    protected override GlassPreset Preset => Host.Settings.ControlCenter with { CornerRadius = 12f };

    protected override System.Numerics.Vector2 EntranceOrigin => new(1f, 1f);

    protected override float EntranceScale => 0.8f;

    /// <param name="keep">На снимке есть пометки: не прятать его, пока пользователь не решит сам.</param>
    public void Show(Pixels picture, bool keep)
    {
        _video = null;
        Place(picture, keep);
    }

    /// <summary>Показывает готовую запись экрана.</summary>
    /// <param name="length">Длительность, готовая надпись.</param>
    public void Show(Pixels picture, string video, string length)
    {
        (_video, _length) = (video, length);
        Place(picture, keep: false);
    }

    private void Place(Pixels picture, bool keep)
    {
        Release();
        (_picture, _keep) = (picture, keep);
        var scale = Math.Min(1f / Host.Scale, Math.Min(MaxWidth / picture.Width, MaxHeight / picture.Height));
        var width = MathF.Round(Math.Max(96f, picture.Width * scale) + (2f * Frame));
        var height = MathF.Round(Math.Max(64f, picture.Height * scale) + (2f * Frame));
        SetArea(new Box(Host.ScreenWidth - width - Margin, Host.ScreenHeight - height - Margin, width, height));
        if (!keep)
        {
            _shell.Shots.Editor.Forget();
        }

        Open();
        _hide.Restart();
        _hide.Enabled = !keep;
    }

    protected override void Draw(Canvas canvas)
    {
        if (_picture is not { } picture)
        {
            return;
        }

        var body = new Box(0f, 0f, Area.Width, Area.Height).Inset(Frame, Frame);
        canvas.Fill(body, 8f, Theme.IsDark ? Theme.Black(0.35f) : Theme.White(0.6f));
        var fitted = WindowGrid.Fit(body, (picture.Width, picture.Height));
        if (fitted.Width > body.Width - 2f && fitted.Height > body.Height - 2f)
        {
            canvas.RoundImage(picture, body, 8f);
        }
        else
        {
            canvas.Image(picture, fitted);
        }

        canvas.Stroke(body, 8f, Theme.White(Theme.IsDark ? 0.18f : 0.5f));
        Zone(new Box(0f, 0f, Area.Width, Area.Height), "снимок", () =>
        {
            Close();
            if (_video is { } video)
            {
                _shell.Look.ShowOver(video, Native.Win32.GetForegroundWindow());
            }
            else
            {
                _shell.Shots.Editor.Edit(picture, resume: _keep);
            }
        }, drag: (x, y) => Pull(picture, x, y), released: () => _press = null);
        if (_video is not null)
        {
            canvas.Circle(body.CenterX, body.CenterY, 19f, Theme.Black(0.55f));
            canvas.Glyph(Glyphs.Play, Box.Centered(body.CenterX + 1f, body.CenterY, 30f, 30f), 15f, Theme.White(1f));
            var width = canvas.Measure(_length, 11.5f, Vortice.DirectWrite.FontWeight.SemiBold) + 14f;
            var time = new Box(body.Right - width - 6f, body.Bottom - 26f, width, 20f);
            canvas.Fill(time, 7f, Theme.Black(0.6f));
            canvas.Text(_length, time, 11.5f, Theme.White(1f), Vortice.DirectWrite.FontWeight.SemiBold, Align.Center);
        }

        if (Hover is not null)
        {
            var close = new Box(10f, 10f, 22f, 22f);
            canvas.Circle(close.CenterX, close.CenterY, 11f, Theme.Black(Equals(Hover, "закрыть") ? 0.75f : 0.55f));
            canvas.Glyph(Glyphs.Close, close, 9f, Theme.White(1f));
            Zone(close, "закрыть", Dismiss);
        }
    }

    /// <summary>Снимок можно вытащить мышью прямо в папку, переписку или письмо.</summary>
    private void Pull(Pixels picture, float x, float y)
    {
        _press ??= (x, y);
        if (_dragging || (Math.Abs(x - _press.Value.X) < 7f && Math.Abs(y - _press.Value.Y) < 7f))
        {
            return;
        }

        (_dragging, _press) = (true, null);
        var video = _video;
        Host.Background(() => video ?? DragFolder.Save(Screenshots.ToPng(picture)), file =>
        {
            var taken = false;
            try
            {
                if (Keyboard.IsHeld(1)) // пока файл готовился, кнопку могли отпустить
                {
                    Host.RunModal(() => taken = FileDrag.Drag(Window.Input, [file]));
                }
            }
            finally
            {
                _dragging = false;
                if (taken)
                {
                    Close();
                }
                else if (IsOpen && !_keep)
                {
                    _hide.Restart();
                }
            }
        }, () => _dragging = false);
    }

    private void Dismiss()
    {
        Close();
        _shell.Shots.Editor.Forget();
    }

    protected override void OnClosed() => _hide.Enabled = false;

    protected override void OnHidden() => Release();

    private void Release()
    {
        if (_picture is not null)
        {
            Host.Canvas.Forget(_picture);
            _picture = null;
        }
    }
}
