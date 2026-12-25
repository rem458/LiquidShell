using System.Text.Json;
using System.Text.Json.Serialization;
using LiquidShell.Core.Localization;
using LiquidShell.Core.Safety;

namespace LiquidShell.Core.Settings;

/// <summary>Настройки программы, которые хранятся между запусками.</summary>
public sealed record AppSettings
{
    /// <summary>Язык надписей.</summary>
    public AppLanguage Language { get; init; } = AppLanguage.Auto;

    /// <summary>Светлые или тёмные панели.</summary>
    public AppearanceMode Appearance { get; init; } = AppearanceMode.Auto;

    /// <summary>Непрозрачность панелей: плотность заливки цветом темы поверх стекла.</summary>
    public float GlassTint { get; init; } = 0.5f;

    /// <summary>Стекло строки меню.</summary>
    public GlassPreset TopBar { get; init; } = GlassPresets.MenuBar;

    /// <summary>Стекло Dock.</summary>
    public GlassPreset Dock { get; init; } = GlassPresets.DockPlate;

    /// <summary>Стекло Пункта управления, меню и поиска.</summary>
    public GlassPreset ControlCenter { get; init; } = GlassPresets.Sheet;

    /// <summary>Поведение строки меню, Dock и клавиш.</summary>
    public ShellSettings Shell { get; init; } = new();

    /// <summary>Оформление окон других программ.</summary>
    public WindowStyleSettings Windows { get; init; } = new();

    /// <summary>
    /// Стекло преломляет окна и рабочий стол под панелью. Если выключить,
    /// оно показывает неподвижные обои.
    /// </summary>
    public bool LiveGlass { get; init; } = true;

    /// <summary>Приводит значения из файла к допустимым.</summary>
    public AppSettings Normalized() => this with
    {
        Language = Enum.IsDefined(Language) ? Language : AppLanguage.Auto,
        Appearance = Enum.IsDefined(Appearance) ? Appearance : AppearanceMode.Auto,
        GlassTint = float.IsFinite(GlassTint) ? Math.Clamp(GlassTint, 0f, 1f) : 0.5f,
        TopBar = (TopBar ?? GlassPresets.MenuBar).Clamped(),
        Dock = (Dock ?? GlassPresets.DockPlate).Clamped(),
        ControlCenter = (ControlCenter ?? GlassPresets.Sheet).Clamped(),
        Shell = (Shell ?? new ShellSettings()).Normalized(),
        Windows = (Windows ?? new WindowStyleSettings()).Normalized(),
    };
}

/// <summary>Читает и сохраняет настройки в формате JSON.</summary>
public sealed class SettingsStore(string path)
{
    internal static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>
    /// Загружает настройки. Повреждённый файл не удаляется, а откладывается
    /// рядом с расширением .bad, чтобы его можно было восстановить.
    /// </summary>
    public AppSettings Load()
    {
        if (!File.Exists(path))
        {
            return new AppSettings();
        }

        try
        {
            var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Options);
            return (loaded ?? new AppSettings()).Normalized();
        }
        catch (JsonException)
        {
            File.Copy(path, path + ".bad", overwrite: true);
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings) =>
        AtomicFile.WriteAllText(path, JsonSerializer.Serialize(settings, Options));
}
