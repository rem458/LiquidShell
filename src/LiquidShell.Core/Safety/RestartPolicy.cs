using System.Globalization;

namespace LiquidShell.Core.Safety;

/// <summary>Решает, нужно ли запустить программу снова после её завершения, и помнит прошлые запуски, чтобы не ходить по кругу.</summary>
/// <param name="path">Файл со временем прошлых перезапусков.</param>
public sealed class RestartPolicy(string path)
{
    /// <summary>Код, с которым программа завершается сама, если её поток остановила ошибка.</summary>
    public const int FailedCode = 70;

    /// <summary>Код, с которым программа просит запустить себя снова: сменился язык.</summary>
    public const int AgainCode = 71;

    private const int Limit = 3;

    /// <summary>Упавшая сразу после запуска программа упадёт и снова.</summary>
    private static readonly TimeSpan Shortest = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan Window = TimeSpan.FromHours(1);

    /// <summary>
    /// Сбой ли это. Windows отдаёт сбою коды от 0xC0000000. Закрытие через Диспетчер задач (1), принудительное
    /// завершение (−1) и Ctrl+C сбоем не считаются: так хотел пользователь.
    /// </summary>
    public static bool IsCrash(int exitCode)
    {
        const uint cancelled = 0xC000013A;
        const uint failFast = 0x80131623;
        var code = unchecked((uint)exitCode);
        return exitCode == FailedCode || code == failFast || (code >= 0xC0000000 && exitCode != -1 && code != cancelled);
    }

    /// <summary>Решает и, если перезапуск нужен, запоминает его.</summary>
    public bool Allow(int exitCode, TimeSpan worked, DateTime now)
    {
        if (!IsCrash(exitCode) || worked < Shortest)
        {
            return false;
        }

        var recent = Read().Where(time => time <= now && now - time < Window).ToList();
        if (recent.Count >= Limit)
        {
            return false;
        }

        AtomicFile.WriteAllText(path, string.Join('\n', recent.Append(now).Select(time => time.Ticks.ToString(CultureInfo.InvariantCulture))));
        return true;
    }

    private IEnumerable<DateTime> Read()
    {
        try
        {
            return [.. File.ReadAllLines(path)
                .Select(line => long.TryParse(line, CultureInfo.InvariantCulture, out var ticks) && ticks > 0 && ticks < DateTime.MaxValue.Ticks ? new DateTime(ticks) : default)
                .Where(time => time != default)];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
