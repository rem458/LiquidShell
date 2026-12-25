using System.IO;
using System.Text.Json;
using LiquidShell.Core.Safety;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Devices;
using LiquidShell.Native.Shell;
using LiquidShell.Native.Windows;
using LiquidShell.Rendering.Capture;
using LiquidShell.Rendering.Composition;
using Microsoft.Win32;
using Vortice.DirectWrite;

namespace LiquidShell.App.Shell;

/// <summary>Проверка одной замены.</summary>
/// <param name="Key">Имя для файла, не меняется между версиями.</param>
/// <param name="Title">Название для пользователя.</param>
/// <param name="Works">Работает ли сейчас то, на чём замена держится. Вызывается в фоне, исключение значит «нет».</param>
/// <param name="IsOn">Включена ли замена.</param>
/// <param name="Switch">Включает или выключает её в настройках.</param>
internal sealed record HealthProbe(
    string Key, string Title, Func<bool> Works, Func<AppSettings, bool> IsOn, Func<AppSettings, bool, AppSettings> Switch);

/// <summary>Чем закончилась прошлая проверка.</summary>
internal sealed record HealthState
{
    /// <summary>Сборка Windows, на которой всё проверено.</summary>
    public string Build { get; init; } = "";

    /// <summary>Замены, которые отключила сама программа.</summary>
    public IReadOnlyList<string> Disabled { get; init; } = [];
}

/// <summary>
/// После обновления Windows проверяет, работает ли то, на чём держатся замены стандартных частей.
/// Неработающую отключает, возвращая стандартную, и говорит об этом. После следующего обновления пробует снова.
/// </summary>
internal sealed class SelfCheck
{
    private const int Attempts = 3;
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private readonly ShellController _shell;
    private readonly Action<string> _log;
    private readonly string _path;

    public SelfCheck(ShellController shell, string path, Action<string> log)
    {
        (_shell, _path, _log) = (shell, path, log);
        ShellTimer? start = null;
        start = shell.Host.Every(20, () =>
        {
            // Сразу после входа Проводник ещё не готов, и проверка обвинила бы исправное
            start!.Enabled = false;
            Start();
        });
        start.Restart();
    }

    public static string CurrentBuild
    {
        get
        {
            const string key = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
            return $"{Registry.GetValue(key, "CurrentBuild", "?")}.{Registry.GetValue(key, "UBR", 0)}";
        }
    }

    private void Start()
    {
        var state = Load();
        if (!_shell.Host.Settings.Shell.SelfCheck || state.Build == CurrentBuild)
        {
            return;
        }

        var settings = _shell.Host.Settings;
        var probes = Probes();
        _shell.Host.Background(() => Decide(probes, settings, state.Disabled, Pause), result =>
        {
            Save(new HealthState { Build = CurrentBuild, Disabled = result.Disabled });
            _log($"Проверка на Windows {CurrentBuild}: не работает — {Names(probes, result.TurnOff)}, снова работает — {Names(probes, result.TurnOn)}");
            Apply(probes, result.TurnOff, result.TurnOn);
        });
    }

    /// <summary>Замена отказала уже во время работы.</summary>
    public void Report(string key)
    {
        if (!_shell.Host.Settings.Shell.SelfCheck)
        {
            return;
        }

        var state = Load();
        var probes = Probes();
        if (!state.Disabled.Contains(key))
        {
            Save(new HealthState { Build = CurrentBuild, Disabled = [.. state.Disabled, key] });
        }

        _log($"Перестало работать: {Names(probes, [key])}");
        Apply(probes, [key], []);
    }

    private void Apply(IReadOnlyList<HealthProbe> probes, IReadOnlyList<string> off, IReadOnlyList<string> on)
    {
        if (off.Count + on.Count == 0)
        {
            return;
        }

        _shell.Update(settings => probes.Aggregate(settings, (current, probe) =>
            off.Contains(probe.Key) ? probe.Switch(current, false) : on.Contains(probe.Key) ? probe.Switch(current, true) : current));
        if (off.Count > 0)
        {
            _shell.Notice.Show(
                Tr("Обновление Windows"),
                Trf($"Перестало работать: {Names(probes, off)}. Вернул стандартное, остальное не затронуто. Включить снова можно в настройках."));
        }
        else
        {
            _shell.Notice.Show(Tr("Обновление Windows"), Trf($"Снова работает и включено: {Names(probes, on)}."));
        }
    }

    /// <summary>
    /// Решает, что выключить и что вернуть. Замена считается сломанной, только если не ответила ни разу за несколько попыток.
    /// </summary>
    /// <param name="disabled">Отключённое прошлой проверкой: если заработало, включается обратно.</param>
    internal static (IReadOnlyList<string> TurnOff, IReadOnlyList<string> TurnOn, IReadOnlyList<string> Disabled) Decide(
        IReadOnlyList<HealthProbe> probes, AppSettings settings, IReadOnlyList<string> disabled, TimeSpan pause)
    {
        List<string> off = [];
        List<string> on = [];
        List<string> left = [];
        foreach (var probe in probes)
        {
            var isOn = probe.IsOn(settings);
            var wasDisabled = disabled.Contains(probe.Key) && !isOn;
            if (!isOn && !wasDisabled)
            {
                continue; // пользователь выключил сам
            }

            var works = false;
            for (var i = 0; i < Attempts && !works; i++)
            {
                if (i > 0)
                {
                    Thread.Sleep(pause);
                }

                works = Try(probe.Works);
            }

            if (isOn && !works)
            {
                off.Add(probe.Key);
            }
            else if (wasDisabled && works)
            {
                on.Add(probe.Key);
            }

            if (!works)
            {
                left.Add(probe.Key);
            }
        }

        return (off, on, left);
    }

    private static bool Try(Func<bool> works)
    {
        try
        {
            var task = Task.Run(works);
            return task.Wait(Limit) && task.Result; // зависший ответ тоже отказ
        }
        catch (AggregateException)
        {
            return false;
        }
    }

    private HealthState Load()
    {
        try
        {
            return JsonSerializer.Deserialize<HealthState>(File.ReadAllText(_path)) is { Disabled: not null } state ? state : new HealthState();
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return new HealthState();
        }
    }

    private void Save(HealthState state) => AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(state));

    private static string Names(IReadOnlyList<HealthProbe> probes, IReadOnlyList<string> keys) => keys.Count == 0
        ? Tr("нет")
        : string.Join(", ", probes.Where(probe => keys.Contains(probe.Key)).Select(probe => probe.Title));

    private IReadOnlyList<HealthProbe> Probes()
    {
        var view = _shell.TopBar.Window.View;
        return
        [
            new("LiveGlass", Tr("живое стекло"), CanCapture, settings => settings.LiveGlass, (settings, on) => settings with { LiveGlass = on }),
            new("Windows", Tr("оформление окон программ"), () => Win32.DwmSetWindowAttribute(view, 33, 1, sizeof(int)) >= 0,
                settings => settings.Windows.Enabled, (settings, on) => settings with { Windows = settings.Windows with { Enabled = on } }),
            Shell("HideTaskbar", Tr("скрытие панели задач"), () => _shell.IsTaskbarHandled, shell => shell.HideTaskbar, (shell, on) => shell with { HideTaskbar = on }),
            Shell("AppSwitcher", "Alt + Tab", CanShowWindows, shell => shell.AppSwitcher, (shell, on) => shell with { AppSwitcher = on }),
            Shell("TrayPanel", Tr("панель фоновых программ"), IsTrayAlive, shell => shell.TrayPanel, (shell, on) => shell with { TrayPanel = on }),
            Shell("Overview", Tr("обзор окон"), CanShowWindows, shell => shell.Overview, (shell, on) => shell with { Overview = on }),
            Shell("SnapLayouts", Tr("раскладка окон"), () => WindowSnap.IsReplaced, shell => shell.SnapLayouts, (shell, on) => shell with { SnapLayouts = on }),
            Shell("QuickLook", Tr("быстрый просмотр"), () => FileSelection.IsAvailable, shell => shell.QuickLook, (shell, on) => shell with { QuickLook = on }),
            Shell("DesktopFrame", Tr("рамка выделения"), () => DesktopView.Read() is not null, shell => shell.DesktopFrame, (shell, on) => shell with { DesktopFrame = on }),
            Shell("SearchFiles", Tr("поиск файлов"), () => FileIndex.IsAvailable, shell => shell.SearchFiles, (shell, on) => shell with { SearchFiles = on }),
            Shell("MacCursor", Tr("курсор в стиле macOS"), () => _shell.AreCursorsApplied, shell => shell.MacCursor, (shell, on) => shell with { MacCursor = on }),
            Shell("DesktopMenu", Tr("меню рабочего стола"), () => DesktopView.Read() is not null, shell => shell.DesktopMenu, (shell, on) => shell with { DesktopMenu = on }),
            Shell("Clipboard", Tr("буфер обмена"), () => Succeeds(() => ClipboardHistory.Read(64, 64)), shell => shell.ReplaceClipboard, (shell, on) => shell with { ReplaceClipboard = on }),
            Shell("Notifications", Tr("уведомления"), () => Succeeds(() => Notifications.RequestAccess() ? Notifications.Read() : []),
                shell => shell.ReplaceNotifications, (shell, on) => shell with { ReplaceNotifications = on }),
            Shell("GlassToasts", Tr("всплывающие уведомления"), () => true, shell => shell.GlassToasts, (shell, on) => shell with { GlassToasts = on }),
            Shell("Volume", Tr("индикатор громкости"), () => Succeeds(AudioService.GetState), shell => shell.VolumeIndicator, (shell, on) => shell with { VolumeIndicator = on }),
            Shell("QuickSettings", Tr("Пункт управления"), () => Succeeds(NetworkService.GetState), shell => shell.ReplaceQuickSettings, (shell, on) => shell with { ReplaceQuickSettings = on }),
            Shell("Player", Tr("проигрыватель в строке меню"), () =>
            {
                using var watcher = new MediaWatcher(() => { });
                return true;
            }, shell => shell.MenuBarPlayer, (shell, on) => shell with { MenuBarPlayer = on }),
        ];

        // Значки есть в Windows, но к нам не пришёл ни один: порядок их передачи изменился
        bool IsTrayAlive() => _shell.Tray is not { } tray
            || (tray.IsFirst && (tray.Icons.Count > 0 || TrayHost.FindMissing([], _ => null).Count == 0));

        bool CanShowWindows()
        {
            var windows = WindowActions.TaskWindows();
            return windows.Count == 0 || windows.Any(window =>
            {
                using var picture = WindowThumbnail.Create(view, window.Handle);
                return picture is not null;
            });
        }
    }

    private static HealthProbe Shell(
        string key, string title, Func<bool> works, Func<ShellSettings, bool> isOn, Func<ShellSettings, bool, ShellSettings> change) =>
        new(key, title, works, settings => isOn(settings.Shell), (settings, on) => settings with { Shell = change(settings.Shell, on) });

    private static bool Succeeds<T>(Func<T> read) => read() is not null;

    /// <summary>Приходят ли кадры экрана.</summary>
    private static bool CanCapture()
    {
        using var graphics = new GraphicsDevice();
        using var arrived = new AutoResetEvent(false);
        using var capture = LiveCapture.OfMonitor(graphics, Win32.MonitorFromPoint(default, 1), arrived);
        return arrived.WaitOne(3000);
    }
}

/// <summary>Короткое сообщение от самой программы под строкой меню.</summary>
internal sealed class NoticePanel : GlassPanel
{
    private const float PanelWidth = 360f;
    private const float Side = 16f;

    private readonly ShellTimer _hide;
    private string _title = "";
    private string _text = "";
    private float _textHeight;
    private Action? _click;

    public NoticePanel(ShellHost host)
        : base(host, "LiquidShell.Notice")
    {
        _hide = host.Every(15, () =>
        {
            if (!Host.IsSuspended && Hover is null)
            {
                _hide!.Enabled = false;
                Close();
            }
        });
        _hide.Enabled = false;
    }

    protected override GlassPreset Preset => Host.Settings.ControlCenter with { CornerRadius = 20f };

    protected override float OverlayStrength => Math.Min(1f, Host.Settings.GlassTint + 0.15f);

    /// <param name="click">Что сделать по щелчку, кроме закрытия.</param>
    public void Show(string title, string text, Action? click = null)
    {
        (_title, _text, _click) = (title, text, click);
        _textHeight = Host.Canvas.MeasureHeight(text, 13f, PanelWidth - (2f * Side), 8);
        SetArea(new Box(Host.ScreenWidth - PanelWidth - 10f, TopBar.Height + 8f, PanelWidth, _textHeight + 56f));
        Open();
        _hide.Restart();
    }

    protected override void Draw(Canvas canvas)
    {
        Zone(new Box(0f, 0f, Area.Width, Area.Height), "сообщение", () =>
        {
            Close();
            _click?.Invoke();
        });
        canvas.Drop(Side + 6f, 24f, Theme.Accent);
        canvas.Text(_title, new Box(Side + 20f, 14f, PanelWidth - (2f * Side) - 20f, 20f), 13.5f, Theme.Text, FontWeight.SemiBold);
        canvas.Text(_text, new Box(Side, 39f, PanelWidth - (2f * Side), _textHeight), 13f, Theme.Text, wrap: true);
    }
}
