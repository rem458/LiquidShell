using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using LiquidShell.Core.Settings;
using LiquidShell.Native.Devices;
using LiquidShell.Native.Shell;
using LiquidShell.Native.Windows;
using Vortice.Mathematics;

namespace LiquidShell.App.Shell;

/// <summary>Значок, подготовленный к показу. Заполняющий весь квадрат значок не нуждается в плитке.</summary>
internal sealed record AppIcon(Pixels Image, bool FillsTile);

/// <summary>Программа и её открытые окна, начиная с верхнего.</summary>
internal sealed record RunningApp(InstalledApp App, IReadOnlyList<TaskWindow> Windows);

/// <summary>
/// Установленные и запущенные программы. Всё медленное выполняется в фоне,
/// свойства читаются в потоке оболочки.
/// </summary>
internal sealed class AppRegistry(ShellHost host)
{
    private const int IconSize = 128;
    private const float TileRadius = 0.2237f; // доля стороны, как у значков macOS

    private readonly Dictionary<string, AppIcon?> _icons = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<(nint Window, int Process), InstalledApp> _owners = new();
    private readonly SemaphoreSlim _iconGate = new(4);
    private Lookup _lookup = new([]);
    private bool _refreshing;
    private bool _refreshAgain;

    public IReadOnlyList<InstalledApp> Installed => _lookup.Apps;

    public IReadOnlyList<RunningApp> Running { get; private set; } = [];

    /// <summary>Сколько значков ещё загружается.</summary>
    public int PendingIcons { get; private set; }

    /// <summary>Изменился список программ, окон или загрузился значок.</summary>
    public event Action? Changed;

    public void Load() => host.Background(AppCatalog.Load, apps =>
    {
        _lookup = new Lookup(apps);
        _owners.Clear();
        Changed?.Invoke();
        Refresh();
    });

    public InstalledApp? Find(string id) => _lookup.ById.GetValueOrDefault(id)
        ?? (Path.IsPathRooted(id) && File.Exists(id) ? new InstalledApp(id, Path.GetFileNameWithoutExtension(id), id) : null);

    /// <summary>
    /// Под каким именем файл программы или ярлык встанет в Dock. Известная программа получает своё обычное имя:
    /// тогда её открытые окна собираются под тем же значком, а не под вторым.
    /// </summary>
    public string IdOf(string file)
    {
        var target = file;
        if (Path.GetExtension(file).Equals(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            // Ярлык с параметрами запускает программу по-своему: его нельзя заменить самой программой
            if (Shortcut.Read(file) is not { Arguments.Length: 0 } link || !link.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(link.Target))
            {
                return file;
            }

            target = link.Target;
        }

        return target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? _lookup.FindByPath(target)?.Id ?? target : file;
    }

    /// <summary>Перечитывает открытые окна. Частые вызовы сливаются в один.</summary>
    public void Refresh()
    {
        if (_refreshing)
        {
            _refreshAgain = true;
            return;
        }

        _refreshing = true;
        var lookup = _lookup;
        host.Background(() => ReadRunning(lookup), running =>
        {
            _refreshing = false;
            var changed = running.Count != Running.Count
                || !running.Zip(Running).All(pair => pair.First.App == pair.Second.App
                    && pair.First.Windows.SequenceEqual(pair.Second.Windows));
            Running = running;
            if (changed)
            {
                Changed?.Invoke();
            }

            if (_refreshAgain)
            {
                _refreshAgain = false;
                Refresh();
            }
        },
        () => _refreshing = false);
    }

    /// <summary>Подставляет открытые программы: нужно для снимков в тестах.</summary>
    internal void SetSample(IReadOnlyList<RunningApp> running)
    {
        Running = running;
        Changed?.Invoke();
    }

    /// <summary>
    /// Открытые окна прямо сейчас, не дожидаясь фонового опроса. Занимает пару миллисекунд:
    /// программы знакомых окон уже определены.
    /// </summary>
    public IReadOnlyList<RunningApp> ReadNow() => ReadRunning(_lookup);

    /// <summary>Программа, которой принадлежит окно.</summary>
    public InstalledApp? OwnerOf(nint window) =>
        Running.FirstOrDefault(app => app.Windows.Any(item => item.Handle == window))?.App;

    /// <summary>Значок программы или null, пока он загружается.</summary>
    public AppIcon? Icon(string location)
    {
        if (_icons.TryGetValue(location, out var icon))
        {
            return icon;
        }

        _icons[location] = null;
        PendingIcons++;
        host.Background(
            () =>
            {
                _iconGate.Wait();
                try
                {
                    return AppCatalog.LoadIcon(location, IconSize) is { } image ? Prepare(image) : null;
                }
                finally
                {
                    _iconGate.Release();
                }
            },
            loaded =>
            {
                PendingIcons--;
                _icons[location] = loaded;
                Changed?.Invoke();
            },
            () => PendingIcons--);
        return null;
    }

    private const float SmallIcon = 30f;

    private readonly Dictionary<(AppIcon Icon, Color4 Color), Pixels> _masks = [];
    private readonly Dictionary<AppIcon, bool> _darkIcons = [];

    private LookSettings Look => host.Settings.Shell.Look;

    private bool HasOwnArt => host.Settings.Shell.UniformIcons && Look.SystemIcons;

    /// <summary>Рисует значок в едином стиле: одинаковая скруглённая плитка для всех программ.</summary>
    public void DrawIcon(Canvas canvas, InstalledApp app, Box box, float opacity = 1f)
    {
        if (!HasOwnArt || !IconArt.Draw(canvas, app, TileOf(box), Look.IconStyle, host.Theme, opacity))
        {
            DrawIcon(canvas, Icon(app.IconFile ?? app.Location), app.Name, box, opacity);
        }
    }

    /// <summary>Папка в том же стиле, что и значки.</summary>
    public void DrawFolder(Canvas canvas, string path, string name, Box box)
    {
        if (HasOwnArt)
        {
            IconArt.DrawFolder(canvas, box, Look.IconStyle, host.Theme, IconArt.FolderGlyph(path));
        }
        else
        {
            DrawIcon(canvas, Icon(path), name, box);
        }
    }

    /// <summary>Пустая плитка в стиле значков: на ней рисуют Launchpad и корзина.</summary>
    /// <returns>Место плитки и цвет знака на ней.</returns>
    public (Box Tile, Color4 Symbol) DrawPlate(Canvas canvas, Box box, int color)
    {
        var plate = IconArt.Plate(host.Settings.Shell.UniformIcons ? Look.IconStyle : IconStyle.Color, host.Theme, color, color);
        var tile = box.Inset(box.Width * 0.04f, box.Height * 0.04f);
        IconArt.DrawPlate(canvas, tile, plate);
        return (tile, plate.Symbol);
    }

    // Поля вокруг плитки такие же, как у системных значков macOS
    private Box TileOf(Box box) => host.Settings.Shell.UniformIcons ? box.Inset(box.Width * 0.04f, box.Height * 0.04f) : box;

    public void DrawIcon(Canvas canvas, AppIcon? icon, string name, Box box, float opacity = 1f)
    {
        var tile = TileOf(box);
        var radius = tile.Width * TileRadius;
        if (icon is null)
        {
            canvas.Fill(tile, radius, host.Theme.Control);
            var letter = name.Length > 0 ? name[..1].ToUpperInvariant() : "";
            canvas.Text(letter, tile, tile.Height * 0.42f, host.Theme.Secondary, align: Align.Center);
            return;
        }

        if (!host.Settings.Shell.UniformIcons)
        {
            canvas.Image(icon.Image, box, opacity);
        }
        else if (Look.IconStyle is IconStyle.Clear or IconStyle.Tinted)
        {
            var plate = IconArt.Plate(Look.IconStyle, host.Theme, 0xF3F3F5, 0xF3F3F5);
            IconArt.DrawPlate(canvas, tile, plate, opacity);
            canvas.Image(MaskOf(icon, plate.Symbol), icon.FillsTile ? tile : tile.Inset(tile.Width * 0.13f, tile.Height * 0.13f), opacity);
        }
        else if (icon.FillsTile || box.Width < SmallIcon)
        {
            // На мелком значке белая плитка съедала бы половину рисунка

            canvas.Image(icon.Image, tile, opacity);
        }
        else
        {
            // Чёрный рисунок остаётся на светлой плитке и в тёмном стиле
            var style = Look.IconStyle == IconStyle.Dark && !IsDark(icon) ? IconStyle.Dark : IconStyle.Color;
            IconArt.DrawPlate(canvas, tile, IconArt.Plate(style, host.Theme, 0xF9F9FB, 0xEDEDF0), opacity);
            canvas.Image(icon.Image, tile.Inset(tile.Width * 0.11f, tile.Height * 0.11f), opacity);
        }
    }

    private bool IsDark(AppIcon icon)
    {
        if (!_darkIcons.TryGetValue(icon, out var isDark))
        {
            _darkIcons[icon] = isDark = IconArt.IsDark(icon.Image);
        }

        return isDark;
    }

    private Pixels MaskOf(AppIcon icon, Color4 color)
    {
        if (!_masks.TryGetValue((icon, color), out var mask))
        {
            // Цвет выделения сменился: рисунки прежнего цвета больше не нужны
            foreach (var old in _masks.Keys.Where(key => key.Color != color).ToList())
            {
                host.Canvas.Forget(_masks[old]);
                _masks.Remove(old);
            }

            _masks[(icon, color)] = mask = IconArt.Mask(icon, color);
        }

        return mask;
    }


    private List<RunningApp> ReadRunning(Lookup lookup)
    {
        var windows = WindowActions.TaskWindows();
        var groups = new List<(InstalledApp App, List<TaskWindow> Windows)>();
        foreach (var window in windows)
        {
            var app = _owners.GetOrAdd((window.Handle, window.ProcessId), _ => Resolve(window, lookup));
            var group = groups.Find(item => string.Equals(item.App.Id, app.Id, StringComparison.OrdinalIgnoreCase));
            if (group.App is null)
            {
                groups.Add((app, [window]));
            }
            else
            {
                group.Windows.Add(window);
            }
        }

        foreach (var key in _owners.Keys)
        {
            if (!windows.Any(window => window.Handle == key.Window))
            {
                _owners.TryRemove(key, out _);
            }
        }

        return [.. groups.Select(group => new RunningApp(group.App, group.Windows))];
    }

    private static InstalledApp Resolve(TaskWindow window, Lookup lookup)
    {
        var id = AppCatalog.WindowAppId(window.Handle) ?? ProcessPath.GetPackagedId(window.ProcessId);
        if (id is not null && lookup.ById.TryGetValue(id, out var byId))
        {
            return byId;
        }

        var path = ProcessPath.Get(window.ProcessId);
        if (path is null)
        {
            return new InstalledApp(id ?? window.Title, window.Title, null);
        }

        if (lookup.FindByPath(path) is { } byTarget)
        {
            return byTarget;
        }

        var name = File.Exists(path) ? FileVersionInfo.GetVersionInfo(path).FileDescription : null;
        return new InstalledApp(path, string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(path) : name, path);
    }

    /// <summary>
    /// Обрезает прозрачные поля и определяет, заполняет ли значок весь квадрат.
    /// Такому значку скругляются углы, остальные ставятся на плитку.
    /// </summary>
    internal static AppIcon? Prepare(IconImage icon)
    {
        var (left, top, right, bottom) = (icon.Width, icon.Height, -1, -1);
        for (var y = 0; y < icon.Height; y++)
        {
            for (var x = 0; x < icon.Width; x++)
            {
                if (icon.Pixels[(((y * icon.Width) + x) * 4) + 3] > 12)
                {
                    (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
                }
            }
        }

        if (right < 0)
        {
            return null;
        }

        var side = Math.Max(right - left, bottom - top) + 1;
        var data = new byte[side * side * 4];
        var offsetX = (side - (right - left + 1)) / 2;
        var offsetY = (side - (bottom - top + 1)) / 2;
        for (var y = top; y <= bottom; y++)
        {
            Array.Copy(
                icon.Pixels, ((y * icon.Width) + left) * 4,
                data, (((y - top + offsetY) * side) + offsetX) * 4, (right - left + 1) * 4);
        }

        // Точки чуть внутри скруглённых углов: у заполненного квадрата они непрозрачны
        var near = (int)(side * 0.09f);
        var far = side - 1 - near;
        var fills = Opaque(near, near) && Opaque(far, near) && Opaque(near, far) && Opaque(far, far)
            && Opaque(side / 2, 1) && Opaque(side / 2, side - 2) && Opaque(1, side / 2) && Opaque(side - 2, side / 2);
        if (fills)
        {
            RoundCorners(data, side);
        }

        return new AppIcon(new Pixels(side, side, data), fills);

        bool Opaque(int x, int y) => data[(((y * side) + x) * 4) + 3] > 230;
    }

    private static void RoundCorners(byte[] data, int side)
    {
        var radius = side * TileRadius;
        var half = side / 2f;
        for (var y = 0; y < side; y++)
        {
            for (var x = 0; x < side; x++)
            {
                var qx = Math.Abs(x + 0.5f - half) - half + radius;
                var qy = Math.Abs(y + 0.5f - half) - half + radius;
                if (qx <= 0 || qy <= 0)
                {
                    continue;
                }

                var cover = Math.Clamp(radius - MathF.Sqrt((qx * qx) + (qy * qy)) + 0.5f, 0f, 1f);
                for (var channel = 0; channel < 4; channel++)
                {
                    var at = (((y * side) + x) * 4) + channel;
                    data[at] = (byte)(data[at] * cover);
                }
            }
        }
    }

    private sealed class Lookup
    {
        public Lookup(IReadOnlyList<InstalledApp> apps)
        {
            Apps = apps;
            foreach (var app in apps)
            {
                ById.TryAdd(app.Id, app);
                if (app.Target is not null)
                {
                    ByTarget.TryAdd(app.Target, app);
                }
            }
        }

        public IReadOnlyList<InstalledApp> Apps { get; }

        public Dictionary<string, InstalledApp> ById { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, InstalledApp> ByTarget { get; } = new(StringComparer.OrdinalIgnoreCase);

        public InstalledApp? FindByPath(string path)
        {
            var file = Path.GetFileName(path);
            if (file.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase))
            {
                return ById.GetValueOrDefault("Microsoft.Windows.Explorer");
            }

            if (ByTarget.TryGetValue(path, out var exact))
            {
                return exact;
            }

            // Discord, Slack и подобные запускаются из вложенной папки с номером версии: app-1.2.3
            var folder = Path.GetDirectoryName(path);
            return folder is not null && Path.GetFileName(folder).StartsWith("app-", StringComparison.OrdinalIgnoreCase)
                ? ByTarget.GetValueOrDefault(Path.Combine(Path.GetDirectoryName(folder)!, file))
                : null;
        }
    }
}
