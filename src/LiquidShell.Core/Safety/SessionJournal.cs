using System.Text.Json;

namespace LiquidShell.Core.Safety;

/// <summary>Чужое окно, оформление которого изменила программа.</summary>
/// <param name="Handle">Дескриптор окна.</param>
/// <param name="ProcessId">
/// Процесс-владелец. Windows повторно использует дескрипторы, поэтому перед
/// откатом проверяется, что окно по-прежнему принадлежит тому же процессу.
/// </param>
/// <param name="Corner">Скругление, которое было у окна до нас. Программы нередко задают своё.</param>
/// <param name="Backdrop">Фон заголовка, который был у окна до нас.</param>
public sealed record StyledWindow(long Handle, int ProcessId, int Corner = 0, int Backdrop = 0);

/// <summary>Состояние панели задач до того, как программа её скрыла.</summary>
/// <param name="AutoHide">Было ли включено автоматическое скрытие.</param>
public sealed record TaskbarBackup(bool AutoHide);

/// <summary>Обои одного монитора.</summary>
public sealed record MonitorWallpaper(string Monitor, string Path);

/// <summary>Обои до того, как программа начала менять их по времени суток.</summary>
/// <param name="Current">Картинка, которую поставила программа: другую вернёт или выберет сам пользователь.</param>
public sealed record WallpaperBackup(IReadOnlyList<MonitorWallpaper> Original, string Current);

/// <summary>Всё, что нужно вернуть в исходное состояние.</summary>
public sealed record JournalState
{
    public TaskbarBackup? Taskbar { get; init; }

    public IReadOnlyList<StyledWindow> Windows { get; init; } = [];

    /// <summary>
    /// Программа запускается вместе с Windows. Тогда при выходе из системы панель задач
    /// остаётся в скрывающемся режиме и не мелькает при следующем входе.
    /// </summary>
    public bool StartsWithWindows { get; init; }

    /// <summary>Программа отключила раскладку Windows при перетаскивании окон.</summary>
    public bool SnapReplaced { get; init; }

    /// <summary>Программа заменила курсоры мыши.</summary>
    public bool CursorsReplaced { get; init; }

    /// <summary>Программа включила «Не беспокоить».</summary>
    public bool QuietStarted { get; init; }

    /// <summary>Программа сделала невидимым окно стандартных уведомлений.</summary>
    public bool ToastsHidden { get; init; }

    /// <summary>Микрофоны, которые выключила программа.</summary>
    public IReadOnlyList<string> MutedMicrophones { get; init; } = [];

    /// <summary>Прежние обои или null, если программа их не меняла.</summary>
    public WallpaperBackup? Wallpaper { get; init; }

    /// <summary>
    /// Журнал был, но прочитать его не удалось. Откат в этом случае возвращает
    /// панель задач и сбрасывает оформление всех окон.
    /// </summary>
    public bool Damaged { get; init; }

    public bool IsEmpty => Taskbar is null && Windows.Count == 0 && !SnapReplaced && !CursorsReplaced && !QuietStarted && !ToastsHidden && MutedMicrophones is not { Count: > 0 } && Wallpaper is null && !Damaged;
}

/// <summary>
/// Журнал изменений системы. Запись попадает на диск раньше, чем выполняется само
/// изменение, поэтому откат возможен даже после аварийного завершения.
/// </summary>
public sealed class SessionJournal(string path)
{
    private readonly Lock _gate = new();
    private JournalState _state = new();

    /// <summary>Читает журнал с диска.</summary>
    public static JournalState Read(string path)
    {
        try
        {
            var state = JsonSerializer.Deserialize<JournalState>(File.ReadAllText(path));
            return state is { Windows: not null } ? state : new JournalState { Damaged = true };
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return new JournalState();
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            return new JournalState { Damaged = true };
        }
    }

    /// <summary>Продолжает журнал прошлого сеанса: прежнее состояние панели задач известно только ему.</summary>
    public static SessionJournal Resume(string path) => new(path) { _state = Read(path) };

    /// <summary>Запоминает, включён ли запуск вместе с Windows.</summary>
    public void RecordAutostart(bool enabled) =>
        Update(state => state.StartsWithWindows == enabled ? state : state with { StartsWithWindows = enabled });

    /// <summary>Вызывается до скрытия панели задач. Повторный вызов сохраняет первое состояние.</summary>
    public void RecordTaskbar(TaskbarBackup backup) =>
        Update(state => state.Taskbar is null ? state with { Taskbar = backup } : state);

    /// <summary>Записанное состояние панели задач или null, если программа её не меняла.</summary>
    public TaskbarBackup? Taskbar
    {
        get
        {
            lock (_gate)
            {
                return _state.Taskbar;
            }
        }
    }

    /// <summary>Вызывается, когда панель задач возвращена.</summary>
    public void ForgetTaskbar() => Update(state => state.Taskbar is null ? state : state with { Taskbar = null });

    /// <summary>Вызывается до отключения раскладки Windows.</summary>
    public void RecordSnap() => Update(state => state.SnapReplaced ? state : state with { SnapReplaced = true });

    /// <summary>Отключала ли раскладку Windows программа.</summary>
    public bool SnapReplaced
    {
        get
        {
            lock (_gate)
            {
                return _state.SnapReplaced;
            }
        }
    }

    public void ForgetSnap() => Update(state => state.SnapReplaced ? state with { SnapReplaced = false } : state);

    /// <summary>Вызывается до замены курсоров.</summary>
    public void RecordCursors() => Update(state => state.CursorsReplaced ? state : state with { CursorsReplaced = true });

    public bool CursorsReplaced
    {
        get
        {
            lock (_gate)
            {
                return _state.CursorsReplaced;
            }
        }
    }

    public void ForgetCursors() => Update(state => state.CursorsReplaced ? state with { CursorsReplaced = false } : state);

    /// <summary>Вызывается до включения «Не беспокоить».</summary>
    public void RecordQuiet() => Update(state => state.QuietStarted ? state : state with { QuietStarted = true });

    public bool QuietStarted
    {
        get
        {
            lock (_gate)
            {
                return _state.QuietStarted;
            }
        }
    }

    /// <summary>Вызывается до того, как окно стандартных уведомлений станет невидимым.</summary>
    public void RecordToasts() => Update(state => state.ToastsHidden ? state : state with { ToastsHidden = true });

    public void ForgetToasts() => Update(state => state.ToastsHidden ? state with { ToastsHidden = false } : state);

    /// <summary>Вызывается до смены обоев.</summary>
    public void RecordWallpaper(WallpaperBackup backup) => Update(state => state with { Wallpaper = backup });

    public WallpaperBackup? Wallpaper
    {
        get
        {
            lock (_gate)
            {
                return _state.Wallpaper;
            }
        }
    }

    public void ForgetWallpaper() => Update(state => state.Wallpaper is null ? state : state with { Wallpaper = null });

    /// <summary>Вызывается до выключения микрофонов.</summary>
    public void RecordMicrophones(IReadOnlyList<string> ids) => Update(state => state with { MutedMicrophones = [.. (state.MutedMicrophones ?? []).Union(ids)] });

    public IReadOnlyList<string> MutedMicrophones
    {
        get
        {
            lock (_gate)
            {
                return _state.MutedMicrophones ?? [];
            }
        }
    }

    public void ForgetMicrophones() => Update(state => state.MutedMicrophones is { Count: > 0 } ? state with { MutedMicrophones = [] } : state);

    public void ForgetQuiet() => Update(state => state.QuietStarted ? state with { QuietStarted = false } : state);

    /// <summary>
    /// Вызывается до изменения оформления окна. Повторный вызов сохраняет первую запись:
    /// в ней исходный вид, а не наш.
    /// </summary>
    public void RecordWindow(StyledWindow window) =>
        Update(state => state.Windows.Any(known => known.Handle == window.Handle && known.ProcessId == window.ProcessId)
            ? state
            : state with { Windows = [.. state.Windows.Where(known => known.Handle != window.Handle), window] });

    /// <summary>Запись об окне или null, если программа его не меняла.</summary>
    public StyledWindow? FindWindow(long handle)
    {
        lock (_gate)
        {
            return _state.Windows.FirstOrDefault(window => window.Handle == handle);
        }
    }

    /// <summary>Вызывается, когда окно закрыто или его оформление возвращено.</summary>
    public void ForgetWindow(long handle) =>
        Update(state => state.Windows.Any(window => window.Handle == handle)
            ? state with { Windows = [.. state.Windows.Where(window => window.Handle != handle)] }
            : state);

    /// <summary>Очищает журнал после успешного отката.</summary>
    /// <param name="keep">То, что ещё предстоит вернуть.</param>
    public void Clear(JournalState? keep = null) => Update(_ => keep ?? new JournalState());

    private void Update(Func<JournalState, JournalState> change)
    {
        lock (_gate)
        {
            var next = change(_state);
            if (ReferenceEquals(next, _state))
            {
                return;
            }

            AtomicFile.WriteAllText(path, JsonSerializer.Serialize(next));
            _state = next;
        }
    }
}
