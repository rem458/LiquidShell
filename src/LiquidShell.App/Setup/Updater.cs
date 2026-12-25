using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using LiquidShell.App.Safety;
using LiquidShell.Core.Safety;
using LiquidShell.Core.Updates;
using LiquidShell.Native.Shell;

namespace LiquidShell.App.Setup;

internal enum UpdateStep
{
    /// <summary>Ещё не проверяли.</summary>
    Unknown,
    Checking,
    Latest,
    Available,
    Downloading,

    /// <summary>Установка запущена, программа сейчас закроется.</summary>
    Installing,
    Failed,
}

/// <summary>Состояние обновления целиком: меняется только заменой.</summary>
/// <param name="Progress">Скачанная доля от 0 до 1.</param>
internal sealed record UpdateState(UpdateStep Step, Release? Release = null, double Progress = 0, string Problem = "");

/// <summary>
/// Узнаёт о новых версиях на GitHub, скачивает и ставит их. Ставит только по просьбе пользователя и только файл,
/// у которого совпала контрольная сумма. Если новая версия не запустится, вернётся прежняя.
/// </summary>
/// <param name="repository">«владелец/проект»; пустая строка — обновлений нет.</param>
/// <param name="folder">Куда скачивать.</param>
internal sealed class Updater(string repository, string folder, Version current, HttpMessageHandler? handler = null)
{
    public const string Argument = "--update";

    /// <summary>По этому событию установщик узнаёт, что новая версия заработала.</summary>
    public const string StartedSignal = @"Local\LiquidShell.Updated";

    private readonly HttpClient _client = CreateClient(handler);
    private volatile UpdateState _state = new(UpdateStep.Unknown);

    /// <summary>Проект, из которого собрана программа. Записывается при сборке.</summary>
    public static string Repository { get; } = typeof(Updater).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(item => item.Key == "Repository")?.Value ?? "";

    public UpdateState State => _state;

    public bool IsEnabled => repository.Length > 0;

    /// <summary>«владелец/проект».</summary>
    public string Project => repository;

    public string Page => _state.Release?.Page is { Length: > 0 } page ? page : $"https://github.com/{repository}/releases";

    /// <summary>Файл новой версии.</summary>
    internal string File => Path.Combine(folder, Release.FileName);

    /// <summary>Версия, которая уже ставилась и не заработала.</summary>
    internal string BadVersionFile => Path.Combine(folder, "bad-version.txt");

    /// <summary>Меняется состояние. Вызывается в фоновом потоке.</summary>
    public event Action? Changed;

    /// <summary>Спрашивает GitHub о последней версии.</summary>
    /// <param name="byUser">Пользователь нажал кнопку: тогда предлагаем и версию, которая в прошлый раз не заработала.</param>
    public async Task CheckAsync(bool byUser)
    {
        if (!IsEnabled || _state.Step is UpdateStep.Checking or UpdateStep.Downloading or UpdateStep.Installing)
        {
            return;
        }

        var before = _state;
        Set(before with { Step = UpdateStep.Checking });
        try
        {
            using var answer = await _client.GetAsync(new Uri($"https://api.github.com/repos/{repository}/releases/latest")).ConfigureAwait(false);
            if (answer.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                Set(new UpdateState(UpdateStep.Latest)); // выпусков ещё не было
                return;
            }

            answer.EnsureSuccessStatusCode();
            var release = Release.Parse(await answer.Content.ReadAsStringAsync().ConfigureAwait(false));
            var isNew = release is not null && release.Version > current && (byUser || release.Version.ToString() != BadVersion());
            Set(isNew ? new UpdateState(UpdateStep.Available, release) : new UpdateState(UpdateStep.Latest));
        }
        catch (Exception error) when (IsExpected(error))
        {
            Log.Write($"Проверка обновлений: {error.Message}");
            Set(byUser ? new UpdateState(UpdateStep.Failed, Problem: Tr("Не удалось связаться с GitHub")) : before);
        }
    }

    /// <summary>Скачивает найденную версию и проверяет её.</summary>
    /// <returns>true, если файл готов к установке.</returns>
    public async Task<bool> DownloadAsync()
    {
        if (_state is not { Release: { } release, Step: UpdateStep.Available or UpdateStep.Failed })
        {
            return false;
        }

        Set(new UpdateState(UpdateStep.Downloading, release));
        var part = File + ".part";
        try
        {
            Directory.CreateDirectory(folder);
            using (var answer = await _client.GetAsync(new Uri(release.Download), HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
            {
                answer.EnsureSuccessStatusCode();
                await using var source = await answer.Content.ReadAsStreamAsync().ConfigureAwait(false);
                await using var target = System.IO.File.Create(part);
                await CopyAsync(source, target, release).ConfigureAwait(false);
            }

            if (await HashAsync(part).ConfigureAwait(false) != release.Sha256)
            {
                throw new InvalidDataException(Tr("Файл повреждён: контрольная сумма не совпала"));
            }

            System.IO.File.Move(part, File, overwrite: true);
            return true;
        }
        catch (Exception error) when (IsExpected(error))
        {
            Log.Write($"Обновление: {error.Message}");
            TryDelete(part);
            Set(new UpdateState(UpdateStep.Failed, release, Problem: error is InvalidDataException ? error.Message : Tr("Не удалось скачать")));
            return false;
        }
    }

    /// <summary>Запускает установку скачанного. Дальше работает другой процесс, а этот по его просьбе закроется.</summary>
    public void StartInstall()
    {
        Set(_state with { Step = UpdateStep.Installing });
        // Отдельно от программы: установщик должен пережить её закрытие
        (DetachedProcess.TryStart(File, Argument) ?? Process.Start(new ProcessStartInfo(File, Argument) { UseShellExecute = false }))?.Dispose();
    }

    /// <summary>Удаляет уже поставленный файл: он занимает столько же места, сколько сама программа.</summary>
    public void DeleteInstalled() => TryDelete(File);

    /// <summary>Версия, после которой пришлось вернуться к прежней, или null.</summary>
    public string? BadVersion()
    {
        try
        {
            return System.IO.File.Exists(BadVersionFile) ? System.IO.File.ReadAllText(BadVersionFile).Trim() : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// Ставит этот файл вместо прежней версии и ждёт, пока новая заработает. Вызывается в процессе установщика.
    /// </summary>
    /// <param name="start">Запускает установленную программу.</param>
    /// <returns>false, если пришлось вернуть прежнюю версию.</returns>
    internal static bool Apply(Installer installer, string badVersionFile, Func<Process?> start, TimeSpan patience)
    {
        var program = installer.Place.Program;
        var previous = program + ".previous";
        if (System.IO.File.Exists(program))
        {
            System.IO.File.Copy(program, previous, overwrite: true);
        }

        using var started = new EventWaitHandle(false, EventResetMode.ManualReset, StartedSignal);
        installer.Install(null, null, _ => { });
        using (var process = start())
        {
            if (process is not null && Works(process, started, patience))
            {
                TryDelete(previous);
                TryDelete(badVersionFile);
                return true;
            }

            Log.Write($"Версия {installer.Current} не заработала, возвращаю прежнюю");
            if (process is { HasExited: false })
            {
                process.Kill(); // обычный вид Windows вернёт сторож
                process.WaitForExit(5000);
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(badVersionFile)!);
        AtomicFile.WriteAllText(badVersionFile, installer.Current.ToString());
        if (System.IO.File.Exists(previous))
        {
            Autostart.Replace(previous, program);
            Installer.Register(installer.Place);
            start()?.Dispose();
        }

        return false;
    }

    /// <summary>Новая версия сообщила о запуске и после этого не закрылась.</summary>
    private static bool Works(Process process, EventWaitHandle started, TimeSpan patience)
    {
        var clock = Stopwatch.StartNew();
        while (!started.WaitOne(100))
        {
            if (process.HasExited || clock.Elapsed > patience)
            {
                return false;
            }
        }

        return !process.WaitForExit(TimeSpan.FromSeconds(Math.Min(5, patience.TotalSeconds)));
    }

    /// <summary>Сообщает установщику, что программа запустилась. Обычный запуск никто не ждёт.</summary>
    public static void ReportStarted()
    {
        if (EventWaitHandle.TryOpenExisting(StartedSignal, out var started))
        {
            using (started)
            {
                started.Set();
            }
        }
    }

    private async Task CopyAsync(Stream source, FileStream target, Release release)
    {
        var buffer = new byte[256 * 1024];
        var shown = 0;
        for (int read; (read = await source.ReadAsync(buffer).ConfigureAwait(false)) > 0;)
        {
            await target.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
            if (target.Length > release.Size)
            {
                throw new InvalidDataException(Tr("Файл больше, чем указано в выпуске"));
            }

            var percent = (int)(target.Length * 100 / release.Size);
            if (percent != shown)
            {
                shown = percent;
                Set(new UpdateState(UpdateStep.Downloading, release, percent / 100.0));
            }
        }
    }

    private static async Task<string> HashAsync(string path)
    {
        await using var stream = System.IO.File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream).ConfigureAwait(false));
    }

    private static bool IsExpected(Exception error) =>
        error is HttpRequestException or TaskCanceledException or IOException or InvalidDataException or UnauthorizedAccessException;

    private static void TryDelete(string path)
    {
        try
        {
            System.IO.File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Файл ещё занят: останется до следующего обновления
        }
    }

    private void Set(UpdateState state)
    {
        _state = state;
        Changed?.Invoke();
    }

    private static HttpClient CreateClient(HttpMessageHandler? handler)
    {
        var client = handler is null ? new HttpClient() : new HttpClient(handler);
        client.Timeout = TimeSpan.FromMinutes(20); // файл большой, а интернет бывает медленным
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LiquidShell");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }
}
