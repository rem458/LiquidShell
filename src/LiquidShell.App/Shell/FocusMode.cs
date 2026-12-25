using LiquidShell.Core.Animation;
using LiquidShell.Core.Search;
using LiquidShell.Core.Settings;
using LiquidShell.Native.Windows;

namespace LiquidShell.App.Shell;

/// <summary>
/// Фокус: таймер, «Не беспокоить» и затемнение всего, кроме активного окна. Когда таймер кончается
/// или его останавливают, всё возвращается как было.
/// </summary>
internal sealed class FocusMode : IDisposable
{
    private const float Strength = 0.45f;
    private const double Tact = 1 / 60.0;

    private readonly ShellController _shell;
    private readonly ShellTimer _fade;
    private readonly Spring _level = new(0, response: 0.45, damping: 1);
    private WindowDimmer? _dimmer;
    private nint _window;
    private bool _wasQuiet;
    private bool _on;

    public FocusMode(ShellController shell)
    {
        _shell = shell;
        _fade = shell.Host.Every(Tact, Fade);
        _fade.Enabled = false;
        shell.Timers.Changed += Refresh;
        shell.Host.DisplayChanged += Refresh;
    }

    public bool IsOn => Item is not null;

    /// <summary>Затемнение сейчас нужно.</summary>
    internal bool IsDimmed => _level.Target > 0;

    private Countdown? Item => _shell.Timers.Items.FirstOrDefault(item => item.IsFocus);

    /// <summary>Обычная длительность из настроек.</summary>
    public TimeSpan Usual => TimeSpan.FromMinutes(_shell.Host.Settings.Shell.FocusMinutes);

    public void Start(TimeSpan length)
    {
        if (Item is { } running)
        {
            _shell.Timers.Cancel(running.Id);
        }

        _wasQuiet = _shell.IsQuiet;
        _shell.Timers.Start(length, isFocus: true);
    }

    public void Stop()
    {
        if (Item is { } running)
        {
            _shell.Timers.Cancel(running.Id);
        }
    }

    public MenuEntry Entry() => IsOn ? new(Tr("Закончить фокус"), Stop) : new(Trf($"Фокус на {TimerQuery.Describe(Usual)}"), () => Start(Usual));

    /// <summary>Активным стало другое окно.</summary>
    public void Follow(nint window)
    {
        if (window != 0 && (WindowInspector.IsDesktop(window) || !WindowInspector.IsShellOrOwn(window)))
        {
            _window = window; // пока открыт поиск или Launchpad, светлым остаётся прежнее окно
            if (_on)
            {
                Refresh();
            }
        }
    }

    /// <summary>Приводит тишину и затемнение к тому, что показывает таймер.</summary>
    public void Refresh()
    {
        var item = Item;
        if (_on != item is not null)
        {
            _on = item is not null;
            var options = _shell.Host.Settings.Shell;
            var isNight = options.QuietByTime && DayPeriod.Contains(DateTime.Now, options.QuietFrom, options.QuietTo);
            if (_on ? !_shell.IsQuiet : _shell.IsQuiet && !_wasQuiet && !isNight)
            {
                _shell.SetQuiet(_on, bySchedule: true);
            }
        }

        // На рабочем столе и на паузе затемнять нечего
        var dims = item is { Paused: null } && _shell.Host.Settings.Shell.FocusDim && !_shell.Host.IsSuspended
            && _window != 0 && !WindowInspector.IsDesktop(_window) && WindowInspector.IsShown(_window);
        _level.Target = dims ? Strength : 0;
        if (!_shell.OwnsDesktop)
        {
            return;
        }

        if (dims)
        {
            (_dimmer ??= new WindowDimmer()).PlaceUnder(_window);
        }

        _fade.Enabled = !_level.IsSettled;
    }

    private void Fade()
    {
        _level.Advance(Tact, 0.004);
        _dimmer?.SetStrength((float)_level.Value);
        if (_level.IsSettled)
        {
            _fade.Enabled = false;
            if (_level.Value == 0)
            {
                _dimmer?.Hide();
            }
        }
    }

    public void Dispose() => _dimmer?.Dispose();
}
