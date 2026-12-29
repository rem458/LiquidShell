using System.Numerics;
using LiquidShell.Core.Settings;
using LiquidShell.Native;

namespace LiquidShell.App.Shell;

/// <summary>Пункт меню. Без действия и вложенного меню — неактивная подпись.</summary>
internal sealed record MenuEntry(string Text, Action? Click = null)
{
    public static MenuEntry Separator { get; } = new("");

    public string Shortcut { get; init; } = "";

    public bool Checked { get; init; }

    public Func<IReadOnlyList<MenuEntry>>? Children { get; init; }

    public bool IsSeparator => ReferenceEquals(this, Separator);

    public bool IsEnabled => Click is not null || Children is not null;
}

/// <summary>
/// Всплывающие панели: меню, календарь, Пункт управления. Открыта всегда одна,
/// щелчок мимо и Esc её закрывают. Фокус при этом остаётся у активной программы.
/// </summary>
internal sealed class Popups
{
    private const int Escape = 0x1B;

    private readonly ShellHost _host;
    private readonly ShellTimer _watch;
    private readonly List<GlassPanel> _open = [];
    private bool _wasPressed;

    public Popups(ShellHost host)
    {
        _host = host;
        _watch = host.Every(0.03, Watch);
        _watch.Enabled = false;
    }

    /// <summary>Ключ того, что открыло панель: повторный щелчок по нему закрывает её.</summary>
    public object? Source { get; private set; }

    /// <summary>Открытые панели, начиная с первой: нужно тестам.</summary>
    internal IReadOnlyList<GlassPanel> Panels => _open;

    public event Action? Changed;

    public void Open(GlassPanel panel, object source)
    {
        CloseAll();
        Source = source;
        Push(panel);
    }

    /// <summary>Добавляет вложенную панель, не закрывая открытые.</summary>
    public void Push(GlassPanel panel)
    {
        _open.Add(panel);
        panel.Open();
        _wasPressed = true; // нажатие, которое открыло панель, не должно её же закрыть
        _ = IsDown(Escape) | IsDown(1) | IsDown(2) | IsDown(4); // забываем нажатия, сделанные раньше
        _watch.Enabled = true;
        Changed?.Invoke();
    }

    /// <summary>Закрывает панель и всё, что открыто из неё.</summary>
    public void CloseFrom(GlassPanel panel)
    {
        var index = _open.IndexOf(panel);
        if (index < 0)
        {
            return;
        }

        for (var i = _open.Count - 1; i >= index; i--)
        {
            _open[i].Close();
            _open.RemoveAt(i);
        }

        if (_open.Count == 0)
        {
            Source = null;
            _watch.Enabled = false;
            Changed?.Invoke();
        }
    }

    public void CloseAll()
    {
        if (_open.Count > 0)
        {
            CloseFrom(_open[0]);
        }
    }

    /// <summary>Клавиша нажата сейчас или успела нажаться после прошлой проверки.</summary>
    private static bool IsDown(int key) => (Win32.GetAsyncKeyState(key) & 0x8001) != 0;

    private void Watch()
    {
        if (_host.IsSnapshot)
        {
            _wasPressed = true; // выделение области снимка — не щелчок мимо меню
            return;
        }

        if (IsDown(Escape))
        {
            CloseAll();
            return;
        }

        var pressed = IsDown(1) | IsDown(2) | IsDown(4);
        if (pressed && !_wasPressed)
        {
            Win32.GetCursorPos(out var cursor);
            if (!_host.IsOverPanel(cursor))
            {
                CloseAll();
            }
        }

        _wasPressed = pressed;
    }
}

/// <summary>Выпадающее меню с вложенными уровнями.</summary>
internal sealed class MenuPanel : GlassPanel
{
    private const float RowHeight = 24f;
    private const float SeparatorHeight = 11f;
    private const float Padding = 6f;
    private const float TextSize = 13f;

    private readonly Popups _popups;
    private IReadOnlyList<MenuEntry> _entries = [];
    private MenuPanel? _child;
    private int _expanded = -1;
    private bool _hasChecks;
    private (float X, float Y) _anchor;

    public MenuPanel(ShellHost host, Popups popups)
        : base(host, "LiquidShell.Menu") => _popups = popups;

    protected override GlassPreset Preset => Host.Settings.ControlCenter with { CornerRadius = 11f, BevelDepth = 6f };

    protected override float OverlayStrength => Math.Min(1f, Host.Settings.GlassTint + 0.15f);

    protected override float EntranceScale => 1f;

    /// <summary>Показывает меню под точкой или над ней.</summary>
    public void Show(IReadOnlyList<MenuEntry> entries, float x, float y, bool above, object source)
    {
        Prepare(entries, x, y, above);
        _popups.Open(this, source);
    }

    /// <summary>Показывает меню у значка в Dock.</summary>
    public void Show(IReadOnlyList<MenuEntry> entries, DockAnchor anchor, object source)
    {
        Prepare(entries, 0f, 0f, above: false);
        SetArea(anchor.Place(Area.Width, Area.Height, Host.ScreenWidth, Host.ScreenHeight));
        _popups.Open(this, source);
    }

    /// <summary>Показывает меню поверх уже открытой панели, не закрывая её. Повторный вызов у той же кнопки прячет меню, у другой — заменяет.</summary>
    public void ToggleOver(IReadOnlyList<MenuEntry> entries, float x, float y, bool above)
    {
        var again = _anchor == (x, y);
        _anchor = (x, y);
        if (IsOpen && again)
        {
            _popups.CloseFrom(this);
            return;
        }

        if (_child is { IsOpen: true })
        {
            _popups.CloseFrom(_child);
        }

        Prepare(entries, x, y, above);
        if (IsOpen)
        {
            Invalidate();
        }
        else
        {
            _popups.Push(this);
        }
    }

    private void Prepare(IReadOnlyList<MenuEntry> entries, float x, float y, bool above)
    {
        _entries = entries.Count > 0 ? entries : [new MenuEntry(Tr("Пусто"))];
        _expanded = -1;
        _hasChecks = _entries.Any(entry => entry.Checked);
        var width = _entries.Max(entry =>
            Host.Canvas.Measure(entry.Text, TextSize)
            + (entry.Shortcut.Length > 0 ? Host.Canvas.Measure(entry.Shortcut, TextSize) + 32f : 0f)
            + (entry.Children is null ? 0f : 24f));
        width = Math.Clamp(width + (2 * Padding) + 20f + (_hasChecks ? 18f : 0f), 170f, 420f);
        var height = _entries.Sum(entry => entry.IsSeparator ? SeparatorHeight : RowHeight) + (2 * Padding);
        x = Math.Clamp(x, 6f, Math.Max(6f, Host.ScreenWidth - width - 6f));
        y = Math.Clamp(above ? y - height : y, 6f, Math.Max(6f, Host.ScreenHeight - height - 6f));
        SetArea(new Box(MathF.Round(x), MathF.Round(y), MathF.Ceiling(width), MathF.Ceiling(height)));
    }

    protected override void Draw(Canvas canvas)
    {
        var y = Padding;
        for (var i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            if (entry.IsSeparator)
            {
                canvas.Fill(new Box(Padding + 10f, y + (SeparatorHeight / 2f) - 0.5f, Area.Width - (2 * Padding) - 20f, 1f), 0f, Theme.Separator);
                y += SeparatorHeight;
                continue;
            }

            var row = new Box(Padding, y, Area.Width - (2 * Padding), RowHeight);
            var active = entry.IsEnabled && (Equals(Hover, i) || _expanded == i);
            if (active)
            {
                canvas.Fill(row, 6f, Theme.Accent);
            }

            var color = active ? Theme.OnAccent : entry.IsEnabled ? Theme.Text : Theme.Tertiary;
            var inner = row.Inset(10f, 0f);
            if (_hasChecks)
            {
                if (entry.Checked)
                {
                    canvas.Glyph(Glyphs.Check, new Box(inner.X - 4f, y, 14f, RowHeight), 11f, color);
                }

                inner = new Box(inner.X + 16f, inner.Y, inner.Width - 16f, inner.Height);
            }

            var shortcut = entry.Shortcut.Length > 0 ? canvas.Measure(entry.Shortcut, TextSize) + 12f : 0f;
            canvas.Text(entry.Text, inner with { Width = inner.Width - shortcut - (entry.Children is null ? 0f : 16f) }, TextSize, color);
            canvas.Text(entry.Shortcut, inner, TextSize, active ? Theme.OnAccent : Theme.Tertiary, align: Align.Right);
            if (entry.Children is not null)
            {
                canvas.Glyph(Glyphs.ChevronRight, new Box(row.Right - 20f, y, 14f, RowHeight), 9f, active ? Theme.OnAccent : Theme.Secondary);
            }

            if (entry.IsEnabled)
            {
                Zone(row, i, () => Choose(entry));
            }

            y += RowHeight;
        }
    }

    protected override void OnHoverChanged(object? key)
    {
        if (key is not int index || index == _expanded)
        {
            return;
        }

        if (_child is { IsOpen: true })
        {
            _popups.CloseFrom(_child);
        }

        _expanded = -1;
        if (_entries[index].Children is { } children)
        {
            _expanded = index;
            var top = Padding + _entries.Take(index).Sum(entry => entry.IsSeparator ? SeparatorHeight : RowHeight);
            _child ??= new MenuPanel(Host, _popups);
            _child.Prepare(children(), Area.Right - 4f, Area.Y + top - Padding, above: false);
            _popups.Push(_child);
        }
    }

    private void Choose(MenuEntry entry)
    {
        if (entry.Click is { } click)
        {
            _popups.CloseAll();
            click();
        }
    }
}
