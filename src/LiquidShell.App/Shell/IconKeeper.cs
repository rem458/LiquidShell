using LiquidShell.Core.Desktop;
using LiquidShell.Native.Devices;
using LiquidShell.Native.Shell;

namespace LiquidShell.App.Shell;

/// <summary>
/// Держит значки рабочего стола там, где их оставил пользователь. Когда меняется свободное место на экране, Windows
/// расставляет их по-своему: мы узнаём об этом по размерам экрана и ставим всё обратно. Если размеры прежние,
/// значок передвинул человек, и новое место запоминается.
/// </summary>
internal sealed class IconKeeper
{
    private static readonly TimeSpan Calm = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan Rest = TimeSpan.FromSeconds(3);

    private readonly ShellController _shell;
    private readonly Action<string> _log;
    private readonly IconMemory _memory;
    private readonly bool _fresh;
    private bool _enabled;
    private bool _busy;
    private bool _returns;
    private int _repeats;
    private uint _input;
    private DesktopSetting? _setting;
    private DateTime _due;
    private DateTime _guard;
    private DateTime _read;

    /// <param name="fresh">Программу запустили вручную, а не вместе с Windows.</param>
    public IconKeeper(ShellController shell, string? path, bool fresh, Action<string> log)
    {
        (_shell, _fresh, _log) = (shell, fresh, log);
        _memory = new IconMemory(path);
    }

    /// <summary>Действия с настоящим рабочим столом: тесты подставляют свои.</summary>
    internal Func<DesktopSetting?> Look { get; set; } = DesktopView.Setting;

    internal Func<IconSnapshot?> Read { get; set; } = DesktopView.ReadSpots;

    internal Action<IReadOnlyList<IconSpot>> Place { get; set; } = DesktopView.Place;

    internal Func<uint> LastInput { get; set; } = () => UserActivity.LastInput;

    internal Func<DateTime> Now { get; set; } = () => DateTime.UtcNow;

    internal bool IsBusy => _busy;

    private bool IsWanted => _shell.Host.Settings.Shell.Look.KeepIcons;

    /// <summary>Смотрит на значки до того, как панели займут место. Вызывать раньше, чем они появятся.</summary>
    public void Begin()
    {
        _enabled = IsWanted;
        if (!_enabled)
        {
            return;
        }

        // При входе в Windows Проводник может ещё не отвечать: тогда обойдёмся запомненным
        var reading = Task.Run(Read);
        if (!reading.Wait(TimeSpan.FromSeconds(1.5)) || reading.Result is not { AutoArrange: false } snapshot)
        {
            return;
        }

        // Несколько сдвинутых значков — дело рук человека, половина стола — Windows
        var trusted = (_memory.Closed && _fresh) || !_memory.Knows(snapshot.Place)
            || _memory.Plan(snapshot.Place, snapshot.Icons).Count <= Math.Max(3, snapshot.Icons.Count / 5);
        if (trusted)
        {
            _memory.Record(snapshot.Place, snapshot.Icons);
            _setting = snapshot.Setting;
        }

        _memory.Save();
    }

    /// <summary>Настройку могли переключить.</summary>
    public void Apply()
    {
        if (_enabled == IsWanted)
        {
            return;
        }

        _enabled = IsWanted;
        if (_enabled)
        {
            (_setting, _returns, _read) = (Look(), false, default); // запоминаем то, что на столе сейчас
        }
        else
        {
            lock (_memory)
            {
                _memory.Save(closed: true); // иначе при выходе вернулась бы старая расстановка
            }
        }
    }

    /// <summary>Вызывается раз в секунду.</summary>
    public void Check()
    {
        if (!_enabled || _busy || _shell.Host.IsSuspended || Look() is not { } setting)
        {
            return;
        }

        var now = Now();
        if (setting != _setting)
        {
            (_setting, _returns, _repeats, _due) = (setting, true, 0, now + Calm); // ждём, пока Проводник закончит
            return;
        }

        if (now < _due)
        {
            return;
        }

        if (_returns)
        {
            Run(setting, snapshot =>
            {
                Return(snapshot);
                (_returns, _guard) = (false, Now() + Guard);
            });
        }
        else if (now - _read >= Rest && (LastInput() != _input || now - _read >= TimeSpan.FromMinutes(1)))
        {
            _input = LastInput();
            Run(setting, snapshot =>
            {
                // Проводник мог передумать через несколько секунд
                if (now < _guard && _repeats < 3 && _memory.Strayed(snapshot.Place, snapshot.Icons) >= 3)
                {
                    _repeats++;
                    Return(snapshot);
                }
                else if (_memory.Record(snapshot.Place, snapshot.Icons))
                {
                    _memory.Save();
                }
            });
        }
    }

    /// <summary>Программа закрывается: запоминает значки, которые подвинули только что.</summary>
    public void Finish()
    {
        if (!_enabled || _returns)
        {
            return;
        }

        var setting = _setting;
        var reading = Task.Run(Read);
        if (reading.Wait(TimeSpan.FromSeconds(1)) && reading.Result is { AutoArrange: false } snapshot && snapshot.Setting == setting && Monitor.TryEnter(_memory, 500))
        {
            try
            {
                if (_memory.Record(snapshot.Place, snapshot.Icons))
                {
                    _memory.Save();
                }
            }
            finally
            {
                Monitor.Exit(_memory);
            }
        }
    }

    /// <summary>
    /// Программа закрыта, край экрана свободен, и Проводник снова расставил значки по-своему: возвращает их.
    /// </summary>
    public static void ReturnAfterExit(string path, Action<string> log) => ReturnAfterExit(path, log, DesktopView.Setting, DesktopView.ReadSpots, DesktopView.Place);

    internal static void ReturnAfterExit(
        string path, Action<string> log, Func<DesktopSetting?> look, Func<IconSnapshot?> read, Action<IReadOnlyList<IconSpot>> place)
    {
        var memory = new IconMemory(path);
        if (memory.Closed || memory.IsEmpty)
        {
            return;
        }

        var work = Task.Run(() =>
        {
            var (setting, calm) = (look(), 0);
            for (var i = 0; i < 20 && calm < 5; i++)
            {
                Thread.Sleep(100);
                var next = look();
                (setting, calm) = (next, next == setting ? calm + 1 : 0);
            }

            if (read() is { AutoArrange: false } snapshot && memory.Knows(snapshot.Place))
            {
                Return(memory, snapshot, read, place, log);
            }
        });
        try
        {
            if (!work.Wait(TimeSpan.FromSeconds(4)))
            {
                log("Проводник не отвечает, значки остались как есть");
            }
        }
        catch (AggregateException error)
        {
            log($"Не удалось вернуть значки: {error.InnerException?.Message}");
        }

        memory.Save(closed: true);
    }

    private void Return(IconSnapshot snapshot)
    {
        if (_memory.Knows(snapshot.Place))
        {
            Return(_memory, snapshot, Read, Place, _log);
        }
        else if (_memory.Record(snapshot.Place, snapshot.Icons))
        {
            _memory.Save();
        }
    }

    private static void Return(IconMemory memory, IconSnapshot snapshot, Func<IconSnapshot?> read, Action<IReadOnlyList<IconSpot>> place, Action<string> log)
    {
        var first = memory.Plan(snapshot.Place, snapshot.Icons).Count;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var moves = memory.Plan(snapshot.Place, snapshot.Icons);
            if (moves.Count == 0)
            {
                break;
            }

            place(moves);
            Thread.Sleep(200);
            if (read() is not { } after || after.Setting != snapshot.Setting)
            {
                return; // размеры снова изменились: вернём ещё раз
            }

            snapshot = after;
        }

        memory.Accept(snapshot.Place, snapshot.Icons);
        if (first > 0)
        {
            log($"Windows переставила значки рабочего стола, возвращаю: {first}");
        }
    }

    private void Run(DesktopSetting setting, Action<IconSnapshot> work)
    {
        _busy = true;
        _shell.Host.Background(
            () =>
            {
                if (Read() is { AutoArrange: false } snapshot && snapshot.Setting == setting)
                {
                    lock (_memory)
                    {
                        work(snapshot);
                    }
                }

                return true;
            },
            _ => Done(), Done);

        void Done() => (_busy, _read) = (false, Now());
    }
}
