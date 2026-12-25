namespace LiquidShell.Native.Shell;

/// <summary>Файл, который браузер скачивает или скачал.</summary>
/// <param name="Path">Недокачанный файл, а после окончания — готовый.</param>
public sealed record Download(string Path, string Name, long Size, bool IsDone);

/// <summary>
/// Замечает загрузки по недокачанным файлам, которые браузеры кладут в папку «Загрузки».
/// Сколько осталось, браузер не сообщает. Без загрузок ничего не опрашивается.
/// </summary>
public sealed class DownloadWatcher : IDisposable
{
    private static readonly string[] Partial = [".crdownload", ".part", ".opdownload"];

    private readonly Action<Download> _finished;
    private readonly FileSystemWatcher _watcher;
    private readonly Dictionary<string, (long Size, DateTime Changed)> _active = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();

    /// <param name="started">Появился недокачанный файл: пора вызывать <see cref="Read"/>.</param>
    /// <param name="finished">Файл скачан целиком. Оба действия вызываются в чужом потоке.</param>
    public DownloadWatcher(string folder, Action started, Action<Download> finished)
    {
        _finished = finished;
        _watcher = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName, InternalBufferSize = 32 * 1024 };
        _watcher.Created += (_, e) =>
        {
            if (IsPartial(e.FullPath))
            {
                lock (_gate)
                {
                    _active[e.FullPath] = (0, DateTime.UtcNow);
                }

                started();
            }
        };
        _watcher.Renamed += OnRenamed;
        _watcher.Deleted += (_, e) => Forget(e.FullPath);
        _watcher.EnableRaisingEvents = true;
    }

    /// <summary>Идущие загрузки. Приостановленная через полминуты перестаёт показываться и появится снова, когда продолжится.</summary>
    /// <param name="any">Есть ли хоть одна загрузка, даже приостановленная.</param>
    public IReadOnlyList<Download> Read(out bool any)
    {
        string[] paths;
        lock (_gate)
        {
            paths = [.. _active.Keys];
        }

        var result = new List<Download>();
        foreach (var path in paths)
        {
            if (SizeOf(path) is not { } size)
            {
                Forget(path);
                continue;
            }

            lock (_gate)
            {
                if (!_active.TryGetValue(path, out var known))
                {
                    continue;
                }

                var changed = size == known.Size ? known.Changed : DateTime.UtcNow;
                _active[path] = (size, changed);
                if (DateTime.UtcNow - changed < TimeSpan.FromSeconds(30))
                {
                    result.Add(new Download(path, NameOf(path), size, false));
                }
            }
        }

        lock (_gate)
        {
            any = _active.Count > 0;
        }

        return result;
    }

    public static bool IsPartial(string path) => Partial.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Имя будущего файла. Chrome до последнего называет файл «Неподтверждённый 123», тогда имени ещё нет.</summary>
    internal static string NameOf(string path)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(path);
        return System.IO.Path.GetExtension(name).Length == 0 || name.StartsWith("Unconfirmed ", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("Неподтвержден", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Неподтверждён", StringComparison.OrdinalIgnoreCase)
            ? Tr("Загрузка")
            : name;
    }

    private void OnRenamed(object sender, RenamedEventArgs e)
    {
        lock (_gate)
        {
            if (!_active.Remove(e.OldFullPath, out var known))
            {
                return;
            }

            if (IsPartial(e.FullPath))
            {
                _active[e.FullPath] = known; // браузер узнал имя файла
                return;
            }
        }

        _finished(new Download(e.FullPath, System.IO.Path.GetFileName(e.FullPath), SizeOf(e.FullPath) ?? 0, true));
    }

    private void Forget(string path)
    {
        lock (_gate)
        {
            _active.Remove(path);
        }
    }

    /// <summary>Размер открытого файла папка сообщает с опозданием, поэтому спрашиваем сам файл.</summary>
    private static long? SizeOf(string path)
    {
        try
        {
            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return RandomAccess.GetLength(file);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new FileInfo(path) is { Exists: true } info ? info.Length : null;
        }
    }

    public void Dispose() => _watcher.Dispose();
}