namespace LiquidShell.Core.Settings;

/// <summary>Готовый вид всей программы.</summary>
public enum AppStyle
{
    Regular,
    Clear,
    Frosted,
    Black,
    Wallpaper,
}

/// <summary>Готовые стили: меняют стекло и цвета, а всё остальное оставляют как есть.</summary>
public static class AppStyles
{
    public static AppSettings Apply(AppSettings settings, AppStyle style)
    {
        var shell = settings.Shell;
        var (isBlack, wasBlack) = (style == AppStyle.Black, Find(settings) == AppStyle.Black);
        return settings with
        {
            // Тему трогает только чёрный стиль, и только он её возвращает
            Appearance = isBlack ? AppearanceMode.Dark : wasBlack ? AppearanceMode.Auto : settings.Appearance,
            GlassTint = style switch { AppStyle.Clear => 0.14f, AppStyle.Frosted => 0.74f, AppStyle.Black => 0.9f, AppStyle.Wallpaper => 0.6f, _ => 0.5f },
            TopBar = Glass(GlassPresets.MenuBar, style),
            Dock = Glass(GlassPresets.DockPlate, style),
            ControlCenter = Glass(GlassPresets.Sheet, style),
            Shell = shell with
            {
                WallpaperTint = !isBlack,
                WallpaperDepth = style == AppStyle.Wallpaper ? 1f : 0f,
                Island = shell.Island with { Black = isBlack || (!wasBlack && shell.Island.Black) },
            },
        };
    }

    /// <summary>Какой стиль сейчас действует; null, если что-то настроено иначе.</summary>
    public static AppStyle? Find(AppSettings settings)
    {
        foreach (var style in Enum.GetValues<AppStyle>())
        {
            var isBlack = style == AppStyle.Black;
            if (settings.TopBar == Glass(GlassPresets.MenuBar, style) && settings.Dock == Glass(GlassPresets.DockPlate, style)
                && settings.ControlCenter == Glass(GlassPresets.Sheet, style) && settings.Shell.WallpaperTint == !isBlack
                && settings.Shell.WallpaperDepth == (style == AppStyle.Wallpaper ? 1f : 0f)
                && (!isBlack || settings.Appearance == AppearanceMode.Dark))
            {
                return style;
            }
        }

        return null;
    }

    private static GlassPreset Glass(GlassPreset glass, AppStyle style)
    {
        var isBar = glass.Refraction == 0f; // строка меню тянется от края до края: кромки и бликов у неё нет
        return style switch
        {
            AppStyle.Clear => glass with
            {
                Blur = glass.Blur * 0.3f, Refraction = isBar ? 0f : 1.1f, ChromaticAberration = isBar ? 0f : 0.08f,
                EdgeHighlight = isBar ? 0f : 0.3f, Specular = isBar ? 0f : 0.3f, Saturation = 0.3f,
            },
            AppStyle.Frosted => glass with
            {
                Blur = Math.Min(3f, glass.Blur * 1.8f), Refraction = isBar ? 0f : 0.2f, ChromaticAberration = 0f,
                EdgeHighlight = isBar ? 0f : 0.08f, Specular = 0f, Saturation = 0.1f,
            },
            AppStyle.Black => glass with
            {
                Refraction = isBar ? 0f : 0.3f, ChromaticAberration = 0f, EdgeHighlight = isBar ? 0f : 0.1f, Specular = 0f,
                Saturation = -0.4f, Brightness = -0.35f,
            },
            AppStyle.Wallpaper => glass with { Saturation = 0.6f },
            _ => glass,
        };
    }
}
