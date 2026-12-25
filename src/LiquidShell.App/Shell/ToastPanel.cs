using LiquidShell.Core.Search;
using LiquidShell.Core.Settings;
using LiquidShell.Native.Shell;
using Vortice.DirectWrite;

namespace LiquidShell.App.Shell;

/// <summary>
/// Всплывающее уведомление под строкой меню. Висит столько же, сколько висело бы стандартное,
/// а под курсором не исчезает. Уведомления с полем ответа показывает сама Windows.
/// </summary>
internal sealed class ToastPanel : GlassPanel
{
    private const float PanelWidth = 360f;
    private const float Side = 14f;
    private const float IconSize = 36f;
    private const float TextLeft = Side + IconSize + 12f;
    private const float TextWidth = PanelWidth - TextLeft - Side;
    private const float ButtonHeight = 30f;
    private const int MaxFailures = 3;

    private readonly ShellController _shell;
    private readonly ShellTimer _watch;
    private StockToasts? _stock;
    private nint _window;
    private nint _known;
    private StockToast? _toast;
    private InstalledApp? _app;
    private string? _handled;
    private int _failures;
    private bool _reading;
    private bool _ended;
    private float _titleHeight;
    private float _textHeight;

    public ToastPanel(ShellController shell)
        : base(shell.Host, "LiquidShell.Toast")
    {
        _shell = shell;
        _watch = Host.Every(0.3, Watch);
        _watch.Enabled = false;
        shell.Apps.Changed += Invalidate;
    }

    protected override GlassPreset Preset => Host.Settings.ControlCenter with { CornerRadius = 20f };

    protected override float OverlayStrength => Math.Min(1f, Host.Settings.GlassTint + 0.15f);

    protected override System.Numerics.Vector2 EntranceOrigin => new(1f, 0f);

    /// <summary>Заменяет стандартные уведомления или возвращает их.</summary>
    public void Enable(bool enabled)
    {
        if (enabled == (_stock is not null))
        {
            return;
        }

        if (enabled)
        {
            _stock = new StockToasts(OnStock, _shell.Journal);
            return;
        }

        if (_window != 0)
        {
            _stock!.Restore(_window);
        }

        _stock!.Dispose();
        _stock = null;
        End();
        Close();
    }

    private void OnStock(nint window, bool shown)
    {
        if (!shown)
        {
            if (window == _window)
            {
                End();
                CloseIfDone();
            }

            if (StockToasts.IsToast(window))
            {
                _stock?.Conceal(window); // уведомление с полем ответа показывала сама Windows
            }

            return;
        }

        if (window == _known || StockToasts.IsToast(window))
        {
            _stock?.Hide(window); // сразу, чтобы стандартное не успело мелькнуть, пока читается текст
        }

        Read(window, attempts: 20);
    }

    private void End()
    {
        (_window, _handled, _ended, _watch.Enabled) = (0, null, true, _toast is not null);
    }

    private void Watch()
    {
        if (_window != 0)
        {
            Read(_window, attempts: 1); // следующее уведомление занимает то же окно без отдельного события
        }
        else
        {
            CloseIfDone();
        }
    }

    private void CloseIfDone()
    {
        if (_ended && Hover is null)
        {
            _watch.Enabled = false;
            Close();
        }
    }

    private void Read(nint window, int attempts)
    {
        if (_reading)
        {
            return;
        }

        _reading = true;
        var shown = _toast?.Key;
        Host.Background(
            () => StockToasts.Read(window, attempts) is { } toast
                ? (Toast: toast, AppId: toast.Key == shown ? null : FindApp(toast))
                : default,
            result =>
            {
                _reading = false;
                Accept(window, result.Toast, result.AppId);
            },
            () => _reading = false);
    }

    private void Accept(nint window, StockToast? toast, string? appId)
    {
        if (_stock is null)
        {
            return;
        }

        if (toast is null)
        {
            if (_window == 0)
            {
                _stock.Restore(window); // прочитать не удалось: пусть покажет сама Windows
                if (StockToasts.IsToast(window) && ++_failures == MaxFailures)
                {
                    _shell.Check?.Report("GlassToasts"); // так бывает, если обновление Windows изменило окно уведомлений
                }
            }

            return;
        }

        _known = window;
        _failures = 0;
        if (toast.HasInput)
        {
            _stock.Restore(window);
            _toast = null;
            End();
            Close();
            return;
        }

        _stock.Hide(window);
        (_window, _ended, _watch.Enabled) = (window, false, true);
        if (toast.Key != _handled && (toast.Key != _toast?.Key || !IsOpen))
        {
            Show(toast, appId);
        }
    }

    /// <summary>В самом окне программа только названа, а её значок ищем по центру уведомлений.</summary>
    private static string? FindApp(StockToast toast)
    {
        try
        {
            var known = Notifications.Read();
            return (known.FirstOrDefault(item => item.AppName == toast.Sender && item.Title == toast.Title)
                ?? known.FirstOrDefault(item => item.AppName == toast.Sender))?.AppId;
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            return null; // доступ к уведомлениям запрещён
        }
    }

    internal void Show(StockToast toast, string? appId)
    {
        if (_shell.Shots.IsNoticeNeedless(appId, toast.Sender))
        {
            _handled = toast.Key; // снимок уже виден в углу экрана
            return;
        }

        _toast = toast;
        _app = _shell.AppOf(appId, toast.Sender);
        var code = Host.Settings.Shell.Island is { Enabled: true, Codes: true } ? ClipText.LoginCode($"{toast.Title}\n{toast.Text}") : null;
        if (code is not null)
        {
            _shell.Island.Show(new IslandNote("код", "", code, 20) { App = _app, Button = Tr("Скопировать"), Click = () => _shell.CopyCode(code) });
        }

        if (Host.Settings.Shell.Island is { Enabled: true, Notifications: true } && toast.Buttons.Count == 0 && code is null)
        {
            // Уведомление с кнопками в капсулу не поместится, оно остаётся справа
            _handled = toast.Key;
            _shell.Island.Show(new IslandNote("уведомление", "", toast.Title == toast.Sender ? toast.Text : $"{toast.Sender}: {toast.Title}", 6)
            {
                App = _app, Click = () => Press(null),
            });
            return;
        }

        _titleHeight = Host.Canvas.MeasureHeight(toast.Title, 13.5f, TextWidth, 2, FontWeight.SemiBold);
        _textHeight = toast.Text.Length == 0 ? 0f : Host.Canvas.MeasureHeight(toast.Text, 13f, TextWidth, 4);
        var height = 30f + _titleHeight + _textHeight + 14f + (toast.Buttons.Count > 0 ? ButtonHeight + 10f : 0f);
        SetArea(new Box(Host.ScreenWidth - PanelWidth - 10f, TopBar.Height + 8f, PanelWidth, Math.Max(height, IconSize + (2 * Side))));
        if (!_shell.Notifications.IsOpen) // там уведомление и так появится
        {
            Open();
        }
    }

    protected override void Draw(Canvas canvas)
    {
        if (_toast is not { } toast || _app is null)
        {
            return;
        }

        Zone(new Box(0f, 0f, Area.Width, Area.Height), "уведомление", () => Press(null));
        _shell.Apps.DrawIcon(canvas, _app, new Box(Side, Side, IconSize, IconSize));
        canvas.Text(toast.Sender, new Box(TextLeft, 11f, TextWidth - 24f, 16f), 11.5f, Theme.Secondary);
        canvas.Text(toast.Title, new Box(TextLeft, 29f, TextWidth, _titleHeight), 13.5f, Theme.Text, FontWeight.SemiBold, wrap: true);
        canvas.Text(toast.Text, new Box(TextLeft, 30f + _titleHeight, TextWidth, _textHeight), 13f, Theme.Text, wrap: true);

        var count = Math.Min(toast.Buttons.Count, 3);
        for (var i = 0; i < count; i++)
        {
            var index = i;
            const float gap = 8f;
            var width = (Area.Width - (2 * Side) - (gap * (count - 1))) / count;
            var box = new Box(Side + (i * (width + gap)), Area.Height - ButtonHeight - 12f, width, ButtonHeight);
            canvas.Fill(box, ButtonHeight / 2f, Equals(Hover, i) ? Theme.ControlStrong : Theme.Control);
            canvas.Text(toast.Buttons[i], box.Inset(8f, 0f), 12.5f, Theme.Text, FontWeight.Medium, Align.Center);
            Zone(box, i, () => Press(index));
        }

        if (Hover is not null)
        {
            var close = new Box(Area.Width - 32f, 8f, 24f, 24f);
            canvas.Circle(close.CenterX, close.CenterY, 11f, Equals(Hover, "закрыть") ? Theme.ControlStrong : Theme.Control);
            canvas.Glyph(Glyphs.Close, close, 9f, Theme.Text);
            Zone(close, "закрыть", Dismiss);
        }
    }

    private void Dismiss()
    {
        var window = _window;
        _handled = _toast?.Key;
        Close();
        if (window != 0)
        {
            Host.Background(() => StockToasts.Dismiss(window));
        }
    }

    private void Press(int? button)
    {
        var (window, toast, app) = (_window, _toast!, _app!);
        _handled = toast.Key;
        Close();
        Host.Background(
            () => window != 0 && StockToasts.Press(window, toast.Key, button),
            pressed =>
            {
                if (!pressed && button is null && app.Id != ShellController.UnknownApp)
                {
                    _shell.Launch(app); // стандартное уже закрылось: открываем хотя бы саму программу
                }
            });
    }

    protected override void OnClosed()
    {
        if (_window == 0)
        {
            _watch.Enabled = false;
        }
    }

    public override void Dispose()
    {
        Enable(false);
        base.Dispose();
    }
}
