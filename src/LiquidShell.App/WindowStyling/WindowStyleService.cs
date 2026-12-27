using LiquidShell.Core.Rules;
using LiquidShell.Core.Safety;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Windows;
using Microsoft.Win32;

namespace LiquidShell.App.WindowStyling;

/// <summary>
/// Оформляет окна других программ, как только они появляются, и возвращает
/// прежний вид, когда окно уходит в полный экран, попадает в чёрный список
/// или программа закрывается.
/// </summary>
internal sealed class WindowStyleService : IDisposable
{
    // Тонкая нейтральная рамка, формат 0x00BBGGRR
    private const int LightBorder = 0x00B4B4B4;
    private const int DarkBorder = 0x00565656;

    private readonly SessionJournal _journal;
    private readonly Action<string> _log;
    private readonly WindowTracker _tracker;

    // Всё ниже используется только в потоке отслеживания
    private readonly Dictionary<nint, WindowStyle> _styled = [];
    private readonly HashSet<nint> _refused = [];
    private WindowStyleSettings _settings;
    private ProcessRules _rules;
    private WindowStyle _style;
    private WindowShadow? _shadow;
    private nint _active;
    private nint _fullscreenMonitor;
    private bool _dragging;

    public WindowStyleService(WindowStyleSettings settings, SessionJournal journal, Action<string> log)
    {
        _settings = settings;
        _rules = new ProcessRules(settings);
        _style = CreateStyle(settings);
        _journal = journal;
        _log = log;
        _tracker = new WindowTracker(OnStarted, OnStopped, OnChanged, error => log($"Ошибка оформления окна: {error}"));
        _tracker.Start();
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
    }

    /// <summary>
    /// Монитор, занятый полноэкранной программой, или 0. Панели на нём нужно спрятать.
    /// Вызывается в потоке отслеживания.
    /// </summary>
    public event Action<nint>? FullscreenChanged;

    /// <summary>Активным стало другое окно. Вызывается в потоке отслеживания.</summary>
    public event Action<nint>? ActiveChanged;

    /// <summary>Какое-то окно открылось, закрылось или свернулось. Вызывается в потоке отслеживания.</summary>
    public event Action? WindowsChanged;

    /// <summary>То же, но с подробностями: какое окно и что с ним. Вызывается в потоке отслеживания.</summary>
    public event Action<WindowChange, nint>? WindowChanged;

    /// <summary>Пользователь взял окно или отпустил его. Вызывается в потоке отслеживания.</summary>
    public event Action<nint, bool>? DragChanged;

    /// <summary>Сообщает подписчикам текущее состояние: первые события могли прийти до подписки.</summary>
    public void Announce() => _tracker.Post(() =>
    {
        FullscreenChanged?.Invoke(_fullscreenMonitor);
        ActiveChanged?.Invoke(Win32.GetForegroundWindow());
    });

    /// <summary>Применяет новые настройки ко всем открытым окнам.</summary>
    public void Update(WindowStyleSettings settings) => _tracker.Post(() =>
    {
        _settings = settings;
        _rules = new ProcessRules(settings);
        _style = CreateStyle(settings);
        _refused.Clear();
        EvaluateAll();
        UpdateShadow();
        _log($"Оформление окон: {(settings.Enabled ? "включено" : "выключено")}, оформлено {_styled.Count}");
    });

    private void OnStarted()
    {
        EvaluateAll();
        Activate(Win32.GetForegroundWindow());
        _log($"Оформлено окон: {_styled.Count}");
    }

    private void OnStopped()
    {
        _shadow?.Dispose();
        foreach (var window in _styled.Keys.ToArray())
        {
            Restore(window);
        }
    }

    private void OnChanged(WindowChange change, nint window)
    {
        if (change is WindowChange.Shown or WindowChange.Hidden or WindowChange.Destroyed)
        {
            WindowChanged?.Invoke(change, window);
            WindowsChanged?.Invoke();
        }

        switch (change)
        {
            case WindowChange.Shown:
                Evaluate(window);
                UpdateShadow();
                _tracker.PostLater(() => Evaluate(window), 1000); // прозрачным окно нередко становится уже после появления
                break;

            case WindowChange.Hidden when window == _active:
                UpdateFullscreen();
                UpdateShadow();
                break;

            case WindowChange.Destroyed:
                _refused.Remove(window);
                if (_styled.Remove(window))
                {
                    _journal.ForgetWindow(window);
                }

                if (window == _active)
                {
                    Activate(Win32.GetForegroundWindow());
                }

                break;

            case WindowChange.Activated:
                Activate(window);
                break;

            case WindowChange.Moved:
                if (UpdateFullscreen())
                {
                    Evaluate(window);
                }

                UpdateShadow();
                break;

            case WindowChange.DragStarted or WindowChange.DragEnded:
                // Окно тени всегда отставало бы от перетаскиваемого на кадр-два
                _dragging = change == WindowChange.DragStarted;
                DragChanged?.Invoke(window, _dragging);
                UpdateShadow();
                break;
        }
    }

    private void Activate(nint window)
    {
        _active = window;
        _dragging = false;
        _tracker.Follow(window);
        UpdateFullscreen();
        Evaluate(window);
        UpdateShadow();
        ActiveChanged?.Invoke(window);
    }

    private void EvaluateAll()
    {
        foreach (var window in WindowInspector.TopLevelWindows())
        {
            Evaluate(window);
        }
    }

    private void Evaluate(nint window)
    {
        var styled = _styled.TryGetValue(window, out var current);
        if (!styled && !WindowInspector.IsShown(window))
        {
            return; // оформим, когда окно появится
        }

        var wanted = _settings.Enabled
            && WindowInspector.IsApplicationWindow(window)
            && !WindowInspector.IsFullscreen(window)
            && _rules.Allows(WindowInspector.ProcessName(window));
        if (!wanted)
        {
            if (styled)
            {
                Restore(window);
            }

            return;
        }

        var style = WindowInspector.CanBeTransparent(window) ? _style with { Backdrop = null } : _style;
        if (current == style || _refused.Contains(window))
        {
            return;
        }

        if (DwmStyler.Apply(window, style, _journal))
        {
            _styled[window] = style;
        }
        else
        {
            _styled.Remove(window);
            _refused.Add(window); // окно запущено от администратора: повторять бесполезно
        }
    }

    private void Restore(nint window)
    {
        _styled.Remove(window);
        DwmStyler.Restore(window, _journal);
    }

    /// <returns>true, если полноэкранный режим включился или выключился.</returns>
    private bool UpdateFullscreen()
    {
        if (ScreenshotTools.Owns(_active))
        {
            return false; // затемнение «Ножниц» закрывает экран, но панели должны остаться такими, как до снимка
        }

        var monitor = WindowInspector.IsFullscreen(_active)
            ? Win32.MonitorFromWindow(_active, Win32.MonitorDefaultToNearest)
            : 0;
        if (monitor == _fullscreenMonitor)
        {
            return false;
        }

        _fullscreenMonitor = monitor;
        FullscreenChanged?.Invoke(monitor);
        return true;
    }

    private void UpdateShadow()
    {
        var wanted = _settings.ActiveShadow
            && !_dragging
            && _styled.ContainsKey(_active)
            && WindowInspector.IsShown(_active)
            && !Win32.IsIconic(_active)
            && !Win32.IsZoomed(_active);
        if (wanted)
        {
            _shadow ??= new WindowShadow();
            _shadow.Place(_active);
        }
        else
        {
            _shadow?.Hide();
        }
    }

    private void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General)
        {
            // Могла смениться светлая или тёмная тема
            _tracker.Post(() =>
            {
                var style = CreateStyle(_settings);
                if (style != _style)
                {
                    _style = style;
                    EvaluateAll();
                }
            });
        }
    }

    private static WindowStyle CreateStyle(WindowStyleSettings settings)
    {
        var light = Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is not 0;
        return new WindowStyle(light ? LightBorder : DarkBorder, settings.GlassTitleBar);
    }

    public void Dispose()
    {
        SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
        _tracker.Dispose();
    }
}
