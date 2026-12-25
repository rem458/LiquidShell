using LiquidShell.Core.Settings;
using Vortice.DirectWrite;

namespace LiquidShell.App.Shell;

/// <summary>Погода в выбранном городе: одна на строку меню, остров и виджет. Без города ничего не запрашивается.</summary>
internal sealed class WeatherModel
{
    private readonly ShellHost _host;
    private readonly ShellTimer _timer;
    private readonly ShellTimer _retry;
    private string? _city;

    public WeatherModel(ShellHost host)
    {
        _host = host;
        _timer = host.Every(30 * 60, Read);
        _retry = host.Every(60, Read); // сразу после входа сети ещё нет
        _timer.Enabled = _retry.Enabled = false;
    }

    public WeatherReport? Report { get; private set; }

    /// <summary>Что показать вместо погоды.</summary>
    public string Hint { get; private set; } = "";

    /// <summary>Город задан, но такого нет.</summary>
    public bool IsUnknownCity { get; private set; }

    public bool HasCity => !string.IsNullOrEmpty(_city);

    public event Action? Changed;

    /// <summary>Следит за городом из настроек.</summary>
    public void Apply()
    {
        var city = _host.Settings.Shell.WeatherCity;
        if (city == _city)
        {
            return;
        }

        _city = city;
        _timer.Enabled = city.Length > 0 && !_host.IsHeadless;
        Set(null, city.Length == 0 ? Tr("Укажите город в настройках") : Tr("Загружаю погоду…"));
        if (_timer.Enabled)
        {
            _timer.Restart();
            Read();
        }
    }

    internal void SetSample(WeatherReport report) => Set(report, "");

    private void Set(WeatherReport? report, string hint, bool unknown = false)
    {
        (Report, Hint, IsUnknownCity) = (report, hint, unknown);
        Changed?.Invoke();
    }

    private void Read()
    {
        _retry.Enabled = false;
        var city = _city!;
        if (city.Length == 0)
        {
            return;
        }

        if (_host.IsSuspended)
        {
            _retry.Restart(); // идёт игра: спросим после неё
            return;
        }

        _host.Background(() => Weather.Read(city), report =>
        {
            if (city == _city)
            {
                Set(report, report is null ? Trf($"Город «{city}» не найден") : "", unknown: report is null);
            }
        }, () =>
        {
            if (city != _city)
            {
                return;
            }

            _retry.Restart();
            if (Report is null) // старый прогноз лучше пустого места
            {
                Set(null, Tr("Нет связи с сервисом погоды"));
            }
        });
    }

    /// <summary>Погода сейчас и на пять дней.</summary>
    public void Draw(Canvas canvas, Theme theme, float width, float height)
    {
        const float side = 16f;
        var inner = width - (2f * side);
        if (Report is not { } report)
        {
            canvas.Text(Tr("Погода"), new Box(side, 12f, inner, 20f), 13f, theme.Secondary, FontWeight.SemiBold);
            canvas.Text(Hint, new Box(side, 34f, inner, height - 50f), 14f, theme.Text, align: Align.Center);
            return;
        }

        var (symbol, text) = Weather.Describe(report.Code, report.IsDay);
        canvas.Text(report.City, new Box(side, 12f, inner - 50f, 20f), 13.5f, theme.Text, FontWeight.SemiBold);
        canvas.Text(Weather.Degrees(report.Temperature), new Box(side, 32f, 130f, 46f), 36f, theme.Text, FontWeight.Light);
        canvas.Text(symbol, new Box(width - side - 44f, 12f, 44f, 36f), 27f, theme.Text, align: Align.Right);
        canvas.Text(text, new Box(120f, 50f, inner + side - 120f, 20f), 12f, theme.Secondary, align: Align.Right);

        canvas.Fill(new Box(side, 84f, inner, 1f), 0f, theme.Separator);
        var count = Math.Min(5, report.Days.Count);
        for (var i = 0; i < count; i++)
        {
            var day = report.Days[i];
            var cell = new Box(side + (i * inner / count), 90f, inner / count, 70f);
            var name = i == 0 ? Tr("Сегодня") : day.Date.ToString("ddd", Texts.Culture);
            canvas.Text(name, cell with { Height = 16f }, i == 0 ? 10f : 11f, theme.Secondary, align: Align.Center);
            canvas.Text(Weather.Describe(day.Code).Symbol, cell with { Y = cell.Y + 17f, Height = 24f }, 16f, theme.Text, align: Align.Center);
            canvas.Text(Weather.Degrees(day.Max), cell with { Y = cell.Y + 42f, Height = 14f }, 11.5f, theme.Text, align: Align.Center);
            canvas.Text(Weather.Degrees(day.Min), cell with { Y = cell.Y + 56f, Height = 14f }, 11f, theme.Tertiary, align: Align.Center);
        }
    }
}

/// <summary>Погода под строкой меню.</summary>
internal sealed class WeatherPanel : GlassPanel
{
    private const float PanelWidth = 300f;
    private const float PanelHeight = 174f;

    private readonly ShellController _shell;

    public WeatherPanel(ShellController shell)
        : base(shell.Host, "LiquidShell.WeatherPanel")
    {
        _shell = shell;
        shell.WeatherNow.Changed += Invalidate;
    }

    protected override GlassPreset Preset => Host.Settings.ControlCenter;

    protected override float OverlayStrength => Math.Min(1f, Host.Settings.GlassTint + 0.1f);

    /// <param name="center">Под чем стоит панель.</param>
    public void Place(float center) => SetArea(new Box(
        MathF.Round(Math.Clamp(center - (PanelWidth / 2f), 10f, Host.ScreenWidth - PanelWidth - 10f)), TopBar.Height + 8f, PanelWidth, PanelHeight));

    protected override void Draw(Canvas canvas)
    {
        Zone(new Box(0f, 0f, PanelWidth, PanelHeight), "погода", () =>
        {
            _shell.Popups.CloseAll();
            _shell.OpenSettings();
        });
        _shell.WeatherNow.Draw(canvas, Theme, PanelWidth, PanelHeight);
    }
}