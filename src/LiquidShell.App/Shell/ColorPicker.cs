using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Shell;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace LiquidShell.App.Shell;

/// <summary>Пипетка: лупа рядом с курсором, щелчок копирует код цвета, Esc или правая кнопка отменяют.</summary>
internal sealed class ColorPicker : GlassPanel
{
    private const float PanelWidth = 156f;
    private const float PanelHeight = 188f;
    private const float Side = 13f;
    private const int Count = 13;
    private const float Cell = 10f;
    private const float Distance = 26f; // лупа не должна попасть в то, что сама увеличивает
    private const int Escape = 0x1B;

    private readonly ShellController _shell;
    private NativePoint _cursor;
    private byte[] _pixels = new byte[Count * Count * 4];

    public ColorPicker(ShellController shell)
        : base(shell.Host, "LiquidShell.Picker", activatable: true) => _shell = shell;

    protected override GlassPreset Preset => Host.Settings.ControlCenter with { CornerRadius = 20f };

    protected override float OverlayStrength => Math.Min(1f, Host.Settings.GlassTint + 0.25f);

    /// <summary>Цвет под курсором.</summary>
    internal string Code => CodeOf(_pixels[Middle + 2], _pixels[Middle + 1], _pixels[Middle]);

    private static int Middle => ((Count * Count) / 2) * 4;

    internal static string CodeOf(byte red, byte green, byte blue) => $"#{red:X2}{green:X2}{blue:X2}";

    public override void Open()
    {
        Win32.GetCursorPos(out _cursor);
        Read();
        Place();
        Window.SetInputArea(Host.Screen); // щелчок в любой точке экрана наш и до программ не доходит
        base.Open();
    }

    /// <summary>Подставляет точки экрана: нужно для снимков в тестах.</summary>
    internal void SetSample(NativePoint cursor, byte[] pixels)
    {
        (_cursor, _pixels) = (cursor, pixels);
        Place();
    }

    /// <summary>Под курсором всё может меняться само, поэтому картинка читается на каждом кадре.</summary>
    protected override bool Step(double seconds)
    {
        if (!IsOpen)
        {
            return false;
        }

        Win32.GetCursorPos(out _cursor);
        Read();
        Place();
        return true;
    }

    private void Read() => _pixels = Host.IsHeadless ? _pixels : ScreenPixels.Read(_cursor, Count);

    private void Place()
    {
        var (x, y) = ((_cursor.X - Host.Screen.Left) / Host.Scale, (_cursor.Y - Host.Screen.Top) / Host.Scale);
        SetArea(new Box(
            x + Distance + PanelWidth > Host.ScreenWidth ? x - Distance - PanelWidth : x + Distance,
            y + Distance + PanelHeight > Host.ScreenHeight ? y - Distance - PanelHeight : y + Distance, PanelWidth, PanelHeight));
    }

    protected override void Draw(Canvas canvas)
    {
        Zone(new Box(-10000f, -10000f, 20000f, 20000f), "экран", Pick, Close);
        for (var i = 0; i < Count * Count; i++)
        {
            canvas.Fill(new Box(Side + (i % Count * Cell), Side + (i / Count * Cell), Cell, Cell), 0f, ColorAt(i * 4));
        }

        var frame = new Box(Side, Side, Count * Cell, Count * Cell);
        canvas.Stroke(frame, 0f, Theme.Separator);
        var center = Box.Centered(frame.CenterX, frame.CenterY, Cell + 2f, Cell + 2f);
        canvas.Stroke(center.Inset(-1f, -1f), 0f, Theme.Black(0.7f));
        canvas.Stroke(center, 0f, Theme.White(1f), 1.5f);

        var line = new Box(Side, frame.Bottom + 9f, frame.Width, 26f);
        canvas.Fill(line with { Width = 26f }, 8f, ColorAt(Middle));
        canvas.Stroke(line with { Width = 26f }, 8f, Theme.Separator);
        canvas.Text(Code, line with { X = line.X + 36f, Width = line.Width - 36f }, 15f, Theme.Text, FontWeight.SemiBold);
    }

    private Color4 ColorAt(int at) => new(_pixels[at + 2] / 255f, _pixels[at + 1] / 255f, _pixels[at] / 255f, 1f);

    private void Pick()
    {
        var (code, color) = (Code, ColorAt(Middle));
        Close();
        _shell.CopyColor(code, color);
    }

    protected override void OnKey(int key)
    {
        if (key == Escape)
        {
            Close();
        }
    }

    protected override void OnDeactivated() => Close();
}