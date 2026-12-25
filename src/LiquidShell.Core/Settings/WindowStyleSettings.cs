namespace LiquidShell.Core.Settings;

/// <summary>Как понимать списки программ.</summary>
public enum ProcessListMode
{
    /// <summary>Чёрный список: оформлять всё, кроме перечисленного.</summary>
    Exclude,

    /// <summary>Белый список: оформлять только перечисленное.</summary>
    Include,
}

/// <summary>Оформление окон других программ.</summary>
public sealed record WindowStyleSettings
{
    public bool Enabled { get; init; } = true;

    public ProcessListMode Mode { get; init; } = ProcessListMode.Exclude;

    /// <summary>Чёрный список. Допускаются имена с .exe и без, а также знак *.</summary>
    public IReadOnlyList<string> Excluded { get; init; } = [];

    /// <summary>Белый список, действует в режиме <see cref="ProcessListMode.Include"/>.</summary>
    public IReadOnlyList<string> Included { get; init; } = [];

    /// <summary>Стеклянный заголовок у программ с системной рамкой.</summary>
    public bool GlassTitleBar { get; init; } = true;

    /// <summary>Широкая мягкая тень под активным окном.</summary>
    public bool ActiveShadow { get; init; } = true;

    /// <summary>Приводит значения из файла к допустимым.</summary>
    public WindowStyleSettings Normalized() => this with
    {
        Mode = Enum.IsDefined(Mode) ? Mode : ProcessListMode.Exclude,
        Excluded = Clean(Excluded),
        Included = Clean(Included),
    };

    // Списки сравниваются по содержимому, а не по ссылке
    public bool Equals(WindowStyleSettings? other) =>
        other is not null
        && Enabled == other.Enabled
        && Mode == other.Mode
        && GlassTitleBar == other.GlassTitleBar
        && ActiveShadow == other.ActiveShadow
        && Excluded.SequenceEqual(other.Excluded)
        && Included.SequenceEqual(other.Included);

    public override int GetHashCode() =>
        HashCode.Combine(Enabled, Mode, GlassTitleBar, ActiveShadow, Excluded.Count, Included.Count);

    private static string[] Clean(IReadOnlyList<string>? names) =>
        [.. (names ?? []).Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim())];
}
