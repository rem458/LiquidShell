namespace LiquidShell.Core.Settings;

/// <summary>Плитка Пункта управления.</summary>
public enum ControlTile
{
    Network,
    Bluetooth,
    Theme,
    Quiet,
    Media,
    Display,
    Sound,
    Devices,
    Load,
    Shot,
    Lock,
    Power,
    More,
}

/// <summary>Порядок плиток хранится одной строкой: «Network,-Theme,…». Минус значит, что плитка убрана.</summary>
public static class ControlTiles
{
    /// <summary>Сколько столбцов в строке плиток.</summary>
    public const int Columns = 4;

    /// <summary>Все плитки в выбранном порядке. Незнакомые имена пропускаются, недостающие плитки встают в конец.</summary>
    public static IReadOnlyList<(ControlTile Tile, bool Shown)> Parse(string? text)
    {
        var result = new List<(ControlTile Tile, bool Shown)>();
        foreach (var part in (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Enum.TryParse<ControlTile>(part.TrimStart('-'), out var tile) && Enum.IsDefined(tile) && result.All(item => item.Tile != tile))
            {
                result.Add((tile, !part.StartsWith('-') || !CanHide(tile)));
            }
        }

        result.AddRange(Enum.GetValues<ControlTile>().Where(tile => result.All(item => item.Tile != tile)).Select(tile => (tile, true)).ToList());
        return result;
    }

    public static string Format(IEnumerable<(ControlTile Tile, bool Shown)> tiles) =>
        string.Join(',', tiles.Select(item => (item.Shown ? "" : "-") + item.Tile));

    /// <summary>В меню «Ещё» лежит сама перестановка плиток: без него её было бы не найти.</summary>
    public static bool CanHide(ControlTile tile) => tile != ControlTile.More;

    /// <summary>Ширина плитки в столбцах.</summary>
    public static int WidthOf(ControlTile tile) => tile switch
    {
        ControlTile.Network or ControlTile.Bluetooth or ControlTile.Theme or ControlTile.Quiet => 2,
        ControlTile.Shot or ControlTile.Lock or ControlTile.Power or ControlTile.More => 1,
        _ => Columns,
    };

    /// <summary>
    /// Ставит плитку на место другой. Та сдвигается туда, откуда плитка пришла: вперёд или назад.
    /// </summary>
    public static IReadOnlyList<(ControlTile Tile, bool Shown)> Move(IReadOnlyList<(ControlTile Tile, bool Shown)> tiles, ControlTile tile, ControlTile place)
    {
        var result = tiles.ToList();
        var (from, to) = (result.FindIndex(item => item.Tile == tile), result.FindIndex(item => item.Tile == place));
        var moved = result[from];
        result.RemoveAt(from);
        result.Insert(to, moved);
        return result;
    }
}
