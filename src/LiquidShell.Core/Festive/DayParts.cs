using LiquidShell.Core.Settings;

namespace LiquidShell.Core.Festive;

public enum DayPart
{
    Night,
    Morning,
    Day,
    Evening,
}

/// <summary>Части суток, по которым меняются обои.</summary>
public static class DayParts
{
    /// <summary>Утро с 6, день с 11, вечер с 17, ночь с 22 часов.</summary>
    public static DayPart At(DateTime now) => now.Hour switch
    {
        >= 6 and < 11 => DayPart.Morning,
        >= 11 and < 17 => DayPart.Day,
        >= 17 and < 22 => DayPart.Evening,
        _ => DayPart.Night,
    };

    /// <summary>Своя картинка для этой части суток; пустая строка — нарисованная программой.</summary>
    public static string PictureOf(LivelySettings settings, DayPart part) => part switch
    {
        DayPart.Morning => settings.MorningWallpaper,
        DayPart.Day => settings.DayWallpaper,
        DayPart.Evening => settings.EveningWallpaper,
        _ => settings.NightWallpaper,
    };

    public static LivelySettings WithPicture(LivelySettings settings, DayPart part, string path) => part switch
    {
        DayPart.Morning => settings with { MorningWallpaper = path },
        DayPart.Day => settings with { DayWallpaper = path },
        DayPart.Evening => settings with { EveningWallpaper = path },
        _ => settings with { NightWallpaper = path },
    };
}
