using System.Numerics;
using LiquidShell.Core.Imaging;
using LiquidShell.Core.Settings;
using Microsoft.Win32;
using Vortice.Mathematics;

namespace LiquidShell.App.Shell;

/// <summary>Цвета интерфейса. Их намеренно мало: строгий вид держится на двух оттенках текста и одном акценте.</summary>
internal sealed record Theme(
    bool IsDark, Color4 Text, Color4 Secondary, Color4 Tertiary, Color4 Separator, Color4 Hover, Color4 Control,
    Color4 ControlStrong, Color4 Accent, Color4 OnAccent, Vector3 Glass)
{
    public static Theme Dark { get; } = new(
        true, White(0.95f), White(0.6f), White(0.35f), White(0.13f), White(0.1f), White(0.11f), White(0.24f),
        Rgb(0x0A84FF), White(1f), new Vector3(0.11f, 0.11f, 0.118f));

    public static Theme Light { get; } = new(
        false, Black(0.86f), Black(0.55f), Black(0.32f), Black(0.11f), Black(0.07f), Black(0.07f), Black(0.16f),
        Rgb(0x007AFF), White(1f), new Vector3(0.965f, 0.965f, 0.975f));

    public static Theme For(AppearanceMode mode) => mode switch
    {
        AppearanceMode.Dark => Dark,
        AppearanceMode.Light => Light,
        _ => IsSystemLight ? Light : Dark,
    };

    /// <summary>Та же тема с оттенком обоев: выделение берёт их тон, стекло — едва заметный намёк на него.</summary>
    /// <param name="depth">Насколько сильно окрашено стекло: 0 — намёк, 1 — явно.</param>
    public Theme Tinted(Hsl color, float depth = 0f)
    {
        var (red, green, blue) = WallpaperColor.Accent(color).ToRgb();
        var glass = new Hsl(
            color.Hue, Math.Min(color.Saturation * (1f + depth), float.Lerp(IsDark ? 0.1f : 0.35f, IsDark ? 0.5f : 0.8f, depth)),
            float.Lerp(IsDark ? 0.12f : 0.955f, IsDark ? 0.17f : 0.88f, depth)).ToRgb();
        return this with { Accent = new Color4(red, green, blue, 1f), Glass = new Vector3(glass.Red, glass.Green, glass.Blue) };
    }

    private static bool IsSystemLight => Registry.GetValue(
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is not 0;

    public static Color4 Rgb(int value, float alpha = 1f) => new(
        ((value >> 16) & 255) / 255f, ((value >> 8) & 255) / 255f, (value & 255) / 255f, alpha);

    /// <summary>Тот же цвет, но прозрачнее.</summary>
    public static Color4 Fade(Color4 color, float share) => new(color.R, color.G, color.B, color.A * share);

    public static Color4 White(float alpha) => new(1f, 1f, 1f, alpha);

    public static Color4 Black(float alpha) => new(0f, 0f, 0f, alpha);
}

/// <summary>
/// Знаки шрифта Segoe Fluent Icons. Он есть в каждой Windows 11,
/// а значки Apple распространять нельзя.
/// </summary>
internal static class Glyphs
{
    public const string Wifi = "\uE701";
    public const string Ethernet = "\uE839";
    public const string Offline = "\uF384";
    public const string Bluetooth = "\uE702";
    public const string VolumeMuted = "\uE74F";
    public const string VolumeLow = "\uE993";
    public const string VolumeMedium = "\uE994";
    public const string VolumeHigh = "\uE995";
    public const string Brightness = "\uE706";
    public const string Moon = "\uE708";
    public const string Search = "\uE721";
    public const string Settings = "\uE713";
    public const string Controls = "\uE9E9";
    public const string Speaker = "\uE7F5";
    public const string Headphones = "\uE7F6";
    public const string Monitor = "\uE7F4";
    public const string Play = "\uF5B0";
    public const string Pause = "\uF8AE";
    public const string Next = "\uF8AD";
    public const string Previous = "\uF8AC";
    public const string ChevronLeft = "\uE76B";
    public const string ChevronRight = "\uE76C";
    public const string ChevronDown = "\uE70D";
    public const string Check = "\uE73E";
    public const string Trash = "\uE74D";
    public const string Apps = "\uE71D";
    public const string Music = "\uE8D6";
    public const string Camera = "\uE722";
    public const string Lock = "\uE72E";
    public const string Web = "\uE774";
    public const string Calculator = "\uE8EF";
    public const string Bell = "\uEA8F";
    public const string Close = "\uE711";
    public const string Pin = "\uE718";
    public const string Unpin = "\uE77A";
    public const string Clipboard = "\uF0E3";
    public const string Focus = "\uE8F8";
    public const string Tray = "\uE70E";
    public const string Power = "\uE7E8";
    public const string More = "\uE712";
    public const string Undo = "\uE7A7";
    public const string Pen = "\uE70F";
    public const string Timer = "\uE916";
    public const string Document = "\uE8A5";
    public const string Folder = "\uE8B7";
    public const string Microphone = "\uE720";
    public const string MicrophoneOff = "\uF781";
    public const string Video = "\uE714";
    public const string Download = "\uE896";
    public const string Keyboard = "\uE765";
    public const string Mouse = "\uE962";
    public const string Gamepad = "\uE7FC";
    public const string Pipette = "\uEF3C";
    public const string Stop = "\uE71A";
    public const string Stopwatch = "\uE121";
    public const string Warning = "\uE7BA";
    public const string Command = "\uE945";

    /// <summary>Снежинки в шрифте нет: её рисует <see cref="Canvas"/>.</summary>
    public const string Snowflake = "❄";
    public const string Calendar = "\uE787";
    public const string Note = "\uE70B";
    public const string Record = "\uE7C8";
    public const string Layout = "\uE8A9";
    public const string Add = "\uE710";
    public const string Computer = "\uE977";
}
