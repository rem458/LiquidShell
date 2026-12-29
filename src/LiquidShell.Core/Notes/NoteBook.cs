using System.Text.Json;
using System.Text.Json.Serialization;
using LiquidShell.Core.Safety;

namespace LiquidShell.Core.Notes;

/// <summary>Заметка. Первая непустая строка служит названием.</summary>
public sealed record Note(string Id, string Text, DateTime Edited)
{
    [JsonIgnore]
    public string Title => Lines().FirstOrDefault() ?? "";

    /// <summary>Вторая непустая строка: видна в списке под названием.</summary>
    [JsonIgnore]
    public string Details => Lines().Skip(1).FirstOrDefault() ?? "";

    private IEnumerable<string> Lines() => Text.Split('\n', 40).Select(line => line.Trim()).Where(line => line.Length > 0).Select(line => line.Length > 120 ? line[..120] : line);
}

/// <summary>Заметки в одном файле. Каждое изменение сразу записывается на диск.</summary>
public sealed class NoteBook
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly string? _path;
    private Note? _removed;

    /// <param name="path">Файл заметок; null — держать их только в памяти.</param>
    public NoteBook(string? path)
    {
        _path = path;
        Items = Load();
    }

    /// <summary>Сначала те, что меняли последними.</summary>
    public IReadOnlyList<Note> Items { get; private set; }

    /// <summary>Удалённую заметку ещё можно вернуть.</summary>
    public bool CanRestore => _removed is not null;

    public Note Add(string text, DateTime now)
    {
        var note = new Note(Guid.NewGuid().ToString("N"), text, now);
        Save([note, .. Items]);
        return note;
    }

    public Note? Find(string? id) => Items.FirstOrDefault(note => note.Id == id);

    /// <summary>Меняет текст. Место в списке сохраняется до <see cref="Sort"/>, чтобы строки не прыгали под рукой.</summary>
    public void Change(string id, string text, DateTime now)
    {
        if (Find(id) is { } note && note.Text != text)
        {
            Save(Items.Select(item => item.Id == id ? item with { Text = text, Edited = now } : item));
        }
    }

    public void Remove(string id)
    {
        if (Find(id) is { } note)
        {
            _removed = note.Title.Length > 0 ? note : _removed;
            Save(Items.Where(item => item.Id != id));
        }
    }

    /// <summary>Возвращает последнюю удалённую заметку.</summary>
    public Note? Restore()
    {
        if (_removed is not { } note)
        {
            return null;
        }

        _removed = null;
        Save([note, .. Items]);
        return note;
    }

    /// <summary>Убирает пустые заметки и ставит свежие вперёд.</summary>
    public void Sort()
    {
        Note[] sorted = [.. Items.Where(note => note.Title.Length > 0).OrderByDescending(note => note.Edited)];
        if (!sorted.SequenceEqual(Items))
        {
            Save(sorted);
        }
    }

    /// <summary>Заметки, где встречаются все слова запроса; совпадения в названии впереди.</summary>
    public IReadOnlyList<Note> Search(string query)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? [] :
        [
            .. Items.Where(note => note.Title.Length > 0 && words.All(word => note.Text.Contains(word, StringComparison.CurrentCultureIgnoreCase)))
                .OrderByDescending(note => words.All(word => note.Title.Contains(word, StringComparison.CurrentCultureIgnoreCase))),
        ];
    }

    private void Save(IEnumerable<Note> notes)
    {
        Items = [.. notes];
        if (_path is not null)
        {
            AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(Items, Options));
        }
    }

    private Note[] Load()
    {
        if (_path is null || !File.Exists(_path))
        {
            return [];
        }

        try
        {
            return [.. (JsonSerializer.Deserialize<Note[]>(File.ReadAllText(_path), Options) ?? []).Where(note => note is { Id.Length: > 0, Text.Length: > 0 })];
        }
        catch (JsonException)
        {
            File.Copy(_path, _path + ".bad", overwrite: true); // повреждённый файл можно будет спасти вручную
            return [];
        }
    }
}

/// <summary>Просьба записать заметку прямо из поиска: «заметка купить молоко».</summary>
public static class NoteQuery
{
    private static readonly string[] Words = ["заметка", "записать", "note"];

    /// <returns>Текст заметки или null, если фраза не о ней.</returns>
    public static string? Parse(string query)
    {
        var text = query.Trim();
        foreach (var word in Words)
        {
            if (text.Length > word.Length + 1 && text.StartsWith(word, StringComparison.CurrentCultureIgnoreCase) && text[word.Length] is ' ' or ':'
                && text[(word.Length + 1)..].Trim() is { Length: > 1 } note)
            {
                return char.ToUpper(note[0], Lang.Culture) + note[1..];
            }
        }

        return null;
    }
}
