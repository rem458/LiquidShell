using System.IO;

namespace LiquidShell.App;

/// <summary>Расположение файлов программы.</summary>
internal static class AppPaths
{
    /// <summary>Переменная среды, которая переносит данные в другую папку (нужна тестам).</summary>
    public const string OverrideVariable = "LIQUIDSHELL_DATA";

    public static string Data { get; } =
        Environment.GetEnvironmentVariable(OverrideVariable) is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiquidShell");

    /// <summary>Данные лежат на обычном месте: это запуск пользователя, а не проверка.</summary>
    public static bool IsDefault { get; } = string.IsNullOrEmpty(Environment.GetEnvironmentVariable(OverrideVariable));

    /// <summary>
    /// Имя, по которому программа узнаёт о другой своей копии. У копии с собственной
    /// папкой данных оно своё, поэтому проверки не мешают обычному запуску.
    /// </summary>
    public static string InstanceName { get; } =
        Environment.GetEnvironmentVariable(OverrideVariable) is { Length: > 0 } custom
            ? @"Local\LiquidShell.Main." + Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(Path.GetFileName(custom)))
            : @"Local\LiquidShell.Main";

    public static string Journal => Path.Combine(Data, "journal.json");

    public static string Settings => Path.Combine(Data, "settings.json");

    /// <summary>Итог проверки после обновления Windows.</summary>
    public static string Health => Path.Combine(Data, "health.json");

    /// <summary>Когда расписание в последний раз меняло тему.</summary>
    public static string ThemeTime => Path.Combine(Data, "theme-time.txt");

    /// <summary>Нарисованные программой курсоры.</summary>
    public static string Cursors => Path.Combine(Data, "cursors");

    /// <summary>Тексты уже звучавших песен.</summary>
    public static string Lyrics => Path.Combine(Data, "lyrics");

    /// <summary>Скачанное обновление.</summary>
    public static string Update => Path.Combine(Data, "update");

    /// <summary>Дела и события.</summary>
    public static string Agenda => Path.Combine(Data, "agenda.json");

    /// <summary>Быстрые заметки.</summary>
    public static string Notes => Path.Combine(Data, "notes.json");

    /// <summary>Наборы окон.</summary>
    public static string WindowSets => Path.Combine(Data, "window-sets.json");

    /// <summary>Нарисованные программой обои для частей суток.</summary>
    public static string Wallpapers => Path.Combine(Data, "wallpapers");

    /// <summary>Когда программу перезапускали после сбоев.</summary>
    public static string Restarts => Path.Combine(Data, "restarts.txt");

    /// <summary>Места значков рабочего стола.</summary>
    public static string Icons => Path.Combine(Data, "icons.json");

    public static string Log => Path.Combine(Data, "log.txt");
}

/// <summary>Общий текстовый журнал событий основного процесса и сторожа.</summary>
internal static class Log
{
    private const long MaxSize = 1024 * 1024;

    public static void Write(string text)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Data);
            var mode = File.Exists(AppPaths.Log) && new FileInfo(AppPaths.Log).Length > MaxSize
                ? FileMode.Create
                : FileMode.Append;
            using var stream = new FileStream(AppPaths.Log, mode, FileAccess.Write, FileShare.ReadWrite);
            using var writer = new StreamWriter(stream);
            writer.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{Environment.ProcessId}] {text}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Невозможность записать событие не должна мешать откату
        }
    }
}
