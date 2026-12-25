using System.Text.Json;
using System.Text.Json.Serialization;
using LiquidShell.Core.Safety;

namespace LiquidShell.Core.Agenda;

/// <summary>Дело или событие.</summary>
/// <param name="When">Срок; null — дело без срока.</param>
/// <param name="Reminded">О деле уже напомнили.</param>
public sealed record AgendaItem(string Id, string Text, DateTime? When, bool HasTime, AgendaRepeat Repeat = AgendaRepeat.None, bool Reminded = false)
{
    /// <summary>О деле без времени напоминаем утром этого дня.</summary>
    [JsonIgnore]
    public DateTime? RemindAt => HasTime ? When : When?.Date.AddHours(9);

    /// <summary>Срок прошёл, а дело не сделано.</summary>
    public bool IsLate(DateTime now) => When is { } when && (HasTime ? when < now : when.Date < now.Date);
}

/// <summary>Список дел. Хранится в одном файле и сразу записывается на диск.</summary>
public sealed class AgendaBook
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    private readonly string? _path;

    /// <param name="path">Файл списка; null — держать дела только в памяти.</param>
    public AgendaBook(string? path)
    {
        _path = path;
        Items = Load();
    }

    /// <summary>Дела по порядку: сначала ближайшие, в конце без срока.</summary>
    public IReadOnlyList<AgendaItem> Items { get; private set; }

    public AgendaItem Add(AgendaDraft draft)
    {
        var item = new AgendaItem(Guid.NewGuid().ToString("N"), draft.Text, draft.When, draft.HasTime, draft.Repeat);
        Save([.. Items, item]);
        return item;
    }

    public void Remove(string id) => Save(Items.Where(item => item.Id != id));

    /// <summary>Дело сделано: обычное исчезает, повторяющееся переходит на следующий раз.</summary>
    public void Complete(string id, DateTime now) => Save(Items
        .Where(item => item.Id != id || item.Repeat != AgendaRepeat.None)
        .Select(item => item.Id == id ? Next(item, now) : item));

    /// <summary>Дела, о которых пора напомнить. Каждое возвращается один раз.</summary>
    public IReadOnlyList<AgendaItem> TakeDue(DateTime now)
    {
        var due = Items.Where(item => !item.Reminded && item.RemindAt <= now).ToList();
        if (due.Count > 0)
        {
            Save(Items.Select(item => due.Contains(item) ? item with { Reminded = true } : item));
        }

        return due;
    }

    /// <summary>Дела одного дня.</summary>
    public IEnumerable<AgendaItem> On(DateTime day) => Items.Where(item => item.When?.Date == day.Date);

    private static AgendaItem Next(AgendaItem item, DateTime now)
    {
        var step = item.Repeat == AgendaRepeat.Daily ? 1 : 7;
        var when = item.When!.Value;
        do
        {
            when = when.AddDays(step);
        }
        while (when.Date < now.Date);

        return item with { When = when, Reminded = false };
    }

    private void Save(IEnumerable<AgendaItem> items)
    {
        Items = Sort(items);
        if (_path is not null)
        {
            AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(Items, Options));
        }
    }

    private static AgendaItem[] Sort(IEnumerable<AgendaItem> items) => [.. items.OrderBy(item => item.When ?? DateTime.MaxValue)];

    private AgendaItem[] Load()
    {
        if (_path is null)
        {
            return [];
        }

        try
        {
            return File.Exists(_path)
                ? Sort((JsonSerializer.Deserialize<AgendaItem[]>(File.ReadAllText(_path), Options) ?? [])
                    .Where(item => item is { Id.Length: > 0, Text.Length: > 0 } && (item.Repeat == AgendaRepeat.None || item.When is not null)))
                : [];
        }
        catch (JsonException)
        {
            File.Copy(_path, _path + ".bad", overwrite: true); // повреждённый список можно будет спасти вручную
            return [];
        }
    }
}
