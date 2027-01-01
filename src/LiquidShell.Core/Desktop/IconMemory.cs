using System.Text.Json;
using LiquidShell.Core.Safety;

namespace LiquidShell.Core.Desktop;

/// <summary>Место для значков на основном мониторе, физические пиксели.</summary>
/// <param name="Screen">Какие подключены мониторы и какого размера сетка: для каждого сочетания своя расстановка.</param>
/// <param name="Left">Край места, не занятого панелями.</param>
/// <param name="StepX">Расстояние между соседними значками.</param>
public readonly record struct DesktopPlace(string Screen, int Left, int Top, int Width, int Height, int StepX, int StepY);

/// <summary>Место значка на экране, физические пиксели.</summary>
/// <param name="Away">Значок стоит на другом мониторе: наши панели его не сдвигают.</param>
public sealed record IconSpot(string Name, int X, int Y, bool Away = false);

/// <summary>
/// Помнит, как пользователь расставил значки рабочего стола. Windows хранит отдельную расстановку для каждого
/// размера свободного места: панель заняла край — и вместо привычной может появиться давно забытая.
/// Места считаются от угла свободной части экрана, поэтому сдвиг всех значков вместе с ней перестановкой не считается.
/// </summary>
public sealed class IconMemory
{
    private const int Limit = 6;

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly string? _path;
    private readonly List<(string Screen, Dictionary<string, IconSpot> Icons)> _screens = []; // последний — самый свежий
    private Dictionary<string, IconSpot> _shown = [];

    /// <param name="path">Файл с расстановками; null — держать их только в памяти.</param>
    public IconMemory(string? path)
    {
        _path = path;
        Load();
    }

    /// <summary>Программа закрыта и вернула значки: всё, что изменилось после этого, сделал пользователь.</summary>
    public bool Closed { get; private set; }

    public bool IsEmpty => _screens.Count == 0;

    public bool Knows(DesktopPlace place) => Find(place) is not null;

    /// <summary>Запоминает расстановку: её сделал пользователь.</summary>
    /// <returns>false, если ничего не изменилось.</returns>
    public bool Record(DesktopPlace place, IReadOnlyList<IconSpot> icons)
    {
        if (icons.Count == 0)
        {
            return false; // Проводник ещё не показал значки
        }

        var changed = false;
        var wishes = Find(place);
        if (wishes is null)
        {
            _screens.Add((place.Screen, wishes = []));
            _screens.RemoveRange(0, Math.Max(0, _screens.Count - Limit));
        }

        var seen = Relative(place, icons);
        foreach (var (name, spot) in seen)
        {
            // Значку не хватило места, и мы поставили его рядом: помним, где он стоял на самом деле
            if (!wishes.TryGetValue(name, out var wish) || (wish != spot && !(_shown.TryGetValue(name, out var was) && was == spot)))
            {
                wishes[name] = spot;
                changed = true;
            }
        }

        foreach (var name in wishes.Keys.Where(name => !seen.ContainsKey(name)).ToArray())
        {
            wishes.Remove(name);
            changed = true;
        }

        _shown = seen;
        return changed;
    }

    /// <summary>Значки только что расставили мы сами.</summary>
    public void Accept(DesktopPlace place, IReadOnlyList<IconSpot> icons) => _shown = Relative(place, icons);

    /// <summary>Сколько значков сдвинулось с тех пор, как мы смотрели на них в последний раз.</summary>
    public int Strayed(DesktopPlace place, IReadOnlyList<IconSpot> icons) =>
        Relative(place, icons).Count(item => _shown.TryGetValue(item.Key, out var was) && was != item.Value);

    /// <summary>Какие значки и куда переставить, чтобы вернуть расстановку пользователя.</summary>
    /// <returns>Новые места на экране. Незнакомые значки остаются, где были, если не мешают.</returns>
    public IReadOnlyList<IconSpot> Plan(DesktopPlace place, IReadOnlyList<IconSpot> icons)
    {
        if (Find(place) is not { } wishes || place.StepX <= 0 || place.StepY <= 0)
        {
            return [];
        }

        var now = Relative(place, icons);
        var target = new Dictionary<string, IconSpot>();
        List<IconSpot> homeless = [];
        foreach (var (name, spot) in now.OrderBy(item => wishes.ContainsKey(item.Key) ? 0 : 1))
        {
            var known = wishes.TryGetValue(name, out var wish);
            wish ??= spot;
            if (wish.Away || (Fits(place, wish) && (known || IsFree(wish))))
            {
                target[name] = wish;
            }
            else
            {
                homeless.Add(wish);
            }
        }

        var corner = target.Values.FirstOrDefault(spot => !spot.Away) ?? new IconSpot("", 0, 0);
        foreach (var spot in homeless)
        {
            target[spot.Name] = Cells().Where(IsFree).MinBy(cell => Distance(cell, spot)) is { } cell ? cell with { Name = spot.Name } : now[spot.Name];
        }

        return [.. target.Values.Where(spot => spot != now[spot.Name]).Select(spot => spot.Away ? spot : spot with { X = spot.X + place.Left, Y = spot.Y + place.Top })];

        bool IsFree(IconSpot spot) => !target.Values.Any(other =>
            !other.Away && Math.Abs(other.X - spot.X) * 2 < place.StepX && Math.Abs(other.Y - spot.Y) * 2 < place.StepY);

        double Distance(IconSpot cell, IconSpot spot)
        {
            var (x, y) = ((cell.X - spot.X) / (double)place.StepX, (cell.Y - spot.Y) / (double)place.StepY);
            return (x * x) + (y * y);
        }

        IEnumerable<IconSpot> Cells()
        {
            for (var x = corner.X % place.StepX; Fits(place, new("", x, 0)); x += place.StepX)
            {
                for (var y = corner.Y % place.StepY; Fits(place, new("", x, y)); y += place.StepY)
                {
                    yield return new("", x, y);
                }
            }
        }
    }

    /// <summary>Записывает расстановки на диск.</summary>
    /// <param name="closed">См. <see cref="Closed"/>.</param>
    public void Save(bool closed = false)
    {
        Closed = closed;
        if (_path is not null)
        {
            AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(new Stored(closed, [.. _screens.Select(item => new Saved(item.Screen, [.. item.Icons.Values]))]), Options));
        }
    }

    /// <summary>Крайний столбец может немного выходить за экран: Windows тоже так ставит.</summary>
    private static bool Fits(DesktopPlace place, IconSpot spot) =>
        spot.X >= 0 && spot.Y >= 0 && spot.X + (place.StepX * 0.65) <= place.Width && spot.Y + (place.StepY * 0.9) <= place.Height;

    private static Dictionary<string, IconSpot> Relative(DesktopPlace place, IReadOnlyList<IconSpot> icons)
    {
        var result = new Dictionary<string, IconSpot>();
        foreach (var icon in icons)
        {
            result[icon.Name] = icon.Away ? icon : icon with { X = icon.X - place.Left, Y = icon.Y - place.Top };
        }

        return result;
    }

    private Dictionary<string, IconSpot>? Find(DesktopPlace place) => _screens.Find(item => item.Screen == place.Screen).Icons;

    private void Load()
    {
        if (_path is null || !File.Exists(_path))
        {
            return;
        }

        try
        {
            if (JsonSerializer.Deserialize<Stored>(File.ReadAllText(_path), Options) is { Screens: not null } stored)
            {
                Closed = stored.Closed;
                foreach (var saved in stored.Screens.Where(item => item is { Screen: not null, Icons: not null }).TakeLast(Limit))
                {
                    var icons = new Dictionary<string, IconSpot>();
                    foreach (var icon in saved.Icons.Where(icon => icon is { Name: not null }))
                    {
                        icons[icon.Name] = icon;
                    }

                    _screens.Add((saved.Screen, icons));
                }
            }
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            _screens.Clear(); // расстановка запомнится заново
        }
    }

    private sealed record Saved(string Screen, IconSpot[] Icons);

    private sealed record Stored(bool Closed, Saved[] Screens);
}
