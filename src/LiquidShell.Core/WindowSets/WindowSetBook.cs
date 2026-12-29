using System.Text.Json;
using LiquidShell.Core.Safety;

namespace LiquidShell.Core.WindowSets;

/// <summary>Место на рабочем столе, физические пиксели.</summary>
public readonly record struct WindowPlace(int Left, int Top, int Width, int Height);

/// <summary>Запомненное окно.</summary>
/// <param name="App">Идентификатор программы в списке установленных или путь к ней.</param>
/// <param name="Folder">Папка, открытая в окне Проводника.</param>
public sealed record SavedWindow(string App, string Name, WindowPlace Place, bool Maximized = false, bool Minimized = false, string? Folder = null);

/// <summary>Набор окон: что открыто и где стоит. Окна идут начиная с верхнего.</summary>
public sealed record WindowSet(string Name, WindowPlace Screen, IReadOnlyList<SavedWindow> Windows);

/// <summary>Открытое сейчас окно.</summary>
public readonly record struct OpenWindow(nint Handle, string App, string? Folder = null);

/// <summary>Наборы окон в одном файле.</summary>
public sealed class WindowSetBook
{
    public const int NameLimit = 40;

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly string? _path;

    /// <param name="path">Файл наборов; null — держать их только в памяти.</param>
    public WindowSetBook(string? path)
    {
        _path = path;
        Items = Load();
    }

    public IReadOnlyList<WindowSet> Items { get; private set; }

    public WindowSet? Find(string name) => Items.FirstOrDefault(set => Same(set.Name, name));

    /// <summary>Записывает набор. Прежний с таким же названием заменяется и остаётся на своём месте.</summary>
    public void Set(WindowSet set)
    {
        var known = Find(set.Name) is not null;
        Save(known ? Items.Select(item => Same(item.Name, set.Name) ? set : item) : [.. Items, set]);
    }

    public void Remove(string name) => Save(Items.Where(set => !Same(set.Name, name)));

    private static bool Same(string first, string second) => string.Equals(first, second, StringComparison.CurrentCultureIgnoreCase);

    private void Save(IEnumerable<WindowSet> sets)
    {
        Items = [.. sets];
        if (_path is not null)
        {
            AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(Items, Options));
        }
    }

    private WindowSet[] Load()
    {
        if (_path is null || !File.Exists(_path))
        {
            return [];
        }

        try
        {
            return [.. (JsonSerializer.Deserialize<WindowSet[]>(File.ReadAllText(_path), Options) ?? [])
                .Where(set => set is { Name.Length: > 0, Windows.Count: > 0 } && set.Windows.All(window => window is { App.Length: > 0, Name: not null }))];
        }
        catch (JsonException)
        {
            File.Copy(_path, _path + ".bad", overwrite: true);
            return [];
        }
    }
}

/// <summary>Что сделать, чтобы набор встал на место.</summary>
/// <param name="Found">Окна, которые уже открыты: их осталось только поставить.</param>
/// <param name="Missing">Окна, которых нет.</param>
public sealed record WindowPlan(IReadOnlyList<(nint Handle, SavedWindow Window)> Found, IReadOnlyList<SavedWindow> Missing)
{
    /// <summary>
    /// Подбирает открытые окна к запомненным: папки — по пути, остальные — по программе в порядке перекрытия.
    /// </summary>
    public static WindowPlan Create(IEnumerable<SavedWindow> saved, IEnumerable<OpenWindow> open)
    {
        var rest = open.ToList();
        var waiting = saved.ToList();
        List<(nint, SavedWindow)> found = [];
        Take((window, item) => window.Folder is not null && Same(window.Folder, item.Folder));
        Take((window, item) => window.Folder is null && Same(window.App, item.App));
        return new WindowPlan(found, waiting);

        void Take(Func<SavedWindow, OpenWindow, bool> fits)
        {
            foreach (var window in waiting.ToArray())
            {
                var index = rest.FindIndex(item => fits(window, item));
                if (index >= 0)
                {
                    found.Add((rest[index].Handle, window));
                    rest.RemoveAt(index);
                    waiting.Remove(window);
                }
            }
        }
    }

    /// <summary>Что запустить: программу — один раз, даже если окон у неё было несколько; каждую папку — отдельно.</summary>
    public static IReadOnlyList<SavedWindow> Launches(IReadOnlyList<SavedWindow> missing, IEnumerable<OpenWindow> open)
    {
        var running = open.Select(window => window.App).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. missing.Where(window => window.Folder is not null || running.Add(window.App))];
    }

    /// <summary>Место окна на экране другого размера. Окно остаётся целиком видимым.</summary>
    public static WindowPlace Fit(WindowPlace place, WindowPlace from, WindowPlace to)
    {
        if (from == to || from.Width <= 0 || from.Height <= 0)
        {
            return place;
        }

        var (x, y) = (to.Width / (double)from.Width, to.Height / (double)from.Height);
        var width = Math.Min(to.Width, (int)Math.Round(place.Width * x));
        var height = Math.Min(to.Height, (int)Math.Round(place.Height * y));
        return new WindowPlace(
            Math.Clamp(to.Left + (int)Math.Round((place.Left - from.Left) * x), to.Left, to.Left + to.Width - width),
            Math.Clamp(to.Top + (int)Math.Round((place.Top - from.Top) * y), to.Top, to.Top + to.Height - height), width, height);
    }

    private static bool Same(string? first, string? second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Просьба запомнить открытые окна: «запомнить окна как учёба».</summary>
public static class WindowSetQuery
{
    private static readonly string[] Starts = ["запомнить окна как", "запомни окна как", "запомнить окна", "запомни окна", "save windows as", "save windows", "remember windows as", "remember windows"];

    public static bool IsRequest(string query) => Starts.Any(start => query.Trim().StartsWith(start, StringComparison.CurrentCultureIgnoreCase));

    /// <returns>Название набора, пустая строка, если его ещё не написали, или null, если фраза не о том.</returns>
    public static string? Parse(string query)
    {
        var text = query.Trim();
        if (Starts.FirstOrDefault(start => text.StartsWith(start, StringComparison.CurrentCultureIgnoreCase)) is not { } found)
        {
            return null;
        }

        var name = text[found.Length..].Trim().Trim('«', '»', '"').Trim();
        name = name.Length > WindowSetBook.NameLimit ? name[..WindowSetBook.NameLimit].Trim() : name;
        return name.Length == 0 ? "" : char.ToUpper(name[0], Lang.Culture) + name[1..];
    }
}
