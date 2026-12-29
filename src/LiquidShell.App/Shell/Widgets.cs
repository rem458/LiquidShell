using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Devices;
using LiquidShell.Native.Windows;
using Vortice.DirectWrite;

namespace LiquidShell.App.Shell;

/// <summary>
/// Виджеты рабочего стола: погода, календарь и загрузка компьютера. Пока они выключены,
/// не создаётся ни одного окна и ничего не опрашивается.
/// </summary>
internal sealed class Widgets
{
    private const float Gap = 14f;

    private readonly ShellController _shell;
    private readonly LoadMonitor _monitor = new();
    private readonly Poller<LoadState> _load;
    private readonly ShellTimer _loadTimer;
    private readonly ShellTimer _layerTimer;
    private Widget[] _panels = [];
    private DateTime _today;
    private bool _raised;

    public Widgets(ShellController shell)
    {
        _shell = shell;
        _load = new Poller<LoadState>(shell.Host, _monitor.Read, load =>
        {
            if (load != Load)
            {
                Load = load;
                Invalidate<LoadWidget>();
            }
        });
        _loadTimer = shell.Host.Every(3, ReadLoad);
        _layerTimer = shell.Host.Every(1, CheckLayer);
        _loadTimer.Enabled = _layerTimer.Enabled = false;
        shell.WeatherNow.Changed += Invalidate<WeatherWidget>;
    }

    public LoadState Load { get; private set; } = new(0f, 0f, 0, 0);

    internal IReadOnlyList<Widget> Panels => _panels;

    /// <summary>Создаёт или убирает виджеты по настройкам.</summary>
    public void Apply()
    {
        var options = _shell.Host.Settings.Shell;
        if (options.Widgets != _panels.Length > 0)
        {
            if (options.Widgets)
            {
                _panels = [new WeatherWidget(_shell), new CalendarWidget(_shell), new LoadWidget(_shell, this)];
                Place();
            }
            else
            {
                foreach (var panel in _panels)
                {
                    panel.Dispose();
                }

                _panels = [];
                _raised = false;
            }
        }

        var works = _panels.Length > 0 && !_shell.Host.IsHeadless;
        _loadTimer.Enabled = _layerTimer.Enabled = works;
    }

    /// <summary>Столбик у правого края под строкой меню.</summary>
    public void Place()
    {
        var y = TopBar.Height + 22f;
        foreach (var panel in _panels)
        {
            panel.Place(_shell.Host.ScreenWidth - Widget.PanelWidth - 22f, y);
            panel.Open();
            y += panel.Height + Gap;
        }
    }

    /// <summary>
    /// «Показать рабочий стол» поднимает рабочий стол над всеми окнами, и виджеты оказались бы под ним.
    /// На это время они переходят в верхний слой, а затем возвращаются вниз.
    /// </summary>
    public void CheckLayer()
    {
        if (_panels.Length == 0 || _shell.Host.IsSuspended)
        {
            return;
        }

        if (_today != DateTime.Today)
        {
            _today = DateTime.Today;
            Invalidate<CalendarWidget>();
        }

        if (!_raised && IsDesktopAbove(_panels[0].Window.Input))
        {
            _raised = true;
            Array.ForEach(_panels, panel => panel.Window.RaiseFromDesktop());
        }
        else if (_raised && Win32.GetForegroundWindow() is not 0 and var active && !WindowInspector.IsShellOrOwn(active))
        {
            _raised = false;
            Array.ForEach(_panels, panel => panel.Window.SendToBack());
        }
    }

    internal void SetSample(LoadState load) => Load = load;

    /// <summary>Рабочий стол сейчас поднят над этим окном.</summary>
    internal static bool IsDesktopAbove(nint widget)
    {
        const uint next = 2;
        for (var window = Win32.FindWindowEx(0, 0, "Progman", null); window != 0; window = Win32.GetWindow(window, next))
        {
            if (window == widget)
            {
                return true;
            }
        }

        return false;
    }

    private void ReadLoad()
    {
        // За развёрнутым окном виджетов не видно: считать нечего
        if (!_shell.Host.IsSuspended && !Win32.IsZoomed(Win32.GetForegroundWindow()))
        {
            _load.Run();
        }
    }

    private void Invalidate<T>()
        where T : Widget
    {
        foreach (var panel in _panels.OfType<T>())
        {
            panel.Invalidate();
        }
    }
}

/// <summary>Карточка на рабочем столе.</summary>
internal abstract class Widget(ShellController shell, string title, float height) : GlassPanel(shell.Host, title)
{
    public const float PanelWidth = 280f;
    protected const float Side = 16f;

    public float Height { get; } = height;

    protected ShellController Shell { get; } = shell;

    protected override GlassPreset Preset => Host.Settings.ControlCenter with { CornerRadius = 22f };

    protected override float OverlayStrength => Host.Settings.GlassTint;

    protected override bool OnDesktop => true;

    public void Place(float x, float y) => SetArea(new Box(MathF.Round(x), MathF.Round(y), PanelWidth, Height));
}

internal sealed class WeatherWidget(ShellController shell) : Widget(shell, "LiquidShell.Weather", 174f)
{
    protected override void Draw(Canvas canvas)
    {
        Zone(new Box(0f, 0f, Area.Width, Height), "погода", Shell.OpenSettings);
        Shell.WeatherNow.Draw(canvas, Theme, Area.Width, Height);
    }
}

internal sealed class CalendarWidget(ShellController shell) : Widget(shell, "LiquidShell.Calendar", 230f)
{
    protected override void Draw(Canvas canvas)
    {
        Zone(new Box(0f, 0f, Area.Width, Height), "календарь", () => Shell.TogglePopup(Shell.Notifications, "часы"));
        var today = DateTime.Today;
        var month = new DateTime(today.Year, today.Month, 1);
        canvas.Text(
            NotificationPanel.Capitalize(month.ToString("MMMM yyyy", Texts.Culture)), new Box(Side + 4f, 12f, Area.Width - (2f * Side), 22f),
            13.5f, Theme.Text, FontWeight.SemiBold);
        string[] days = [Tr("Пн"), Tr("Вт"), Tr("Ср"), Tr("Чт"), Tr("Пт"), Tr("Сб"), Tr("Вс")];
        var cell = (Area.Width - (2f * Side)) / 7f;
        var start = month.AddDays(-(((int)month.DayOfWeek + 6) % 7));
        for (var i = 0; i < 49; i++)
        {
            var box = new Box(Side + (i % 7 * cell), 40f + (i / 7 * 26f), cell, 26f);
            if (i < 7)
            {
                canvas.Text(days[i], box, 10.5f, Theme.Tertiary, align: Align.Center);
                continue;
            }

            var day = start.AddDays(i - 7);
            if (day.Month != month.Month)
            {
                continue;
            }

            if (day == today)
            {
                canvas.Circle(box.CenterX, box.CenterY, 12f, Theme.Accent);
            }

            canvas.Text(
                day.Day.ToString(Texts.Culture), box, 12f, day == today ? Theme.OnAccent : i % 7 >= 5 ? Theme.Secondary : Theme.Text,
                align: Align.Center);
        }
    }
}

internal sealed class LoadWidget(ShellController shell, Widgets widgets) : Widget(shell, "LiquidShell.Load", 112f)
{
    protected override void Draw(Canvas canvas)
    {
        Zone(new Box(0f, 0f, Area.Width, Height), "загрузка", () => Shell.Launch("taskmgr.exe"));
        var load = widgets.Load;
        Meter(Tr("Процессор"), Lang.Percent(load.Processor), load.Processor, 16f);
        Meter(Tr("Память"), Trf($"{load.MemoryUsed.ToString("0.0", Texts.Culture)} из {load.MemoryTotal:0} ГБ"), load.Memory, 62f);

        void Meter(string name, string value, float share, float y)
        {
            var line = new Box(Side, y, Area.Width - (2f * Side), 18f);
            canvas.Text(name, line, 12.5f, Theme.Text, FontWeight.Medium);
            canvas.Text(value, line, 12.5f, Theme.Secondary, align: Align.Right);
            QuickLook.DrawTrack(canvas, Theme, new Box(line.X, line.Bottom + 6f, line.Width, 6f), share);
        }
    }
}
