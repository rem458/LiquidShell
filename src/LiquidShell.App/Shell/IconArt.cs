using System.IO;
using LiquidShell.Core.Settings;
using LiquidShell.Native.Shell;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace LiquidShell.App.Shell;

/// <summary>Цвета плитки значка и знака на ней.</summary>
internal readonly record struct IconPlate(Color4 Top, Color4 Bottom, Color4 Symbol, Color4 Edge);

/// <summary>
/// Значки, нарисованные самой программой: у встроенных программ Windows они разного вида,
/// а здесь — одна плитка, один свет сверху и белый знак. Рисунки собственные, из простых фигур.
/// </summary>
internal static class IconArt
{
    public const float TileRadius = 0.2237f;

    private enum Drawing
    {
        Glyph,
        Folder,
        Prompt,
        Clock,
        Calculator,
        Note,
        Picture,
        Weather,
        Paint,
    }

    private sealed record Art(int Top, int Bottom, Drawing Drawing, string Glyph = "", float Size = 0.52f);

    private static readonly (string Key, Art Art)[] _known =
    [
        ("Microsoft.Windows.Explorer", new(0x5AC8FA, 0x0A7AFF, Drawing.Folder)),
        ("windows.immersivecontrolpanel_", new(0xB4B7BE, 0x72757D, Drawing.Glyph, Glyphs.Settings, 0.6f)),
        ("Microsoft.Windows.ControlPanel", new(0x9AA3B2, 0x566074, Drawing.Glyph, Glyphs.Controls)),
        ("Microsoft.Windows.AdministrativeTools", new(0x9AA3B2, 0x566074, Drawing.Glyph, "\uE90F")),
        ("Microsoft.WindowsStore_", new(0x3FA9FF, 0x0A5BEA, Drawing.Glyph, "\uE7BF", 0.5f)),
        ("Microsoft.WindowsNotepad_", new(0xFFFFFF, 0xEDEDF0, Drawing.Note)),
        ("Microsoft.MicrosoftStickyNotes_", new(0xFFE066, 0xFFC107, Drawing.Glyph, Glyphs.Note, 0.5f)),
        ("Microsoft.WindowsCalculator_", new(0x4A4A4E, 0x1C1C1E, Drawing.Calculator)),
        ("Microsoft.WindowsCamera_", new(0xD6D8DD, 0x8E9198, Drawing.Glyph, Glyphs.Camera)),
        ("Microsoft.Windows.Photos_", new(0xFFFFFF, 0xEDEDF0, Drawing.Picture)),
        ("Microsoft.ScreenSketch_", new(0xC58BFF, 0x7A3FF2, Drawing.Glyph, "\uE7A8")),
        ("Microsoft.Paint_", new(0xFFFFFF, 0xEDEDF0, Drawing.Paint)),
        ("Microsoft.WindowsAlarms_", new(0x4A4A4E, 0x1C1C1E, Drawing.Clock)),
        ("Microsoft.BingWeather_", new(0x4FB6FF, 0x1668E3, Drawing.Weather)),
        ("Microsoft.WindowsSoundRecorder_", new(0xFF7A70, 0xE8291C, Drawing.Glyph, Glyphs.Microphone)),
        ("Microsoft.ZuneMusic_", new(0xFF6A88, 0xF5204B, Drawing.Glyph, "\uEC4F")),
        ("Microsoft.Windows.MediaPlayer32", new(0xFFA64D, 0xF26A0A, Drawing.Glyph, Glyphs.Play, 0.46f)),
        ("Microsoft.WindowsTerminal_", new(0x4A4A4E, 0x151517, Drawing.Prompt)),
        ("Microsoft.SecHealthUI_", new(0x5AC8FA, 0x0A7AFF, Drawing.Glyph, "\uEA18")),
        ("Microsoft.YourPhone_", new(0x54D6E8, 0x0A93C9, Drawing.Glyph, "\uE8EA")),
        ("Microsoft.GetHelp_", new(0x5AC8FA, 0x0A7AFF, Drawing.Glyph, "\uE897", 0.5f)),
        ("Microsoft.WindowsFeedbackHub_", new(0xFFB340, 0xF07C00, Drawing.Glyph, "\uED15", 0.5f)),
        ("Microsoft.Windows.RemoteDesktop", new(0x6FA8FF, 0x2A55D9, Drawing.Glyph, Glyphs.Monitor)),
        ("Microsoft.WindowsMaps_", new(0x6BDE84, 0x1FA64A, Drawing.Glyph, "\uE707")),
        ("explorer.exe", new(0x5AC8FA, 0x0A7AFF, Drawing.Folder)),
        ("Taskmgr.exe", new(0x4A4A4E, 0x151517, Drawing.Glyph, "\uE9D9")),
        ("powershell.exe", new(0x3E7BD6, 0x123A7C, Drawing.Prompt)),
        ("pwsh.exe", new(0x3E7BD6, 0x123A7C, Drawing.Prompt)),
        ("cmd.exe", new(0x4A4A4E, 0x151517, Drawing.Prompt)),
        ("notepad.exe", new(0xFFFFFF, 0xEDEDF0, Drawing.Note)),
        ("mspaint.exe", new(0xFFFFFF, 0xEDEDF0, Drawing.Paint)),
    ];

    /// <summary>Есть ли у программы свой значок в наборе.</summary>
    public static bool Has(InstalledApp app) => Find(app) is not null;

    private static Art? Find(InstalledApp app)
    {
        foreach (var (key, art) in _known)
        {
            var isFile = key.EndsWith(".exe", StringComparison.Ordinal);

            // Программу узнаём по файлу, только если он лежит в папке Windows: так зовут и чужие
            if (isFile
                ? new[] { app.Target, app.Id }.Any(path => path is not null && IsWindowsFile(path) && Path.GetFileName(path).Equals(key, StringComparison.OrdinalIgnoreCase))
                : app.Id.StartsWith(key, StringComparison.OrdinalIgnoreCase))
            {
                return art;
            }
        }

        return null;
    }

    private static bool IsWindowsFile(string path) =>
        path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}", StringComparison.OrdinalIgnoreCase); // так Windows обозначает System32

    /// <summary>Плитка в выбранном стиле.</summary>
    /// <param name="top">Цвет сверху в обычном, цветном стиле.</param>
    /// <param name="bottom">Цвет снизу.</param>
    public static IconPlate Plate(IconStyle style, Theme theme, int top, int bottom)
    {
        var (light, deep) = (Theme.Rgb(top), Theme.Rgb(bottom));
        var isPale = Lightness(deep) > 0.8f;
        return style switch
        {
            IconStyle.Dark => new(
                Theme.Rgb(0x3C3C40), Theme.Rgb(0x18181A), isPale || Lightness(light) < 0.35f || IsGray(light) ? Theme.White(0.95f) : Mix(light, Theme.White(1f), 0.12f), Theme.White(0.14f)),
            IconStyle.Clear => theme.IsDark
                ? new(Theme.White(0.24f), Theme.White(0.1f), Theme.White(0.95f), Theme.White(0.26f))
                : new(Theme.White(0.72f), Theme.White(0.42f), Theme.Black(0.74f), Theme.White(0.8f)),
            IconStyle.Tinted => new(
                Mix(theme.Accent, Theme.Black(1f), 0.55f), Mix(theme.Accent, Theme.Black(1f), 0.78f), Mix(theme.Accent, Theme.White(1f), 0.45f), Theme.White(0.14f)),
            _ => new(light, deep, isPale ? Theme.Rgb(0x3A3A3C) : Theme.White(1f), Theme.Black(0.08f)),
        };
    }

    public static void DrawPlate(Canvas canvas, Box tile, in IconPlate plate, float opacity = 1f)
    {
        canvas.Gradient(tile, tile.Width * TileRadius, Theme.Fade(plate.Top, opacity), Theme.Fade(plate.Bottom, opacity));
        if (tile.Width >= 24f)
        {
            canvas.Stroke(tile, tile.Width * TileRadius, Theme.Fade(plate.Edge, opacity));
        }
    }

    /// <summary>Рисует свой значок программы.</summary>
    /// <returns>false, если программы в наборе нет.</returns>
    public static bool Draw(Canvas canvas, InstalledApp app, Box tile, IconStyle style, Theme theme, float opacity)
    {
        if (Find(app) is not { } art)
        {
            return false;
        }

        var plate = Plate(style, theme, art.Top, art.Bottom);
        DrawPlate(canvas, tile, plate, opacity);
        var isColored = style == IconStyle.Color;
        var symbol = Theme.Fade(plate.Symbol, opacity);
        var size = tile.Width;
        switch (art.Drawing)
        {
            case Drawing.Folder:
                DrawFolder(canvas, Box.Centered(tile.CenterX, tile.CenterY, size * 0.62f, size * 0.62f), symbol, Theme.Fade(symbol, 0.55f), default);
                break;

            case Drawing.Prompt:
                var (x, y) = (tile.X + (size * 0.24f), tile.Y + (size * 0.33f));
                var width = Math.Max(1.2f, size * 0.07f);
                canvas.Line(x, y, x + (size * 0.17f), y + (size * 0.16f), symbol, width);
                canvas.Line(x + (size * 0.17f), y + (size * 0.16f), x, y + (size * 0.32f), symbol, width);
                canvas.Line(x + (size * 0.24f), y + (size * 0.34f), x + (size * 0.5f), y + (size * 0.34f), symbol, width);
                break;

            case Drawing.Clock:
                DrawClock(canvas, tile, isColored ? Theme.White(opacity) : Theme.Fade(symbol, 0.22f), isColored ? Theme.Rgb(0x1C1C1E, opacity) : symbol,
                    isColored ? Theme.Rgb(0xFF9F0A, opacity) : symbol);
                break;

            case Drawing.Calculator:
                DrawCalculator(canvas, tile, symbol, isColored ? Theme.Rgb(0xFF9F0A, opacity) : symbol, Theme.Fade(symbol, 0.42f));
                break;

            case Drawing.Note:
                if (isColored)
                {
                    canvas.PushClip(tile with { Height = size * 0.26f });
                    canvas.Gradient(tile, size * TileRadius, Theme.Rgb(0xFFD84D, opacity), Theme.Rgb(0xFFC21A, opacity));
                    canvas.PopClip();
                }

                for (var i = 0; i < 3; i++)
                {
                    var line = new Box(tile.X + (size * 0.18f), tile.Y + (size * (0.4f + (i * 0.16f))), size * (i == 2 ? 0.4f : 0.64f), Math.Max(1f, size * 0.045f));
                    canvas.Fill(line, line.Height / 2f, Theme.Fade(symbol, isColored ? 0.35f : 0.85f));
                }

                break;

            case Drawing.Picture:
                DrawPicture(canvas, tile, isColored, symbol, opacity);
                break;

            case Drawing.Weather:
                canvas.Circle(tile.X + (size * 0.38f), tile.Y + (size * 0.4f), size * 0.16f, isColored ? Theme.Rgb(0xFFD60A, opacity) : Theme.Fade(symbol, 0.6f));
                canvas.Circle(tile.X + (size * 0.45f), tile.Y + (size * 0.62f), size * 0.12f, symbol);
                canvas.Circle(tile.X + (size * 0.6f), tile.Y + (size * 0.54f), size * 0.17f, symbol);
                canvas.Fill(new Box(tile.X + (size * 0.33f), tile.Y + (size * 0.55f), size * 0.47f, size * 0.19f), size * 0.095f, symbol);
                break;

            case Drawing.Paint:
                int[] colors = [0xFF453A, 0xFF9F0A, 0x30D158, 0x0A84FF, 0xBF5AF2];
                for (var i = 0; i < colors.Length; i++)
                {
                    var angle = (i * MathF.Tau / colors.Length) - (MathF.PI / 2f);
                    canvas.Circle(
                        tile.CenterX + (MathF.Cos(angle) * size * 0.23f), tile.CenterY + (MathF.Sin(angle) * size * 0.23f), size * 0.12f,
                        isColored ? Theme.Rgb(colors[i], opacity) : Theme.Fade(symbol, 0.5f + (i * 0.12f)));
                }

                break;

            default:
                canvas.Glyph(art.Glyph, tile, size * art.Size, symbol);
                break;
        }

        return true;
    }

    /// <summary>Папка целиком, без плитки: так она стоит в Dock.</summary>
    /// <param name="glyph">Знак на папке, например стрелка у загрузок.</param>
    public static void DrawFolder(Canvas canvas, Box box, IconStyle style, Theme theme, string glyph, float opacity = 1f)
    {
        var plate = Plate(style, theme, 0x7CCBFF, 0x3E9DF2);
        var front = style switch
        {
            IconStyle.Color => Theme.Rgb(0x6FC2FB, opacity),
            IconStyle.Clear => Theme.White(0.86f * opacity),
            _ => Mix(plate.Symbol, plate.Bottom, 0.25f) is var mixed ? Theme.Fade(mixed, opacity * 0.92f) : default,
        };
        var back = style is IconStyle.Color ? Theme.Rgb(0x3D93DE, opacity) : Theme.Fade(front, 0.55f);
        var place = box.Inset(box.Width * 0.04f, box.Height * 0.04f);
        DrawFolder(canvas, place, front, back, style is IconStyle.Color ? Theme.Rgb(0x4AA9EE, opacity) : default);
        if (glyph.Length > 0 && box.Width >= 24f)
        {
            canvas.Glyph(
                glyph, new Box(place.X, place.Y + (place.Height * 0.3f), place.Width, place.Height * 0.54f), place.Width * 0.32f,
                style is IconStyle.Color ? Theme.Rgb(0x2B7CC4, opacity * 0.85f) : style == IconStyle.Clear ? Theme.Black(0.5f * opacity) : new Color4(plate.Bottom.R, plate.Bottom.G, plate.Bottom.B, 0.7f * opacity));
        }
    }

    /// <summary>Знак для папок, которые есть у каждого.</summary>
    public static string FolderGlyph(string path)
    {
        var name = path.TrimEnd('\\');
        return Is(Environment.SpecialFolder.MyDocuments) ? Glyphs.Document
            : Is(Environment.SpecialFolder.MyPictures) ? "\uE91B"
            : Is(Environment.SpecialFolder.MyMusic) ? "\uEC4F"
            : Is(Environment.SpecialFolder.MyVideos) ? Glyphs.Video
            : Is(Environment.SpecialFolder.DesktopDirectory) ? Glyphs.Monitor
            : name.EndsWith(@"\Downloads", StringComparison.OrdinalIgnoreCase) ? Glyphs.Download
            : "";

        bool Is(Environment.SpecialFolder folder) => name.Equals(Environment.GetFolderPath(folder), StringComparison.OrdinalIgnoreCase);
    }

    private static void DrawFolder(Canvas canvas, Box box, Color4 front, Color4 back, Color4 lower)
    {
        var (size, radius) = (box.Width, box.Width * 0.09f);
        var top = box.Y + (box.Height * 0.12f);
        canvas.Fill(new Box(box.X, top, size * 0.46f, size * 0.3f), radius, back);
        canvas.Fill(new Box(box.X, top + (size * 0.085f), size, size * 0.4f), radius, back);
        var face = new Box(box.X, top + (size * 0.2f), size, size * 0.56f);
        if (lower.A > 0f)
        {
            canvas.Gradient(face, radius, front, lower);
        }
        else
        {
            canvas.Fill(face, radius, front);
        }
    }

    private static void DrawClock(Canvas canvas, Box tile, Color4 dial, Color4 hands, Color4 second)
    {
        var (x, y, radius) = (tile.CenterX, tile.CenterY, tile.Width * 0.39f);
        canvas.Circle(x, y, radius, dial);
        var now = DateTime.Now;
        if (tile.Width >= 24f)
        {
            for (var i = 0; i < 12; i++)
            {
                Hand(i / 12f, radius * 0.8f, radius * 0.9f, Math.Max(0.8f, radius * 0.05f), hands);
            }
        }

        Hand(((now.Hour % 12) + (now.Minute / 60f)) / 12f, 0f, radius * 0.5f, Math.Max(1.2f, radius * 0.11f), hands);
        Hand(now.Minute / 60f, 0f, radius * 0.74f, Math.Max(1f, radius * 0.08f), hands);
        canvas.Circle(x, y, Math.Max(1f, radius * 0.08f), second);

        void Hand(float turn, float from, float to, float width, Color4 color)
        {
            var (sin, cos) = MathF.SinCos(turn * MathF.Tau);
            canvas.Line(x + (sin * from), y - (cos * from), x + (sin * to), y - (cos * to), color, width);
        }
    }

    private static void DrawCalculator(Canvas canvas, Box tile, Color4 screen, Color4 accent, Color4 key)
    {
        var size = tile.Width;
        canvas.Fill(new Box(tile.X + (size * 0.18f), tile.Y + (size * 0.17f), size * 0.64f, size * 0.17f), size * 0.045f, Theme.Fade(screen, 0.9f));
        for (var i = 0; i < 9; i++)
        {
            var center = (X: tile.CenterX + (((i % 3) - 1) * size * 0.235f), Y: tile.Y + (size * (0.46f + (i / 3 * 0.17f))));
            canvas.Circle(center.X, center.Y, size * 0.066f, i % 3 == 2 ? accent : key);
        }
    }

    private static void DrawPicture(Canvas canvas, Box tile, bool isColored, Color4 symbol, float opacity)
    {
        var size = tile.Width;
        var frame = Box.Centered(tile.CenterX, tile.CenterY, size * 0.68f, size * 0.52f);
        if (isColored)
        {
            canvas.Gradient(frame, size * 0.08f, Theme.Rgb(0x64C8FF, opacity), Theme.Rgb(0xBFE8FF, opacity));
        }
        else
        {
            canvas.Fill(frame, size * 0.08f, Theme.Fade(symbol, 0.28f));
        }

        canvas.Circle(frame.X + (size * 0.17f), frame.Y + (size * 0.15f), size * 0.065f, isColored ? Theme.Rgb(0xFFD60A, opacity) : symbol);
        canvas.PushClip(frame);
        canvas.Circle(frame.X + (size * 0.2f), frame.Bottom + (size * 0.1f), size * 0.27f, isColored ? Theme.Rgb(0x34C759, opacity) : Theme.Fade(symbol, 0.7f));
        canvas.Circle(frame.Right - (size * 0.12f), frame.Bottom + (size * 0.12f), size * 0.32f, isColored ? Theme.Rgb(0x1E9E48, opacity) : symbol);
        canvas.PopClip();
    }

    /// <summary>
    /// Чужой значок одним цветом: светлые места рисунка видны, тёмные прозрачны.
    /// Если значок стоит на светлом фоне или сам тёмный, светлое и тёмное меняются местами.
    /// </summary>
    internal static Pixels Mask(AppIcon icon, Color4 color)
    {
        var (width, height, data) = (icon.Image.Width, icon.Image.Height, icon.Image.Data);
        var lights = new float[width * height];
        var (low, high) = (1f, 0f);
        for (var i = 0; i < lights.Length; i++)
        {
            if (data[(i * 4) + 3] is > 40 and var alpha)
            {
                lights[i] = ((data[i * 4] * 0.114f) + (data[(i * 4) + 1] * 0.587f) + (data[(i * 4) + 2] * 0.299f)) / alpha;
                (low, high) = (Math.Min(low, lights[i]), Math.Max(high, lights[i]));
            }
        }

        var (sum, count) = (0f, 0);
        for (var i = 0; i < lights.Length; i++)
        {
            // У плитки смотрим на её край — это фон, у отдельного рисунка — на него весь
            var (x, y) = (i % width, i / width);
            var isEdge = Math.Min(Math.Min(x, width - 1 - x), Math.Min(y, height - 1 - y)) < width / 12;
            if (data[(i * 4) + 3] > 200 && (!icon.FillsTile || isEdge))
            {
                sum += lights[i];
                count++;
            }
        }

        var average = count == 0 ? 0.5f : sum / count;
        var inverts = icon.FillsTile ? average > 0.55f : average < 0.3f;
        var range = Math.Max(0.08f, high - low);
        var floor = icon.FillsTile ? 0f : 0.4f;
        var result = new byte[data.Length];
        for (var i = 0; i < lights.Length; i++)
        {
            var light = Math.Clamp((lights[i] - low) / range, 0f, 1f);
            var share = data[(i * 4) + 3] / 255f * (floor + ((1f - floor) * (inverts ? 1f - light : light))) * color.A;
            result[i * 4] = (byte)(color.B * share * 255f);
            result[(i * 4) + 1] = (byte)(color.G * share * 255f);
            result[(i * 4) + 2] = (byte)(color.R * share * 255f);
            result[(i * 4) + 3] = (byte)(share * 255f);
        }

        return new Pixels(width, height, result);
    }

    /// <summary>Рисунок тёмный и бесцветный: на тёмной плитке его не видно.</summary>
    internal static bool IsDark(Pixels picture)
    {
        var (sum, weight) = (0f, 0f);
        for (var i = 0; i < picture.Data.Length; i += 4)
        {
            sum += Math.Max(picture.Data[i], Math.Max(picture.Data[i + 1], picture.Data[i + 2]));
            weight += picture.Data[i + 3];
        }

        return weight > 0f && sum / weight < 0.3f;
    }

    internal static Color4 Mix(Color4 from, Color4 to, float share) => new(
        float.Lerp(from.R, to.R, share), float.Lerp(from.G, to.G, share), float.Lerp(from.B, to.B, share), float.Lerp(from.A, to.A, share));

    private static float Lightness(Color4 color) => (color.R * 0.299f) + (color.G * 0.587f) + (color.B * 0.114f);

    private static bool IsGray(Color4 color) => Math.Max(color.R, Math.Max(color.G, color.B)) - Math.Min(color.R, Math.Min(color.G, color.B)) < 0.08f;
}
