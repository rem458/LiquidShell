namespace LiquidShell.Core.Settings;

/// <summary>У какого края экрана стоит Dock.</summary>
public enum DockSide
{
    Bottom,
    Left,
    Right,
}

/// <summary>Как выглядят значки программ.</summary>
public enum IconStyle
{
    /// <summary>Обычные цвета.</summary>
    Color,

    /// <summary>Тёмные плитки.</summary>
    Dark,

    /// <summary>Прозрачные плитки с одноцветным рисунком.</summary>
    Clear,

    /// <summary>Всё в цвете выделения.</summary>
    Tinted,
}

/// <summary>Шрифт панелей и окон программы.</summary>
public enum PanelFont
{
    /// <summary>Похож на шрифт macOS, лежит внутри программы.</summary>
    Inter,

    /// <summary>Segoe UI.</summary>
    Windows,
}

/// <summary>Место и содержимое Dock, внешний вид значков и панелей.</summary>
public sealed record LookSettings
{
    public DockSide DockSide { get; init; }

    /// <summary>Свёрнутые окна стоят в Dock отдельными картинками.</summary>
    public bool DockWindows { get; init; } = true;

    /// <summary>В меню программы в Dock есть файлы, которые она недавно открывала.</summary>
    public bool DockRecents { get; init; } = true;

    /// <summary>Возвращать значки рабочего стола на места, когда их переставит Windows.</summary>
    public bool KeepIcons { get; init; } = true;

    public PanelFont Font { get; init; }

    public IconStyle IconStyle { get; init; }

    /// <summary>У программ Windows свои значки, нарисованные в одном стиле.</summary>
    public bool SystemIcons { get; init; } = true;

    /// <summary>Порядок плиток Пункта управления, пусто — обычный. Читается через <see cref="Settings.ControlTiles"/>.</summary>
    public string ControlTiles { get; init; } = "";

    public LookSettings Normalized() => this with
    {
        DockSide = Enum.IsDefined(DockSide) ? DockSide : DockSide.Bottom, ControlTiles = ControlTiles ?? "",
        Font = Enum.IsDefined(Font) ? Font : PanelFont.Inter,
        IconStyle = Enum.IsDefined(IconStyle) ? IconStyle : IconStyle.Color,
    };
}
