using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Shell;
using Vortice.DirectWrite;

namespace LiquidShell.App.Shell;

/// <summary>
/// Программы, работающие в фоне. Щелчки уходят прямо программе, поэтому открываются её собственные окна и меню.
/// </summary>
internal sealed partial class TrayPanel : GlassPanel
{
    private const int Columns = 5;
    private const float Cell = 44f;
    private const float Side = 12f;
    private const float Header = 42f;
    private const float Footer = 46f;

    private readonly ShellController _shell;
    private readonly ShellTimer _close;
    private readonly Dictionary<TrayKey, (IconImage Source, Pixels Picture, bool IsLight)> _pictures = [];
    private readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<TrayIcon> _missing = [];
    private IReadOnlyList<TrayIcon> _icons = [];
    private (TrayKey Key, long Time)? _clicked;
    private float _center;

    public TrayPanel(ShellController shell)
        : base(shell.Host, "LiquidShell.TrayPanel")
    {
        _shell = shell;

        // Многие программы открываются двойным щелчком, поэтому после первого панель ждёт второй
        _close = Host.Every(GetDoubleClickTime() / 1000d, () =>
        {
            _close!.Enabled = false;
            if (IsOpen)
            {
                _shell.Popups.CloseAll();
            }
        });
        _close.Enabled = false;
    }

    internal IReadOnlyList<TrayIcon> Icons => _icons;

    protected override GlassPreset Preset => Host.Settings.ControlCenter with { CornerRadius = 20f };

    protected override float OverlayStrength => Math.Min(1f, Host.Settings.GlassTint + 0.1f);

    protected override Vector2 EntranceOrigin => new(Area.Width > 0f ? Math.Clamp((_center - Area.X) / Area.Width, 0f, 1f) : 0.5f, 0f);

    protected override float EntranceScale => 0.9f;

    /// <param name="center">Под чем стоит панель.</param>
    public void Toggle(float center)
    {
        if (IsOpen)
        {
            _shell.Popups.CloseAll();
            return;
        }

        (_center, _clicked) = (center, null);
        _close.Enabled = false;
        Refresh(always: true);
        _shell.Popups.Open(this, "трей");
        if (_shell.Tray is { } tray)
        {
            var known = tray.Icons;
            Host.Background(() => TrayHost.FindMissing(known, ReadPicture), missing =>
            {
                _missing = missing;
                Refresh();
                tray.Ask(missing); // ответившие станут обычными значками с меню
            });
        }
    }

    /// <summary>Значки изменились.</summary>
    public void Refresh(bool always = false)
    {
        if (IsOpen || always)
        {
            var known = _shell.Tray?.Icons ?? [];
            SetIcons([.. known, .. _missing.Where(icon => !known.Any(item => item.Key == icon.Key))]);
        }
    }

    internal void SetIcons(IReadOnlyList<TrayIcon> icons)
    {
        var rows = Math.Max(1, (icons.Count + Columns - 1) / Columns);
        var resized = _icons.Count == 0 || Math.Max(1, (_icons.Count + Columns - 1) / Columns) != rows || !IsOpen;
        _icons = icons;
        if (resized)
        {
            const float width = (Columns * Cell) + (2f * Side);
            SetArea(new Box(
                MathF.Round(Math.Clamp(_center - (width / 2f), 10f, Math.Max(10f, Host.ScreenWidth - width - 10f))), TopBar.Height + 8f,
                width, Header + (rows * Cell) + Footer));
        }

        Invalidate();
    }

    protected override void Draw(Canvas canvas)
    {
        canvas.Text(Tr("В фоне"), new Box(Side + 6f, 8f, 90f, 28f), 13.5f, Theme.Text, FontWeight.SemiBold);
        var stock = Tr("Панель Windows");
        var width = canvas.Measure(stock, 11.5f) + 20f;
        var button = new Box(Area.Width - Side - width - 2f, 10f, width, 24f);
        canvas.Fill(button, 12f, Equals(Hover, "панель") ? Theme.ControlStrong : Theme.Control);
        canvas.Text(stock, button, 11.5f, Theme.Text, align: Align.Center);
        Zone(button, "панель", _shell.ToggleTaskbar);

        var places = new Dictionary<TrayKey, NativeRect>();
        TrayIcon? hovered = null;
        for (var i = 0; i < _icons.Count; i++)
        {
            var icon = _icons[i];
            var cell = new Box(Side + (i % Columns * Cell), Header + (i / Columns * Cell), Cell, Cell);
            if (Equals(Hover, icon.Key))
            {
                hovered = icon;
                canvas.Fill(cell.Inset(3f, 3f), 10f, Equals(Pressed, icon.Key) ? Theme.ControlStrong : Theme.Hover);
            }

            DrawIcon(canvas, icon, cell);
            places[icon.Key] = ToScreen(cell);
            Zone(cell, icon.Key, () => Click(icon), () => Send(icon, TrayClick.Right));
        }

        if (IsOpen)
        {
            _shell.Tray?.SetPlaces(places);
        }

        var line = new Box(Side + 6f, Area.Height - Footer + 1f, Area.Width - (2f * Side) - 12f, Footer - 12f);
        canvas.Fill(new Box(line.X, line.Y - 1f, line.Width, 1f), 0f, Theme.Separator);
        var text = hovered is not null ? Describe(hovered)
            : _icons.Count == 0 ? Tr("Сейчас ничего не работает") : Tr("Щелчок открывает, правый показывает меню");
        canvas.Text(
            text, line with { Y = line.Y + 3f }, 11.5f, hovered is null ? Theme.Secondary : Theme.Text, align: Align.Center, wrap: true);
    }

    private void DrawIcon(Canvas canvas, TrayIcon icon, Box cell)
    {
        if (Picture(icon) is not { } known)
        {
            canvas.Fill(Box.Centered(cell.CenterX, cell.CenterY, 20f, 20f), 5f, Theme.Control);
            canvas.Text(Describe(icon) is { Length: > 0 } name ? name[..1] : "", cell, 11f, Theme.Secondary, align: Align.Center);
            return;
        }

        if (known.IsLight && !Theme.IsDark)
        {
            canvas.Fill(Box.Centered(cell.CenterX, cell.CenterY, 26f, 26f), 7f, Theme.Black(0.45f)); // белый значок на светлом стекле не виден
        }

        // Мелкие значки рисуются точка в точку, иначе они мутнеют
        var side = known.Picture.Width / Host.Scale;
        side = side > 20f ? 20f : side;
        var place = WindowGrid.Fit(Box.Centered(cell.CenterX, cell.CenterY, side, side), (known.Picture.Width, known.Picture.Height));
        canvas.Image(known.Picture, place with { X = Snap(place.X), Y = Snap(place.Y) });

        float Snap(float value) => MathF.Round(value * Host.Scale) / Host.Scale;
    }

    private (IconImage Source, Pixels Picture, bool IsLight)? Picture(TrayIcon icon)
    {
        if (icon.Image is not { } image)
        {
            return null;
        }

        if (_pictures.TryGetValue(icon.Key, out var known))
        {
            if (ReferenceEquals(known.Source, image))
            {
                return known;
            }

            Host.Canvas.Forget(known.Picture);
        }

        known = (image, new Pixels(image.Width, image.Height, image.Pixels), IsLight(image));
        _pictures[icon.Key] = known;
        return known;
    }

    /// <summary>Значок почти белый: рассчитан только на тёмную панель.</summary>
    internal static bool IsLight(IconImage image)
    {
        long light = 0;
        long cover = 0;
        for (var i = 0; i < image.Pixels.Length; i += 4)
        {
            light += Math.Min(image.Pixels[i], Math.Min(image.Pixels[i + 1], image.Pixels[i + 2]));
            cover += image.Pixels[i + 3];
        }

        return cover > 0 && light > cover * 0.82;
    }

    private NativeRect ToScreen(Box box) => new()
    {
        Left = Window.Panel.Left + (int)MathF.Round(box.X * Host.Scale),
        Top = Window.Panel.Top + (int)MathF.Round(box.Y * Host.Scale),
        Right = Window.Panel.Left + (int)MathF.Round(box.Right * Host.Scale),
        Bottom = Window.Panel.Top + (int)MathF.Round(box.Bottom * Host.Scale),
    };

    /// <summary>Подсказка самой программы, а без неё — название файла.</summary>
    private string Describe(TrayIcon icon)
    {
        if (icon.Tip.Length > 0)
        {
            return icon.Tip;
        }

        if (icon.Path is not { } path)
        {
            return Tr("Программа");
        }

        if (!_names.TryGetValue(path, out var name))
        {
            var description = File.Exists(path) ? FileVersionInfo.GetVersionInfo(path).FileDescription : null;
            _names[path] = name = string.IsNullOrWhiteSpace(description) ? Path.GetFileNameWithoutExtension(path) : description;
        }

        return name;
    }

    private void Click(TrayIcon icon)
    {
        var now = Environment.TickCount64;
        var isDouble = _clicked is { } last && last.Key == icon.Key && now - last.Time <= GetDoubleClickTime();
        _clicked = isDouble ? null : (icon.Key, now);
        if (!Send(icon, isDouble ? TrayClick.Double : TrayClick.Left))
        {
            return;
        }

        if (isDouble)
        {
            _shell.Popups.CloseAll();
        }
        else
        {
            _close.Restart();
        }
    }

    /// <returns>false, если программа не сказала, как ей передать щелчок.</returns>
    private bool Send(TrayIcon icon, TrayClick click)
    {
        if (icon.CanClick)
        {
            Win32.GetCursorPos(out var point);
            if (TrayHost.Click(icon, click, point))
            {
                return true;
            }
        }

        if (string.Equals(Path.GetFileName(icon.Path), "SecurityHealthSystray.exe", StringComparison.OrdinalIgnoreCase))
        {
            _shell.Popups.CloseAll();
            _shell.Launch("windowsdefender:");
        }
        else
        {
            _shell.ToggleTaskbar(); // значок есть на стандартной панели, там он ответит
            _shell.Notice.Show(Describe(icon), Tr("Эта программа не принимает щелчки отсюда. Её значок есть на панели Windows внизу."));
        }

        return false;
    }

    /// <summary>Картинка, которую Windows запомнила для значка.</summary>
    internal static IconImage? ReadPicture(byte[] data)
    {
        try
        {
            using var stream = new MemoryStream(data);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            var picture = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
            var pixels = new byte[picture.PixelWidth * picture.PixelHeight * 4];
            picture.CopyPixels(pixels, picture.PixelWidth * 4, 0);
            return new IconImage(picture.PixelWidth, picture.PixelHeight, pixels);
        }
        catch (Exception error) when (error is NotSupportedException or IOException or ArgumentException or COMException)
        {
            return null;
        }
    }

    protected override void OnClosed()
    {
        _close.Enabled = false;
        ShowPlace();
    }

    /// <summary>Пока панель закрыта, программы открывают свои окна у стрелки в строке меню.</summary>
    public void ShowPlace()
    {
        if (!IsOpen)
        {
            _shell.Tray?.SetPlaces(new Dictionary<TrayKey, NativeRect> { [default] = _shell.TopBar.TrayPlace });
        }
    }

    protected override void OnHidden()
    {
        foreach (var known in _pictures.Values)
        {
            Host.Canvas.Forget(known.Picture);
        }

        _pictures.Clear();
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetDoubleClickTime();
}