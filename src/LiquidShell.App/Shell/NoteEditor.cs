using LiquidShell.Core.Notes;
using LiquidShell.Native.Shell;

namespace LiquidShell.App.Shell;

/// <summary>Поле для многострочного текста внутри панели: перенос строк, выделение мышью и клавишами, прокрутка.</summary>
internal sealed class NoteEditor(ShellHost host, Action changed) : IDisposable
{
    private const float TextSize = 14.5f;
    private const float Tail = 24f; // место под последней строкой
    private const int DoubleClick = 400; // мс

    private readonly ScrollArea _scroll = new();

    /// <summary>После сбоя видеокарты холст становится другим.</summary>
    private Canvas Canvas => host.Canvas;

    private Paragraph? _layout;
    private float _width;
    private float? _column; // куда стремится курсор при ходьбе вверх и вниз
    private bool _selecting;
    private bool _reveal;
    private long _pressedAt;
    private int _pressedOn = -1;

    public TextEditor Editor { get; } = new();

    public void Load(string text)
    {
        Editor.Load(text);
        _scroll.Reset();
        Forget();
        _reveal = true;
    }

    public bool Step(double seconds) => _scroll.Step(seconds);

    public void Wheel(int delta) => _scroll.Wheel(delta);

    public void Draw(Theme theme, Box box, string hint, bool focused)
    {
        if (_layout is null || _width != box.Width)
        {
            Forget();
            _width = box.Width;
            _layout = Canvas.CreateParagraph(Editor.Text, TextSize, box.Width - 8f, plain: true);
        }

        _scroll.Layout(box, _layout.Height + Tail);
        var caret = CaretBox();
        if (_reveal)
        {
            _reveal = false;
            _scroll.Reveal(caret.Y - 4f, caret.Bottom + 4f);
        }

        Canvas.PushClip(box);
        var top = _scroll.Top;
        var (start, length) = Editor.Selection;
        if (length > 0)
        {
            foreach (var part in _layout.RangeOf(start, length))
            {
                Canvas.Fill(new Box(box.X + part.X, top + part.Y, Math.Max(part.Width, 4f), part.Height), 2f, Theme.Fade(theme.Accent, 0.32f));
            }
        }

        if (Editor.Text.Length == 0)
        {
            Canvas.Text(hint, new Box(box.X + 3f, top, box.Width, caret.Height), TextSize, theme.Tertiary);
        }

        Canvas.Paragraph(_layout, box.X, top, theme.Text);
        if (focused)
        {
            Canvas.Fill(new Box(box.X + caret.X, top + caret.Y + 1f, 1.5f, caret.Height - 2f), 0f, theme.Accent);
        }

        Canvas.PopClip();
        _scroll.DrawBar(Canvas, theme);
    }

    /// <summary>Мышь нажата или движется с нажатой кнопкой, координаты панели.</summary>
    public void Drag(float x, float y)
    {
        if (_layout is null)
        {
            return;
        }

        var position = _layout.PositionAt(x - _scroll.View.X, y - _scroll.Top);
        if (!_selecting)
        {
            _selecting = true;
            var again = Environment.TickCount64 - _pressedAt < DoubleClick && Math.Abs(position - _pressedOn) <= 1;
            (_pressedAt, _pressedOn) = (Environment.TickCount64, position);
            if (again)
            {
                Editor.SelectWord(position);
                _pressedOn = -2; // слово выделено: пока кнопку держат, оно таким и остаётся
            }
            else
            {
                Editor.MoveTo(position, Keyboard.IsHeld(Keyboard.Shift));
            }
        }
        else if (_pressedOn != -2)
        {
            Editor.MoveTo(position, extend: true);
            _reveal = true;
        }

        _column = null;
    }

    public void Release() => _selecting = false;

    /// <returns>true, если клавиша обработана.</returns>
    public bool Key(int key, bool shift, bool control)
    {
        const int page = 0x21;
        const int end = 0x23;
        const int left = 0x25;
        const int delete = 0x2E;
        switch (key)
        {
            case left or left + 2:
                Editor.Move(key == left ? -1 : 1, control, shift);
                _column = null;
                break;
            case left + 1 or left + 3:
                Climb(key == left + 1 ? -1 : 1, shift);
                break;
            case page or page + 1:
                for (var i = 0; i < 12; i++)
                {
                    Climb(key == page ? -1 : 1, shift);
                }

                break;
            case end or end + 1:
                var toEnd = key == end;
                Editor.MoveTo(control ? toEnd ? Editor.Text.Length : 0 : LineEdge(toEnd), shift);
                _column = null;
                break;
            case delete:
                Edit(() => Editor.Delete(control));
                break;
            default:
                return false;
        }

        _reveal = true;
        return true;
    }

    /// <summary>Набранный знак или управляющий код сочетания с Ctrl.</summary>
    public void Type(char symbol)
    {
        switch (symbol)
        {
            case '\b':
                Edit(() => Editor.Backspace());
                break;
            case '\x7F': // Ctrl+Backspace
                Edit(() => Editor.Backspace(word: true));
                break;
            case '\r':
                Edit(() => Editor.Insert("\n"));
                break;
            case '\x01': // Ctrl+A
                Editor.SelectAll();
                break;
            case '\x03': // Ctrl+C
                Copy(Editor.SelectedText);
                break;
            case '\x18' when Copy(Editor.SelectedText): // Ctrl+X
                Edit(() => Editor.Cut());
                break;
            case '\x16': // Ctrl+V
                Edit(() => Editor.Insert(System.Windows.Clipboard.GetText()));
                break;
            case '\x1A': // Ctrl+Z
                Edit(() => Editor.Undo());
                break;
            case '\x19': // Ctrl+Y
                Edit(() => Editor.Redo());
                break;
            default:
                if (!char.IsControl(symbol) || symbol == '\t')
                {
                    Edit(() => Editor.Insert(symbol.ToString()));
                }

                break;
        }
    }

    /// <returns>false, если копировать нечего или буфер занят другой программой.</returns>
    private static bool Copy(string text)
    {
        if (text.Length == 0)
        {
            return false;
        }

        try
        {
            System.Windows.Clipboard.SetText(text.ReplaceLineEndings());
            return true;
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            return false;
        }
    }

    private void Edit(Action action)
    {
        var before = Editor.Text;
        action();
        (_column, _reveal) = (null, true);
        if (Editor.Text != before)
        {
            Forget();
            changed();
        }
    }

    private void Climb(int direction, bool extend)
    {
        if (Layout() is not { } layout)
        {
            return;
        }

        var caret = layout.PlaceOf(Editor.Caret);
        _column ??= caret.X;
        var y = direction < 0 ? caret.Y - (caret.Height / 2f) : caret.Bottom + (caret.Height / 2f);
        Editor.MoveTo(y < 0f ? 0 : y > layout.Height ? Editor.Text.Length : layout.PositionAt(_column.Value, y), extend);
    }

    /// <summary>Начало или конец строки, какой её видно на экране.</summary>
    private int LineEdge(bool end)
    {
        if (Layout() is not { } layout)
        {
            return Editor.Caret;
        }

        var caret = layout.PlaceOf(Editor.Caret);
        var edge = layout.PositionAt(end ? 100_000f : -1f, caret.CenterY);
        return end && edge > Editor.Caret && layout.PlaceOf(edge).Y > caret.CenterY ? edge - 1 : edge; // строка продолжается ниже: остаёмся на этой
    }

    private Paragraph? Layout() => _width <= 0f ? null : _layout ??= Canvas.CreateParagraph(Editor.Text, TextSize, _width - 8f, plain: true);

    private Box CaretBox() => _layout!.PlaceOf(Editor.Caret);

    private void Forget()
    {
        _layout?.Dispose();
        _layout = null;
    }

    public void Dispose() => Forget();
}
