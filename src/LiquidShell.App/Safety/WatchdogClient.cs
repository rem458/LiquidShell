using System.Diagnostics;
using System.Globalization;
using LiquidShell.Native.Shell;

namespace LiquidShell.App.Safety;

/// <summary>Готовность защиты к моменту, когда программа собирается менять систему.</summary>
internal enum WatchdogStatus
{
    Ready,

    /// <summary>Откат при сбое работает, но горячая клавиша занята другой программой.</summary>
    HotkeyBusy,

    /// <summary>Сторож не запустился: менять систему нельзя.</summary>
    Failed,
}

/// <summary>Запускает сторожа из основного процесса и перезапускает, если тот завершился.</summary>
internal sealed class WatchdogClient : IDisposable
{
    private const int MaxRestarts = 3;

    private readonly EventWaitHandle _ready;
    private readonly EventWaitHandle _hotkeyBusy;
    private readonly EventWaitHandle _stop;
    private readonly RegisteredWaitHandle _stopRegistration;
    private readonly Lock _gate = new();
    private Process? _process;
    private int _restarts;
    private bool _disposed;

    /// <param name="stopRequested">Вызывается в фоновом потоке, когда сторож просит завершиться.</param>
    public WatchdogClient(Action stopRequested)
    {
        var processId = Environment.ProcessId;
        _ready = new EventWaitHandle(false, EventResetMode.ManualReset, WatchdogSignals.Ready(processId));
        _hotkeyBusy = new EventWaitHandle(false, EventResetMode.ManualReset, WatchdogSignals.HotkeyBusy(processId));
        _stop = new EventWaitHandle(false, EventResetMode.ManualReset, WatchdogSignals.Stop(processId));
        _stopRegistration = ThreadPool.RegisterWaitForSingleObject(
            _stop, (_, _) => stopRequested(), null, Timeout.Infinite, executeOnlyOnce: true);
    }

    /// <summary>Номер процесса сторожа.</summary>
    public int? ProcessId
    {
        get
        {
            lock (_gate)
            {
                return _process?.Id;
            }
        }
    }

    public WatchdogStatus Start(TimeSpan timeout)
    {
        lock (_gate)
        {
            Launch();
        }

        return WaitHandle.WaitAny([_ready, _hotkeyBusy], timeout) switch
        {
            0 => WatchdogStatus.Ready,
            1 => WatchdogStatus.HotkeyBusy,
            _ => WatchdogStatus.Failed,
        };
    }

    private void Launch()
    {
        using var current = Process.GetCurrentProcess();
        var path = Environment.ProcessPath!;
        var arguments = string.Create(
            CultureInfo.InvariantCulture, $"{Watchdog.Argument} {current.Id} {current.StartTime.Ticks}");

        _process?.Dispose();
        // Отдельно от программы: иначе завершение всего дерева процессов убьёт и сторожа
        _process = DetachedProcess.TryStart(path, arguments)
            ?? Process.Start(new ProcessStartInfo(path, arguments) { UseShellExecute = false })!;
        _process.EnableRaisingEvents = true;
        _process.Exited += OnExited;
    }

    private void OnExited(object? sender, EventArgs e)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (++_restarts > MaxRestarts)
            {
                Log.Write("Сторож завершается слишком часто, перезапуск остановлен");
                return;
            }

            Log.Write("Сторож завершился, запускаю снова");
            Launch();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _process?.Dispose();
            _process = null;
        }

        _stopRegistration.Unregister(null);
        _ready.Dispose();
        _hotkeyBusy.Dispose();
        _stop.Dispose();
    }
}
