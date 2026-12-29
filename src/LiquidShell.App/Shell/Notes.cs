using LiquidShell.Core.Notes;
using LiquidShell.Core.Settings;
using LiquidShell.Native.Shell;
using Vortice.DirectWrite;

namespace LiquidShell.App.Shell;

/// <summary>
/// Быстрые заметки: стеклянный лист поверх окон. Открывается по Win+Shift+N, сохраняет текст сам
/// и остаётся на экране, пока его не закроют: можно читать страницу и записывать.
/// </summary>
internal sealed class NotesPanel : GlassPanel
{
    private const float PanelWidth = 680f;
    private const float PanelHeight = 440f;
    private const float ListWidth = 216f;
    private const float HeaderHeight = 46f;
    private const float RowHeight = 50f;
    private const int Escape = 0x1B;

    private readonly ShellController _shell;
    private readonly NoteBook _book;
    private readonly NoteEditor _editor;
    private readonly ScrollArea _list = new();
    private readonly ShellTimer _save;
    private string? _current;
    private bool _focused;
    private Box? _place;
    private (float X, float Y)? _grip;

    public NotesPanel(ShellController shell, string? path)
        : base(shell.Host, "LiquidShell.Notes", activatable: true)
    {
        _shell = shell;
        _book = new NoteBook(path);
        _editor = new NoteEditor(Host, OnTyped);
        _save = Host.Every(0.6, Save);
        _save.Enabled = false;
    }

    public NoteBook Book => _book;

    internal string Text => _editor.Editor.Text;

    protected override GlassPreset Preset => Host.Settings.ControlCenter;

    protected override float OverlayStrength => Math.Min(1f, Host.Settings.GlassTint + 0.25f);

    protected override System.Numerics.Vector2 EntranceOrigin => new(0.5f, 0.5f);

    public override void Open()
    {
        if (!IsOpen)
        {
            _book.Sort();
            _place ??= new Box(
                MathF.Round((Host.ScreenWidth - PanelWidth) / 2f), MathF.Round((Host.ScreenHeight - PanelHeight) * 0.42f), PanelWidth, PanelHeight);
            SetArea(Fit(_place.Value));
            if (_current is null || _book.Find(_current) is null)
            {
                Select(_book.Items.Count > 0 ? _book.Items[0].Id : null);
            }
        }

        _focused = true;
        base.Open();
    }

    /// <summary>Открывает лист на этой заметке.</summary>
    public void Show(Note note)
    {
        Open();
        Select(note.Id);
    }

    /// <summary>Открывает чистый лист.</summary>
    public void Create()
    {
        Open();
        Save();
        if (_current is not null && Text.Trim().Length > 0)
        {
            Select(null);
        }
    }

    /// <summary>Записывает заметку, не открывая лист.</summary>
    public void Add(string text)
    {
        var note = _book.Add(text, DateTime.Now);
        _shell.Island.Show(new IslandNote("заметка", Glyphs.Note, Trf($"Записано: {note.Title}"), 3) { Tint = Theme.Accent, Button = Tr("Открыть"), Click = () => Show(note) });
        if (IsOpen)
        {
            Invalidate();
        }
    }

    /// <summary>Экран изменился: лист не должен остаться за его краем.</summary>
    public void Place()
    {
        if (_place is { } place)
        {
            _place = Fit(place);
            SetArea(_place.Value);
        }
    }

    private Box Fit(Box box) => box with
    {
        X = Math.Clamp(box.X, 8f, Math.Max(8f, Host.ScreenWidth - box.Width - 8f)),
        Y = Math.Clamp(box.Y, TopBar.Height + 8f, Math.Max(TopBar.Height + 8f, Host.ScreenHeight - box.Height - 8f)),
    };

    private void Select(string? id)
    {
        Save();
        _current = id;
        _editor.Load(_book.Find(id)?.Text ?? "");
        Invalidate();
    }

    private void OnTyped()
    {
        if (_current is null)
        {
            Save(); // новая заметка сразу появляется в списке
        }
        else
        {
            _save.Restart();
        }
    }

    private void Save()
    {
        _save.Enabled = false;
        var text = Text;
        if (_current is not null)
        {
            _book.Change(_current, text, DateTime.Now);
        }
        else if (text.Trim().Length > 0)
        {
            _current = _book.Add(text, DateTime.Now).Id;
        }

        Invalidate();
    }

    private void Remove()
    {
        if (_current is not { } id)
        {
            _editor.Load("");
            return;
        }

        var index = _book.Items.ToList().FindIndex(note => note.Id == id);
        _save.Enabled = false;
        _book.Change(id, Text, DateTime.Now); // вернуть можно будет и последние слова
        _current = null;
        _book.Remove(id);
        var next = _book.Items.Count == 0 ? null : _book.Items[Math.Clamp(index, 0, _book.Items.Count - 1)].Id;
        _current = next;
        _editor.Load(_book.Find(next)?.Text ?? "");
        Invalidate();
    }

    protected override bool Step(double seconds) => _editor.Step(seconds) | _list.Step(seconds);

    protected override void Draw(Canvas canvas)
    {
        // За верхнюю полосу лист двигают
        Zone(new Box(0f, 0f, Area.Width, HeaderHeight), "полоса", drag: Pull, released: () => _grip = null);
        canvas.Text(Tr("Заметки"), new Box(20f, 0f, ListWidth - 90f, HeaderHeight), 15f, Theme.Text, FontWeight.SemiBold);
        if (_book.CanRestore)
        {
            Button(ListWidth - 60f, Glyphs.Undo, "вернуть", () => Show(_book.Restore()!));
        }

        Button(ListWidth - 26f, Glyphs.Add, "новая", Create);
        canvas.Fill(new Box(ListWidth, 12f, 1f, Area.Height - 24f), 0f, Theme.Separator);
        DrawList(canvas);

        var edited = _book.Find(_current)?.Edited;
        canvas.Text(
            edited is { } time ? Lang.Format(time, time.Date == DateTime.Today ? "HH:mm" : "d MMMM, HH:mm") : Tr("Новая заметка"),
            new Box(ListWidth + 22f, 0f, 240f, HeaderHeight), 12f, Theme.Secondary);
        Button(Area.Width - 26f, Glyphs.Close, "закрыть", Close);
        if (_current is not null || Text.Length > 0)
        {
            Button(Area.Width - 60f, Glyphs.Trash, "удалить", Remove);
        }

        var body = new Box(ListWidth + 22f, HeaderHeight, Area.Width - ListWidth - 34f, Area.Height - HeaderHeight - 14f);
        _editor.Draw(Theme, body, Tr("Пишите — сохранится само"), _focused);
        Zone(body, "текст", drag: (x, y) =>
        {
            _focused = true;
            _editor.Drag(x, y);
        }, wheel: _editor.Wheel, released: _editor.Release);

        void Button(float x, string glyph, string key, Action click)
        {
            var box = Box.Centered(x, HeaderHeight / 2f, 28f, 28f);
            if (Equals(Hover, key))
            {
                canvas.Fill(box, 8f, Theme.Control);
            }

            canvas.Glyph(glyph, box, 13f, Theme.Secondary);
            Zone(box, key, click);
        }
    }

    private void DrawList(Canvas canvas)
    {
        var view = new Box(8f, HeaderHeight, ListWidth - 14f, Area.Height - HeaderHeight - 10f);
        _list.Layout(view, _book.Items.Count * RowHeight);
        Zone(view, "список", () => { }, wheel: _list.Wheel);
        canvas.PushClip(view);
        for (var i = 0; i < _book.Items.Count; i++)
        {
            var note = _book.Items[i];
            var row = new Box(view.X, _list.Top + (i * RowHeight), view.Width, RowHeight - 2f);
            if (!_list.IsVisible(row))
            {
                continue;
            }

            var active = note.Id == _current;
            if (active || Equals(Hover, note.Id))
            {
                canvas.Fill(row, 9f, active ? Theme.ControlStrong : Theme.Hover);
            }

            var text = active ? note with { Text = Text } : note; // набранное видно сразу, хотя ещё не записано
            canvas.Text(text.Title.Length > 0 ? text.Title : Tr("Новая заметка"), new Box(row.X + 11f, row.Y + 6f, row.Width - 20f, 19f), 13f, Theme.Text, FontWeight.SemiBold);
            canvas.Text(
                text.Details.Length > 0 ? text.Details : Lang.Format(note.Edited, "d MMMM"), new Box(row.X + 11f, row.Y + 25f, row.Width - 20f, 16f), 11.5f, Theme.Secondary);
            Zone(_list.Clip(row), note.Id, () => Select(note.Id), wheel: _list.Wheel);
        }

        canvas.PopClip();
        _list.DrawBar(canvas, Theme);
    }

    private void Pull(float x, float y)
    {
        _grip ??= (x, y);
        _place = Fit(Area with { X = MathF.Round(Area.X + x - _grip.Value.X), Y = MathF.Round(Area.Y + y - _grip.Value.Y) });
        SetArea(_place.Value);
    }

    protected override void OnKey(int key)
    {
        if (key == Escape)
        {
            Close();
        }
        else if (_editor.Key(key, Keyboard.IsHeld(Keyboard.Shift), Keyboard.IsHeld(Keyboard.Control)))
        {
            Invalidate();
        }
    }

    protected override void OnCharacter(char character)
    {
        const char create = '\x0E'; // Ctrl+N
        if (character == create)
        {
            Create();
        }
        else
        {
            _focused = true;
            _editor.Type(character);
        }

        Invalidate();
    }

    protected override void OnDeactivated()
    {
        _focused = false;
        Save();
    }

    protected override void OnClosed()
    {
        Save();
        _book.Sort();
        if (_book.Find(_current) is null)
        {
            _current = null;
        }
    }

    public override void Dispose()
    {
        Save(); // выход из программы не должен стоить последних слов
        _editor.Dispose();
        base.Dispose();
    }
}
