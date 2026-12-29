namespace LiquidShell.Core.Notes;

/// <summary>
/// Правка многострочного текста: курсор, выделение, отмена. О строках на экране ничего не знает,
/// переводы строк внутри — всегда «\n».
/// </summary>
public sealed class TextEditor
{
    /// <summary>Длиннее заметка не бывает: раскладка такого текста уже заметно задерживала бы набор.</summary>
    public const int Limit = 100_000;

    private const int Depth = 200;

    private readonly List<State> _undo = [];
    private readonly List<State> _redo = [];
    private bool _typing;

    private readonly record struct State(string Text, int Caret);

    public string Text { get; private set; } = "";

    public int Caret { get; private set; }

    /// <summary>Другой край выделения; совпадает с курсором, если ничего не выделено.</summary>
    public int Anchor { get; private set; }

    public (int Start, int Length) Selection => (Math.Min(Caret, Anchor), Math.Abs(Caret - Anchor));

    public string SelectedText => Text.Substring(Selection.Start, Selection.Length);

    /// <summary>Открывает другой текст: курсор в конце, отменять нечего.</summary>
    public void Load(string text)
    {
        Text = Clean(text);
        Caret = Anchor = Text.Length;
        _undo.Clear();
        _redo.Clear();
        _typing = false;
    }

    /// <summary>Вставляет текст вместо выделенного.</summary>
    public void Insert(string text)
    {
        text = Clean(text);
        var room = Limit - Text.Length + Selection.Length;
        if (text.Length > room)
        {
            text = text[..Math.Max(0, room)];
            if (text.Length > 0 && char.IsHighSurrogate(text[^1]))
            {
                text = text[..^1];
            }
        }

        if (text.Length == 0)
        {
            return;
        }

        // Набранное подряд слово отменяется целиком, а не по букве
        var continues = _typing && Selection.Length == 0 && text.Length <= 2 && !char.IsWhiteSpace(text[0]);
        Replace(Selection.Start, Selection.Length, text, remember: !continues);
        _typing = text.Length <= 2;
    }

    public void Backspace(bool word = false) => Erase(word ? WordStart(Caret) : Step(Caret, -1));

    public void Delete(bool word = false) => Erase(word ? WordEnd(Caret) : Step(Caret, 1));

    public string Cut()
    {
        var text = SelectedText;
        if (text.Length > 0)
        {
            Erase(Caret);
        }

        return text;
    }

    /// <summary>Ставит курсор.</summary>
    /// <param name="extend">Растягивать выделение от прежнего места.</param>
    public void MoveTo(int position, bool extend = false)
    {
        Caret = Math.Clamp(position, 0, Text.Length);
        if (Caret > 0 && Caret < Text.Length && char.IsLowSurrogate(Text[Caret]))
        {
            Caret--;
        }

        if (!extend)
        {
            Anchor = Caret;
        }

        _typing = false;
    }

    /// <summary>Шаг влево или вправо. Без Shift из выделения курсор выходит на его край.</summary>
    public void Move(int direction, bool word = false, bool extend = false) => MoveTo(
        !extend && Selection.Length > 0 && !word ? (direction < 0 ? Selection.Start : Selection.Start + Selection.Length)
            : word ? (direction < 0 ? WordStart(Caret) : WordEnd(Caret)) : Step(Caret, direction), extend);

    public void SelectAll() => (Anchor, Caret, _typing) = (0, Text.Length, false);

    public void SelectWord(int position)
    {
        position = Math.Clamp(position, 0, Text.Length);
        var (start, end) = (position, position);
        while (start > 0 && IsWord(Text[start - 1]))
        {
            start--;
        }

        while (end < Text.Length && IsWord(Text[end]))
        {
            end++;
        }

        (Anchor, Caret, _typing) = (start, end, false);
    }

    public bool Undo() => Swap(_undo, _redo);

    public bool Redo() => Swap(_redo, _undo);

    private bool Swap(List<State> from, List<State> to)
    {
        if (from.Count == 0)
        {
            return false;
        }

        to.Add(new State(Text, Caret));
        (Text, Caret) = (from[^1].Text, from[^1].Caret);
        from.RemoveAt(from.Count - 1);
        (Anchor, _typing) = (Caret, false);
        return true;
    }

    private void Erase(int to)
    {
        var (start, length) = Selection.Length > 0 ? Selection : (Math.Min(Caret, to), Math.Abs(Caret - to));
        if (length > 0)
        {
            Replace(start, length, "", remember: true);
            _typing = false;
        }
    }

    private void Replace(int start, int length, string text, bool remember)
    {
        if (remember)
        {
            _undo.Add(new State(Text, Caret));
            if (_undo.Count > Depth)
            {
                _undo.RemoveAt(0);
            }
        }

        _redo.Clear();
        Text = string.Concat(Text.AsSpan(0, start), text, Text.AsSpan(start + length));
        Caret = Anchor = start + text.Length;
    }

    /// <summary>Соседнее место: эмодзи и буквы из двух кодов не разрываются.</summary>
    private int Step(int from, int direction)
    {
        var to = Math.Clamp(from + direction, 0, Text.Length);
        return to > 0 && to < Text.Length && char.IsLowSurrogate(Text[to]) && char.IsHighSurrogate(Text[to - 1]) ? to + direction : to;
    }

    private int WordStart(int from)
    {
        while (from > 0 && !IsWord(Text[from - 1]))
        {
            from--;
        }

        while (from > 0 && IsWord(Text[from - 1]))
        {
            from--;
        }

        return from;
    }

    private int WordEnd(int from)
    {
        while (from < Text.Length && IsWord(Text[from]))
        {
            from++;
        }

        while (from < Text.Length && !IsWord(Text[from]))
        {
            from++;
        }

        return from;
    }

    private static bool IsWord(char symbol) => char.IsLetterOrDigit(symbol) || symbol == '_' || char.IsSurrogate(symbol);

    private static string Clean(string text) =>
        string.Concat(text.ReplaceLineEndings("\n").Where(symbol => !char.IsControl(symbol) || symbol is '\n' or '\t'));
}
