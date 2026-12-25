namespace LiquidShell.Core.Settings;

/// <summary>Форма поверхности стекла.</summary>
public enum BevelMode
{
    /// <summary>Двояковыпуклая «пилюля»: свет преломляется на входе и на выходе.</summary>
    Pill = 0,

    /// <summary>Купол с плоским дном: равномерно увеличивает то, что под ним.</summary>
    Dome = 1,
}

/// <summary>
/// Параметры стекла. Названия и значения по умолчанию соответствуют GlassConfig
/// из исходной библиотеки LiquidGlass; все размеры заданы в логических пикселях
/// (96 точек на дюйм) и переводятся в физические при отрисовке.
/// </summary>
public sealed record GlassPreset
{
    /// <summary>Сила размытия: 0 — нет, 1 — максимум исходной библиотеки (сигма около 10 px).</summary>
    public float Blur { get; init; }

    /// <summary>Насколько сильно стекло искривляет фон.</summary>
    public float Refraction { get; init; } = 0.69f;

    /// <summary>Цветная кайма по краям (хроматическая аберрация).</summary>
    public float ChromaticAberration { get; init; } = 0.05f;

    /// <summary>Яркость обводки и внутреннего свечения.</summary>
    public float EdgeHighlight { get; init; } = 0.05f;

    /// <summary>Сила бликов от источников света.</summary>
    public float Specular { get; init; }

    /// <summary>Отражение на крутых участках фаски.</summary>
    public float Fresnel { get; init; } = 1f;

    /// <summary>Микронеровности поверхности.</summary>
    public float Distortion { get; init; }

    /// <summary>Радиус скругления.</summary>
    public float CornerRadius { get; init; } = 65f;

    /// <summary>Плавность скругления: 0 — дуга окружности, 1 — непрерывный угол, как в macOS.</summary>
    public float CornerSmoothing { get; init; } = 1f;

    /// <summary>Глубина фаски.</summary>
    public float BevelDepth { get; init; } = 40f;

    /// <summary>Непрозрачность панели.</summary>
    public float Opacity { get; init; } = 1f;

    /// <summary>Насыщенность: −1 — оттенки серого, 0 — без изменений, 1 — ярче.</summary>
    public float Saturation { get; init; }

    /// <summary>Холодный оттенок стекла.</summary>
    public float Tint { get; init; }

    /// <summary>Яркость, от −0,5 до 0,5.</summary>
    public float Brightness { get; init; }

    /// <summary>Непрозрачность тени.</summary>
    public float ShadowOpacity { get; init; } = 0.3f;

    /// <summary>Размер тени.</summary>
    public float ShadowSpread { get; init; } = 10f;

    /// <summary>Смещение тени вниз.</summary>
    public float ShadowOffsetY { get; init; } = 1f;

    /// <summary>Форма поверхности.</summary>
    public BevelMode Bevel { get; init; } = BevelMode.Pill;

    /// <summary>
    /// Возвращает копию, в которой каждое значение лежит в допустимых пределах.
    /// Нужна для файла настроек: его могли исправить вручную.
    /// </summary>
    public GlassPreset Clamped() => this with
    {
        Blur = Limit(Blur, 0f, 3f, 0f),
        Refraction = Limit(Refraction, 0f, 2f, 0.69f),
        ChromaticAberration = Limit(ChromaticAberration, 0f, 0.5f, 0.05f),
        EdgeHighlight = Limit(EdgeHighlight, 0f, 1f, 0.05f),
        Specular = Limit(Specular, 0f, 1f, 0f),
        Fresnel = Limit(Fresnel, 0f, 2f, 1f),
        Distortion = Limit(Distortion, 0f, 1f, 0f),
        CornerRadius = Limit(CornerRadius, 0f, 200f, 65f),
        CornerSmoothing = Limit(CornerSmoothing, 0f, 1f, 1f),
        BevelDepth = Limit(BevelDepth, 1f, 200f, 40f),
        Opacity = Limit(Opacity, 0f, 1f, 1f),
        Saturation = Limit(Saturation, -1f, 1f, 0f),
        Tint = Limit(Tint, 0f, 1f, 0f),
        Brightness = Limit(Brightness, -0.5f, 0.5f, 0f),
        ShadowOpacity = Limit(ShadowOpacity, 0f, 1f, 0.3f),
        ShadowSpread = Limit(ShadowSpread, 0f, 80f, 10f),
        ShadowOffsetY = Limit(ShadowOffsetY, -40f, 40f, 1f),
        Bevel = Enum.IsDefined(Bevel) ? Bevel : BevelMode.Pill,
    };

    private static float Limit(float value, float min, float max, float fallback) =>
        float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}

/// <summary>Готовые наборы, перенесённые из демонстрационной страницы LiquidGlass.</summary>
public static class GlassPresets
{
    /// <summary>Чистое стекло без размытия («Regular Glass»).</summary>
    public static GlassPreset Regular { get; } = new() { CornerRadius = 40f };

    /// <summary>Матовое стекло («Frosted Glass») — основа для Dock.</summary>
    public static GlassPreset Frosted { get; } = new()
    {
        CornerRadius = 40f, Blur = 0.5f, EdgeHighlight = 0.2f, Specular = 0.25f, ShadowSpread = 16f,
    };

    /// <summary>Тёмное стекло («Dark Glass») — основа для Пункта управления.</summary>
    public static GlassPreset Dark { get; } = new()
    {
        CornerRadius = 40f, Blur = 0.4f, Brightness = -0.3f, EdgeHighlight = 0.2f, Specular = 0.25f, ShadowSpread = 16f,
    };

    /// <summary>Панель управления видео из демо — основа для Top Bar.</summary>
    public static GlassPreset Bar { get; } = new()
    {
        CornerRadius = 20f, BevelDepth = 20f, Blur = 0.4f, Brightness = -0.1f, EdgeHighlight = 0.15f,
    };

    /// <summary>Строка меню: ровное матовое стекло от края до края.</summary>
    public static GlassPreset MenuBar { get; } = new()
    {
        CornerRadius = 0f, BevelDepth = 1f, Blur = 1.4f, Refraction = 0f, ChromaticAberration = 0f, EdgeHighlight = 0f,
        Fresnel = 0f, Saturation = 0.2f, ShadowOpacity = 0f, ShadowSpread = 0f,
    };

    /// <summary>Подложка Dock.</summary>
    public static GlassPreset DockPlate { get; } = new()
    {
        CornerRadius = 22f, BevelDepth = 14f, Blur = 0.9f, Refraction = 0.6f, ChromaticAberration = 0.03f,
        EdgeHighlight = 0.16f, Specular = 0.12f, Saturation = 0.2f, ShadowOpacity = 0.22f, ShadowSpread = 18f, ShadowOffsetY = 4f,
    };

    /// <summary>Пункт управления, меню, поиск.</summary>
    public static GlassPreset Sheet { get; } = new()
    {
        CornerRadius = 24f, BevelDepth = 14f, Blur = 1.6f, Refraction = 0.6f, ChromaticAberration = 0.03f,
        EdgeHighlight = 0.14f, Specular = 0.1f, Saturation = 0.25f, ShadowOpacity = 0.28f, ShadowSpread = 26f, ShadowOffsetY = 8f,
    };

    /// <summary>Лупа-купол — основа для бегунков ползунков.</summary>
    public static GlassPreset Lens { get; } = new()
    {
        CornerRadius = 90f, BevelDepth = 90f, CornerSmoothing = 0f, Bevel = BevelMode.Dome,
        Refraction = 1.2f, EdgeHighlight = 0.15f, ShadowOpacity = 0.2f,
    };
}
