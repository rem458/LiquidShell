namespace LiquidShell.Core.Settings;

/// <summary>Когда показывать новогоднее оформление.</summary>
public enum HolidayMode
{
    /// <summary>Само с 25 декабря по 8 января.</summary>
    Auto,
    On,
    Off,
}

/// <summary>Праздник, звуки, запись экрана, заметки и мелочи, которые оживляют рабочий стол.</summary>
public sealed record LivelySettings
{
    public HolidayMode Holiday { get; init; }

    /// <summary>Снег на рабочем столе, под окнами.</summary>
    public bool Snow { get; init; } = true;

    /// <summary>Гирлянда на Dock.</summary>
    public bool Garland { get; init; } = true;

    /// <summary>Вечером 31 декабря остров считает время до полуночи, а в полночь показывает салют.</summary>
    public bool NewYear { get; init; } = true;

    /// <summary>Своё событие, до которого остров считает дни.</summary>
    public string EventName { get; init; } = "";

    public DateOnly? EventDate { get; init; }

    /// <summary>У строки меню нет подложки: только текст и значки поверх обоев.</summary>
    public bool ClearMenuBar { get; init; } = true;

    /// <summary>Тихие звуки снимка экрана, записи и корзины.</summary>
    public bool Sounds { get; init; } = true;

    /// <summary>Щелчок при нажатии клавиш громкости.</summary>
    public bool VolumeSound { get; init; } = true;

    /// <summary>Значок в Dock подпрыгивает, когда программа зовёт пользователя.</summary>
    public bool DockAttention { get; init; } = true;

    /// <summary>Обои меняются от утра к ночи.</summary>
    public bool WallpaperByTime { get; init; }

    /// <summary>Свои картинки для четырёх частей суток; пустая строка — нарисованная программой.</summary>
    public string MorningWallpaper { get; init; } = "";

    public string DayWallpaper { get; init; } = "";

    public string EveningWallpaper { get; init; } = "";

    public string NightWallpaper { get; init; } = "";

    /// <summary>Через сколько минут без дела появляется заставка с часами; 0 — не появляется.</summary>
    public int ClockScreenMinutes { get; init; } = 10;

    /// <summary>Win+Shift+R начинает и заканчивает запись экрана.</summary>
    public bool RecordKey { get; init; } = true;

    /// <summary>Записывать звук компьютера.</summary>
    public bool RecordSound { get; init; } = true;

    /// <summary>Win+Shift+N открывает заметки.</summary>
    public bool NotesKey { get; init; } = true;

    public LivelySettings Normalized() => this with
    {
        Holiday = Enum.IsDefined(Holiday) ? Holiday : HolidayMode.Auto,
        EventName = (EventName ?? "").Trim() is var name && name.Length > 60 ? name[..60] : name,
        ClockScreenMinutes = Math.Clamp(ClockScreenMinutes, 0, 240),
        MorningWallpaper = MorningWallpaper ?? "",
        DayWallpaper = DayWallpaper ?? "",
        EveningWallpaper = EveningWallpaper ?? "",
        NightWallpaper = NightWallpaper ?? "",
    };
}
