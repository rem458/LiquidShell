namespace LiquidShell.Core.Settings;

/// <summary>Что показывает остров в центре строки меню. Каждая часть отключается отдельно.</summary>
public sealed record IslandSettings
{
    /// <summary>Показывать остров. Без него песня и таймер стоят в строке меню.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Чёрная капсула вместо стеклянной.</summary>
    public bool Black { get; init; }

    public bool Music { get; init; } = true;

    /// <summary>Полоски двигаются под звук проигрывателя, а не сами по себе.</summary>
    public bool Beat { get; init; } = true;

    /// <summary>Искать текст песни в интернете: туда уходят название, исполнитель, альбом и длина.</summary>
    public bool Lyrics { get; init; } = true;

    public bool Timer { get; init; } = true;

    /// <summary>Раскладка и Caps Lock в момент переключения.</summary>
    public bool Layout { get; init; } = true;

    /// <summary>Громкость в острове, а не в отдельной плашке внизу.</summary>
    public bool Volume { get; init; } = true;

    /// <summary>Какая программа слушает микрофон или смотрит в камеру.</summary>
    public bool Privacy { get; init; } = true;

    public bool Downloads { get; init; } = true;

    public bool Shelf { get; init; } = true;

    public bool Weather { get; init; } = true;

    /// <summary>«Скопировано».</summary>
    public bool Copied { get; init; } = true;

    /// <summary>Код входа из уведомления с кнопкой «Скопировать».</summary>
    public bool Codes { get; init; } = true;

    /// <summary>Напоминания о делах и событиях.</summary>
    public bool Agenda { get; init; } = true;

    /// <summary>Подключённые и садящиеся устройства.</summary>
    public bool Devices { get; init; } = true;

    /// <summary>Уведомления без кнопок. По умолчанию выключено: они и так видны справа.</summary>
    public bool Notifications { get; init; }
}