using System.Diagnostics;
using LiquidShell.Core.Safety;

namespace LiquidShell.Native.Shell;

/// <summary>
/// Прячет панель задач в первые секунды после входа в Windows. Проводник создаёт её
/// и показывает несколько раз, пока загружается, поэтому проверять нужно часто.
/// </summary>
public sealed class TaskbarGuard : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(8);
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan WatchTime = TimeSpan.FromSeconds(20);

    private readonly ManualResetEventSlim _stop = new(false);
    private readonly Thread _thread;

    /// <param name="journal">Прежнее состояние панели попадает сюда до того, как она скрыта.</param>
    public TaskbarGuard(SessionJournal journal, Action<string> log)
    {
        _thread = new Thread(() => Watch(journal, log)) { IsBackground = true, Name = "Панель задач при входе" };
        _thread.Start();
    }

    private void Watch(SessionJournal journal, Action<string> log)
    {
        try
        {
            var clock = Stopwatch.StartNew();
            var deadline = MaxWait;
            nint known = 0;
            while (!_stop.Wait(Interval) && clock.Elapsed < deadline)
            {
                var current = TaskbarController.Find();
                if (current == 0)
                {
                    continue;
                }

                if (current == known)
                {
                    TaskbarController.KeepHidden();
                    continue;
                }

                TaskbarController.Hide(journal);
                known = current;
                deadline = clock.Elapsed + WatchTime;
                log($"Панель задач скрыта через {clock.ElapsedMilliseconds} мс после запуска");
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            log($"Не удалось записать журнал, панель задач не тронута: {error.Message}");
        }
    }

    /// <summary>Прекращает слежение. Панель задач остаётся как есть.</summary>
    public void Dispose()
    {
        _stop.Set();
        if (_thread != Thread.CurrentThread)
        {
            _thread.Join();
        }
    }
}
