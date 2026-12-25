using System.IO;
using System.Numerics;
using LiquidShell.Core.Animation;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Shell;
using LiquidShell.Native.Windows;
using Vortice.DirectWrite;

namespace LiquidShell.App.Shell;

/// <summary>
/// Dock: закреплённые и запущенные программы, корзина. Значки плавно увеличиваются
/// под курсором, точка под значком означает, что программа открыта. Над значком открытой программы
/// появляются миниатюры её окон, а папки, корзина и программы принимают файлы, которые на них несут.
/// Программа, ярлык или папка, которые отпустили над значками, остаются в Dock.
/// </summary>
internal sealed class Dock : GlassPanel
{
    private const float Gap = 6f;
    private const float Padding = 8f;
    private const float Margin = 8f;
    private const float SeparatorWidth = 13f;
    private const float LabelSpace = 42f;
    private const double PeekStep = 0.05;
    private const double PeekDelay = 0.4; // меньше — миниатюры мелькали бы, когда курсор просто идёт вдоль Dock
    private const double PeekGrace = 0.3; // столько курсор может идти от значка к миниатюрам
    private const double HoldDelay = 0.5; // с файлом: столько нужно задержаться, чтобы окно открылось

    private readonly ShellController _shell;
    private readonly ReservedEdge _edge;
    private readonly MenuPanel _menu;
    private readonly WindowPreviews _previews;
    private readonly ShellTimer _peek;
    private readonly Dictionary<nint, long> _closing = [];
    private RunningApp? _peeked;
    private string? _settled;
    private int _card = -1;
    private double _heldFor;
    private double _leftFor;
    private readonly Spring _zoom = new(0, response: 0.22, damping: 1.0);
    private readonly Spring _slide = new(0, response: 0.35, damping: 1.0);
    private readonly Dictionary<string, double> _bounces = new(StringComparer.OrdinalIgnoreCase);
    private List<Item> _items = [];
    private Slot[] _slots = [];
    private float _cursor;
    private bool _inside;
    private bool _binEmpty = true;
    private bool _carriesFolders;
    private double _awayFor;
    private readonly Dictionary<string, string> _folderNames = new(StringComparer.OrdinalIgnoreCase);

    public Dock(ShellController shell)
        : base(shell.Host, "LiquidShell.Dock")
    {
        _shell = shell;
        _edge = new ReservedEdge(Window.Input, top: false);
        _menu = new MenuPanel(Host, shell.Popups);
        shell.Apps.Changed += Rebuild;
        shell.Popups.Changed += Invalidate;
        shell.Badges.Changed += Invalidate;
        _previews = new WindowPreviews(shell, HoverCard, index => OpenCard(index), ClosePreviewed, maxPicture: 150f)
        {
            IsFaded = window => _closing.TryGetValue(window, out var asked) && Environment.TickCount64 - asked < 2000,
        };
        _peek = Host.Every(PeekStep, Peek);
        _peek.Enabled = false;
        Window.WatchDrag();
        Window.FilesDropped += files => Host.Guard(() => AcceptFiles(files));
        _previews.Window.WatchDrag();
        Host.Every(0.1, WatchEdge);
        Host.Every(3, CheckBin);
        Rebuild();
    }

    private enum Kind
    {
        Launchpad,
        App,
        Separator,

        /// <summary>Папка: щелчок показывает её последние файлы.</summary>
        Folder,
        Bin,
    }

    private sealed record Item(Kind Kind, InstalledApp? App, IReadOnlyList<TaskWindow> Windows, bool Pinned)
    {
        public string Key => App?.Id ?? Kind.ToString();
    }

    /// <summary>Место значка: в покое и с учётом увеличения.</summary>
    private readonly record struct Slot(float RestX, float RestWidth, float X, float Width, float Scale);

    internal WindowPreviews Previews => _previews;

    private ShellSettings Options => Host.Settings.Shell;

    private float IconSize => Options.DockIconSize;

    private float PlateHeight => IconSize + (2 * Padding) + 4f;

    protected override GlassPreset Preset => Host.Settings.Dock;

    protected override float OverlayStrength => Host.Settings.GlassTint * 0.7f;

    protected override float Overflow => (IconSize * (Options.DockMagnification - 1f)) + LabelSpace;

    protected override Vector2 GlassSize => new(PlateWidth, PlateHeight);

    protected override float EntranceScale => 1f;

    protected override float RetreatDistance => PlateHeight + Margin + 4f;

    protected override bool IsConcealed => _slide.Target > 0 && _slide.IsSettled;

    private float PlateWidth => _slots.Length == 0 ? 100f : _slots.Sum(slot => slot.Width) + (2 * Padding);

    public void Place(bool explorerRestarted = false)
    {
        if (explorerRestarted)
        {
            _edge.Forget();
        }

        var rest = _items.Sum(RestWidth) + (2 * Padding);
        var width = MathF.Ceiling(Math.Min(rest + (IconSize * 4f * (Options.DockMagnification - 1f)) + 8f, Host.ScreenWidth));
        var hidden = (float)_slide.Value * (PlateHeight + Margin + 4f);
        SetArea(new Box(
            MathF.Round((Host.ScreenWidth - width) / 2f), Host.ScreenHeight - PlateHeight - Margin + hidden, width, PlateHeight));
        UpdateSlots();
        if (_shell.OwnsDesktop)
        {
            _edge.Reserve(Host.Screen, Options.DockAutoHide || Options.FullHeightWindows || !IsOpen ? 0 : (int)MathF.Round((PlateHeight + Margin + 4f) * Host.Scale));
        }
    }

    public override void Open()
    {
        base.Open();
        Place();
    }

    public override void Close()
    {
        ClosePreviews();
        base.Close();
        _edge.Dispose();
    }

    public override void OnSuspended(bool suspended)
    {
        ClosePreviews();
        base.OnSuspended(suspended);
    }

    /// <summary>
    /// Откуда вылетает и куда улетает окно: значок его программы на экране, физические пиксели.
    /// Если значка ещё нет, это место, где он появится.
    /// </summary>
    public (float Left, float Right, float Y) SpotOf(nint window)
    {
        var id = _items.Find(item => item.Windows.Any(open => open.Handle == window))?.Key
            ?? _shell.Apps.ReadNow().FirstOrDefault(app => app.Windows.Any(open => open.Handle == window))?.App.Id
            ?? _bounces.Keys.LastOrDefault();
        var index = _items.FindIndex(item => item.Key == id);
        var slot = _slots[index >= 0 ? index : _items.FindIndex(item => item.Kind == Kind.Separator)];
        var x = Host.Screen.Left + ((Area.X + slot.X + (slot.Width / 2f)) * Host.Scale);
        var half = IconSize * 0.36f * Host.Scale;
        return (x - half, x + half, _slide.Target > 0.5
            ? Host.Screen.Bottom + (8f * Host.Scale) // Dock спрятан: окно уходит за край экрана вслед за ним
            : Host.Screen.Top + ((Host.ScreenHeight - Margin - Padding - 4f - (IconSize / 2f)) * Host.Scale));
    }

    /// <summary>Значок подпрыгивает, пока программа открывается.</summary>
    public void Bounce(string id)
    {
        _bounces[id] = 0;
        Invalidate();
    }

    public void ApplySettings()
    {
        Rebuild();
        Place();
    }

    private void Rebuild()
    {
        var running = _shell.Apps.Running.ToDictionary(app => app.App.Id, StringComparer.OrdinalIgnoreCase);
        List<Item> items = [new(Kind.Launchpad, null, [], true)];
        foreach (var id in _shell.PinnedApps)
        {
            if (_shell.Apps.Find(id) is { } app)
            {
                items.Add(new(Kind.App, app, running.Remove(app.Id, out var open) ? open.Windows : [], true));
            }
        }

        // Порядок запущенных не зависит от активного окна, иначе значки прыгали бы
        var previous = _items.Select(item => item.Key).ToList();
        items.AddRange(running.Values
            .OrderBy(app => previous.IndexOf(app.App.Id) is var index && index < 0 ? int.MaxValue : index)
            .Select(app => new Item(Kind.App, app.App, app.Windows, false)));
        items.Add(new(Kind.Separator, null, [], true));
        items.AddRange(_shell.DockFolders.Select(path => new Item(Kind.Folder, new InstalledApp(path, FolderName(path), null), [], true)));
        items.Add(new(Kind.Bin, null, [], true));

        foreach (var item in items.Where(item => item.Windows.Count > 0))
        {
            _bounces.Remove(item.Key);
        }

        var sameLayout = items.Count == _items.Count;
        _items = items;
        if (!sameLayout || _slots.Length == 0)
        {
            Place();
        }

        if (_previews.IsOpen && _peeked is { } peeked)
        {
            // Окно закрыли крестиком или открылось ещё одно
            if (_items.Find(item => item.Key == peeked.App.Id) is { Windows.Count: > 0 } open)
            {
                ShowPreviews(open);
            }
            else
            {
                ClosePreviews();
            }
        }

        Invalidate();
    }

    /// <summary>Название папки как в Проводнике. Сетевая папка может не отвечать, поэтому узнаётся в фоне.</summary>
    private string FolderName(string path)
    {
        if (!_folderNames.TryGetValue(path, out var name))
        {
            name = _folderNames[path] = System.IO.Path.GetFileName(path.TrimEnd('\\'));
            Host.Background(() => AppCatalog.DisplayName(path), shown =>
            {
                if (shown != name)
                {
                    _folderNames[path] = shown;
                    Rebuild();
                }
            });
        }

        return name;
    }

    private float RestWidth(Item item) => item.Kind == Kind.Separator ? SeparatorWidth : IconSize + Gap;

    private void UpdateSlots()
    {
        var slots = new Slot[_items.Count];
        var restTotal = _items.Sum(RestWidth);
        var x = (Area.Width - restTotal) / 2f;
        var reach = IconSize * 2.6f;
        var pointer = RestPosition(_cursor);
        for (var i = 0; i < slots.Length; i++)
        {
            var width = RestWidth(_items[i]);
            var scale = 1f;
            if (_items[i].Kind != Kind.Separator && _zoom.Value > 0)
            {
                var distance = Math.Abs(x + (width / 2f) - pointer) / reach;
                if (distance < 1f)
                {
                    var wave = MathF.Cos(distance * MathF.PI / 2f);
                    scale += (Options.DockMagnification - 1f) * wave * wave * (float)_zoom.Value;
                }
            }

            slots[i] = new Slot(x, width, 0f, _items[i].Kind == Kind.Separator ? width : (IconSize * scale) + Gap, scale);
            x += width;
        }

        var position = (Area.Width - slots.Sum(slot => slot.Width)) / 2f;
        for (var i = 0; i < slots.Length; i++)
        {
            slots[i] = slots[i] with { X = position };
            position += slots[i].Width;
        }

        _slots = slots;
    }

    /// <summary>
    /// Переводит курсор из увеличенной раскладки в исходную. Без этого крайние
    /// значки, раздвигаясь, ускользали бы из-под курсора.
    /// </summary>
    private float RestPosition(float x)
    {
        foreach (var slot in _slots)
        {
            if (x < slot.X + slot.Width)
            {
                return slot.RestX + (Math.Clamp((x - slot.X) / slot.Width, 0f, 1f) * slot.RestWidth);
            }
        }

        return _slots.Length == 0 ? x : _slots[^1].RestX + _slots[^1].RestWidth;
    }

    protected override void OnHover(float x, float y, bool inside)
    {
        _inside = inside;
        if (inside)
        {
            _cursor = x;
            _zoom.Target = 1;
            Invalidate();
        }
        else if (!_menu.IsOpen)
        {
            _zoom.Target = 0;
        }

        if (_zoom.IsSettled)
        {
            UpdateSlots();
        }
    }

    protected override bool Step(double seconds)
    {
        var animating = false;
        if (!_menu.IsOpen && !_inside)
        {
            _zoom.Target = 0;
        }

        if (!_zoom.IsSettled)
        {
            _zoom.Advance(seconds, 0.003);
            UpdateSlots();
            animating = true;
        }

        if (!_slide.IsSettled)
        {
            _slide.Advance(seconds, 0.002);
            Place();
            animating = true;
        }

        foreach (var (id, time) in _bounces.ToArray())
        {
            if (time > 8)
            {
                _bounces.Remove(id); // программа так и не показала окно
            }
            else
            {
                _bounces[id] = time + seconds;
            }

            animating = true;
        }

        return animating;
    }

    protected override void Draw(Canvas canvas)
    {
        var plate = new Box((Area.Width - PlateWidth) / 2f, 0f, PlateWidth, PlateHeight);
        var tallest = 0f;
        for (var i = 0; i < _items.Count; i++)
        {
            var (item, slot) = (_items[i], _slots[i]);
            if (item.Kind == Kind.Separator)
            {
                canvas.Fill(new Box(slot.X + (slot.Width / 2f) - 0.5f, Padding + 4f, 1f, PlateHeight - (2 * Padding) - 8f), 0f, Theme.ControlStrong);
                continue;
            }

            var size = IconSize * slot.Scale;
            var bottom = PlateHeight - Padding - 4f - BounceHeight(item.Key);
            var box = new Box(slot.X + (Gap / 2f), bottom - size, size, size);
            tallest = Math.Max(tallest, size);
            DrawItem(canvas, item, Equals(Pressed, item.Key) ? box.Inset(size * 0.03f, size * 0.03f) : box);
            if (item.Windows.Count > 0)
            {
                canvas.Circle(box.CenterX, PlateHeight - 5.5f, 2f, Theme.Secondary);
            }

            Zone(
                new Box(slot.X, -Overflow, slot.Width, Overflow + PlateHeight + Margin), item.Key,
                () => Activate(Current(item), box), () => ShowMenu(Current(item), box),
                middle: item.Kind == Kind.App ? () => OpenNew(Current(item)) : null);
            if (Equals(Hover, item.Key) && !TakesFiles && !_menu.IsOpen && _zoom.Value > 0.5 && !(_previews.IsOpen && _peeked?.App.Id == item.Key))
            {
                DrawLabel(canvas, Label(item), box.CenterX, box.Y - 12f);
            }
        }

        if (TakesFiles)
        {
            // Черта показывает, куда встанет значок
            var x = _slots[InsertIndex()].X;
            canvas.Fill(new Box(x - 1.5f, Padding + 2f, 3f, PlateHeight - (2 * Padding) - 4f), 1.5f, Theme.Accent);
            DrawLabel(canvas, Tr("Добавить в Dock"), x, PlateHeight - Padding - 4f - Math.Max(tallest, IconSize) - 12f);
        }

        // Увеличенные значки выступают над стеклом и тоже должны принимать мышь
        var above = Math.Max(0f, tallest - (PlateHeight - Padding - 4f));
        SetInputArea(new Box(plate.X, -above, plate.Width, PlateHeight + above + Margin));
    }

    private void DrawItem(Canvas canvas, Item item, Box box)
    {
        switch (item.Kind)
        {
            case Kind.App:
                _shell.Apps.DrawIcon(canvas, item.App!, box);
                DrawBadge(canvas, box, _shell.Badges.CountOf(item.App!.Id));
                break;

            case Kind.Folder:
                _shell.Apps.DrawIcon(canvas, _shell.Apps.Icon(item.App!.Id), item.App.Name, box);
                break;

            case Kind.Launchpad:
                var tile = Tile(canvas, box, Theme.Rgb(0xE4E5EA));
                int[] colors = [0xFF453A, 0xFF9F0A, 0xFFD60A, 0x30D158, 0x64D2FF, 0x0A84FF, 0x5E5CE6, 0xBF5AF2, 0xFF375F];
                var cell = tile.Width / 4.6f;
                for (var i = 0; i < 9; i++)
                {
                    var x = tile.CenterX + (((i % 3) - 1) * cell * 1.25f);
                    var y = tile.CenterY + (((i / 3) - 1) * cell * 1.25f);
                    canvas.Fill(Box.Centered(x, y, cell, cell), cell * 0.28f, Theme.Rgb(colors[i]));
                }

                break;

            case Kind.Bin:
                var bin = Tile(canvas, box, Theme.Rgb(0xF3F3F5));
                canvas.Glyph(Glyphs.Trash, bin, bin.Height * 0.5f, Theme.Rgb(_binEmpty ? 0x8E8E93 : 0x3A3A3C));
                if (!_binEmpty)
                {
                    canvas.Circle(bin.Right - (bin.Width * 0.2f), bin.Y + (bin.Height * 0.2f), bin.Width * 0.07f, Theme.Accent);
                }

                break;
        }
    }

    private static void DrawBadge(Canvas canvas, Box icon, int count)
    {
        if (count == 0)
        {
            return;
        }

        var text = count > 99 ? "99+" : count.ToString(Texts.Culture);
        var height = Math.Max(15f, icon.Height * 0.34f);
        var size = height * 0.68f;
        var width = Math.Max(height, canvas.Measure(text, size, FontWeight.SemiBold) + (height * 0.55f));
        var badge = new Box(icon.Right - (width * 0.72f), icon.Y - (height * 0.22f), width, height);
        canvas.Fill(badge.Inset(-1f, -1f), height, Theme.Black(0.18f));
        canvas.Fill(badge, height / 2f, Theme.Rgb(0xFF3B30));
        canvas.Text(text, badge.Inset(-2f, 0f), size, Theme.White(1f), FontWeight.SemiBold, Align.Center);
    }

    private static Box Tile(Canvas canvas, Box box, Vortice.Mathematics.Color4 color)
    {
        var tile = box.Inset(box.Width * 0.04f, box.Height * 0.04f);
        canvas.Fill(tile, tile.Width * 0.2237f, color);
        canvas.Stroke(tile, tile.Width * 0.2237f, Theme.Black(0.08f));
        return tile;
    }

    private void DrawLabel(Canvas canvas, string text, float x, float bottom)
    {
        var width = Math.Min(canvas.Measure(text, 12.5f, FontWeight.Medium) + 22f, 320f);
        var box = new Box(x - (width / 2f), bottom - 25f, width, 25f);
        var glass = Theme.Glass;
        canvas.Fill(box, 8f, new Vortice.Mathematics.Color4(glass.X, glass.Y, glass.Z, 0.94f));
        canvas.Stroke(box, 8f, Theme.Separator);
        canvas.Text(text, box.Inset(8f, 0f), 12.5f, Theme.Text, FontWeight.Medium, Align.Center);
    }

    private string Label(Item item) => item.Kind switch
    {
        Kind.Launchpad => "Launchpad",
        Kind.Bin => Tr("Корзина"),
        _ => item.App!.Name,
    };

    private float BounceHeight(string key) => _bounces.TryGetValue(key, out var time)
        ? MathF.Abs(MathF.Sin((float)time * MathF.PI / 0.62f)) * IconSize * 0.4f
        : 0f;

    /// <summary>Окна программы могли открыться и закрыться уже после того, как Dock нарисован.</summary>
    private Item Current(Item drawn) => _items.Find(item => item.Key == drawn.Key) ?? drawn;

    private void Activate(Item item, Box box)
    {
        Settle(item);
        if (item.Kind == Kind.Folder)
        {
            _shell.CloseLaunchpad();
            _shell.Stack.Toggle(item.Key, item.App!.Name, Area.X + box.CenterX, Host.ScreenHeight - PlateHeight - Margin - 12f);
            return;
        }

        _shell.Popups.CloseAll();
        switch (item.Kind)
        {
            case Kind.Launchpad:
                _shell.ToggleLaunchpad();
                break;

            case Kind.Bin:
                Host.Background(RecycleBin.Open);
                break;

            case Kind.App when item.Windows.Count == 0:
                Bounce(item.Key);
                _shell.Launch(item.App!);
                break;

            case Kind.App:
                var foreground = Win32.GetForegroundWindow();
                // Windows иногда оставляет свёрнутое окно передним: его нужно вернуть, а не сворачивать ещё раз
                if (!Win32.IsIconic(foreground) && item.Windows.Any(window => window.Handle == foreground))
                {
                    if (item.Windows.Count == 1)
                    {
                        _shell.MinimizeWindow(foreground);
                    }
                    else
                    {
                        _shell.ActivateWindow(item.Windows[^1].Handle); // последнее в порядке перекрытия: так окна идут по кругу
                    }
                }
                else
                {
                    _shell.ActivateWindow(item.Windows.FirstOrDefault(window => !window.Minimized)?.Handle ?? item.Windows[0].Handle);
                }

                break;
        }

        _shell.CloseLaunchpad(except: item.Kind == Kind.Launchpad);
    }

    /// <summary>Win+цифра: то же, что щелчок по программе с этим номером.</summary>
    public void Press(int number)
    {
        if (_items.Where(item => item.Kind == Kind.App).ElementAtOrDefault(number - 1) is { } item)
        {
            Activate(item, default);
        }
    }

    /// <summary>Колёсико открывает ещё одно окно, как на панели задач Windows.</summary>
    private void OpenNew(Item item)
    {
        Settle(item);
        _shell.Popups.CloseAll();
        if (item.Windows.Count == 0)
        {
            Bounce(item.Key);
        }

        _shell.Launch(item.App!);
        _shell.CloseLaunchpad();
    }

    // --- Миниатюры и файлы --------------------------------------------------

    protected override void OnHoverChanged(object? key)
    {
        _heldFor = 0;
        if (key as string != _settled)
        {
            _settled = null;
        }

        if (Window.IsDragOver)
        {
            Window.DropPath = _items.Find(item => Equals(item.Key, key)) switch
            {
                null => null,
                { Kind: Kind.Folder } folder => folder.Key,
                { Kind: Kind.Bin } => DropTarget.RecycleBin,
                _ => Window.DraggedFiles.Any(ShellController.CanDock) ? DropTarget.Own : null,
            };
            _carriesFolders = Window.DropPath == DropTarget.Own && Window.DraggedFiles.All(Directory.Exists);
        }

        _peek.Enabled = true;
    }

    /// <summary>Над значками несут программу, ярлык или папку: если отпустить, они останутся в Dock.</summary>
    private bool TakesFiles => Window.IsDragOver && Window.DropPath == DropTarget.Own;

    internal void AcceptFiles(IReadOnlyList<string> files) =>
        _shell.AddToDock(files, _items[InsertIndex()] is { Kind: Kind.App, Pinned: true } next ? next.Key : null);

    /// <summary>
    /// Значок, перед которым встанет перенесённое: программа — среди закреплённых, там, где курсор,
    /// папка — в конце папок.
    /// </summary>
    private int InsertIndex()
    {
        if (_carriesFolders)
        {
            return _items.Count - 1;
        }

        var end = _items.FindIndex(1, item => item is not { Kind: Kind.App, Pinned: true });
        end = end < 0 ? _items.Count - 1 : end;
        var index = _items.FindIndex(item => Equals(item.Key, Hover));
        if (index < 0)
        {
            return end;
        }

        return Math.Min(Math.Max(_cursor > _slots[index].X + (_slots[index].Width / 2f) ? index + 1 : index, 1), end);
    }

    /// <summary>Значком уже воспользовались: миниатюры не нужны, пока курсор не уйдёт и не вернётся.</summary>
    private void Settle(Item item)
    {
        ClosePreviews();
        _settled = Equals(Hover, item.Key) ? item.Key : null;
    }

    /// <summary>Решает, пора ли показать миниатюры, открыть окно под файлом или всё убрать.</summary>
    internal void Peek()
    {
        // Программу или ярлык несут, чтобы оставить в Dock, а не чтобы открыть ими окно под курсором
        var item = Hover is string key && key != _settled && !TakesFiles && !_menu.IsOpen && !_shell.Stack.IsOpen && !_shell.Launchpad.IsOpen
            ? _items.Find(known => known.Kind == Kind.App && known.Key == key && known.Windows.Count > 0)
            : null;
        var carries = Window.IsDragOver || _previews.Window.IsDragOver;
        if (item is not null)
        {
            _leftFor = 0;
            _heldFor += PeekStep;
            if (carries && item.Windows.Count == 1)
            {
                ClosePreviews();
                if (_heldFor >= HoldDelay)
                {
                    Settle(item);
                    _shell.ActivateWindow(item.Windows[0].Handle);
                }
            }
            else if ((carries || Options.DockPreviews) && (_previews.IsOpen ? _peeked?.App.Id != item.Key : _heldFor >= PeekDelay))
            {
                ShowPreviews(item);
            }
        }
        else if (_previews.IsOpen && _previews.IsHovered)
        {
            _leftFor = 0;
            if (carries && _card >= 0 && (_heldFor += PeekStep) >= HoldDelay)
            {
                OpenCard(_card);
            }
        }
        else if (_previews.IsOpen)
        {
            if ((_leftFor += PeekStep) >= PeekGrace)
            {
                ClosePreviews();
            }
        }
        else if (Hover is null)
        {
            _peek.Enabled = false;
        }
    }

    private void ShowPreviews(Item item)
    {
        var slot = _slots[_items.IndexOf(item)];

        // Порядок окон не зависит от того, какое активно, иначе миниатюры менялись бы местами
        _peeked = new RunningApp(item.App!, [.. item.Windows.OrderBy(window => window.Handle)]);
        var top = PlateHeight - Padding - 4f - (IconSize * Options.DockMagnification);
        _previews.Show(_peeked, _card, Area.X + slot.X + (slot.Width / 2f), Area.Y + Math.Min(top, 0f) - 10f, above: true);
    }

    public void ClosePreviews()
    {
        _previews.Close();
        _peeked = null;
        _card = -1;
        _leftFor = 0;
    }

    private void HoverCard(int index)
    {
        if (_card != index)
        {
            (_card, _heldFor) = (index, 0);
            _previews.Select(index);
        }
    }

    private void OpenCard(int index)
    {
        if (_peeked is { } app && index < app.Windows.Count)
        {
            var window = app.Windows[index].Handle;
            ClosePreviews();
            _shell.CloseLaunchpad();
            _shell.ActivateWindow(window);
        }
    }

    private void ClosePreviewed(nint window)
    {
        _closing[window] = Environment.TickCount64;
        _shell.CloseWindow(window);
    }

    private void ShowMenu(Item item, Box box)
    {
        Settle(item);
        List<MenuEntry> entries = [];
        switch (item.Kind)
        {
            case Kind.Launchpad:
                entries.Add(new(Tr("Открыть Launchpad"), _shell.ToggleLaunchpad));
                entries.Add(new(Tr("Добавить программу в Dock…"), _shell.ChooseForDock));
                entries.Add(new(Tr("Настройки Dock…"), _shell.OpenSettings));
                break;

            case Kind.Folder:
                entries.Add(new(Tr("Открыть в Проводнике"), () => _shell.Launch(item.Key)));
                entries.Add(new(Tr("Убрать из Dock"), () => _shell.RemoveDockFolder(item.Key)));
                entries.Add(MenuEntry.Separator);
                entries.Add(new(Tr("Выбрать папки…"), _shell.OpenSettings));
                break;

            case Kind.Bin:
                entries.Add(new(Tr("Открыть"), () => Host.Background(RecycleBin.Open)));
                entries.Add(new(Tr("Очистить корзину…"), _binEmpty ? null : () => Host.Background(RecycleBin.Empty)));
                break;

            default:
                var app = item.App!;
                foreach (var window in item.Windows.Take(12))
                {
                    entries.Add(new(window.Title, () => _shell.ActivateWindow(window.Handle)));
                }

                if (entries.Count > 0)
                {
                    entries.Add(MenuEntry.Separator);
                }

                entries.Add(new(item.Windows.Count > 0 ? Tr("Новое окно") : Tr("Открыть"), () => _shell.Launch(app)));
                entries.Add(new(item.Pinned ? Tr("Убрать из Dock") : Tr("Оставить в Dock"), () => _shell.SetPinned(app.Id, !item.Pinned)));
                entries.Add(new(Tr("Добавить другую программу…"), _shell.ChooseForDock));
                if (_shell.AppEntries(app) is { Count: > 0 } actions)
                {
                    entries.Add(MenuEntry.Separator);
                    entries.AddRange(actions);
                }

                if (item.Windows.Count > 0)
                {
                    entries.Add(MenuEntry.Separator);
                    entries.Add(new(Tr("Завершить"), () => item.Windows.ToList().ForEach(window => _shell.CloseWindow(window.Handle))));
                }

                break;
        }

        _menu.Show(entries, Area.X + box.CenterX - 85f, Area.Y + box.Y - 10f, above: true, item.Key);
    }

    private void CheckBin() => Host.Background(RecycleBin.IsEmpty, empty =>
    {
        if (empty != _binEmpty)
        {
            _binEmpty = empty;
            Invalidate();
        }
    });

    /// <summary>Прячет Dock, когда он мешает, и выдвигает, когда курсор касается нижнего края.</summary>
    private void WatchEdge()
    {
        if (Host.IsSuspended)
        {
            return;
        }

        var hides = Options.DockAutoHide || (Options.FullHeightWindows && IsCovered());
        if (!hides || _shell.Launchpad.IsOpen || _shell.Overview.IsOpen || _shell.Stack.IsOpen)
        {
            _awayFor = 1; // первое же развёрнутое окно убирает Dock без задержки
            _slide.Target = 0;
            return;
        }

        Win32.GetCursorPos(out var cursor);
        var atEdge = cursor.Y >= Host.Screen.Bottom - 2 && cursor.X >= Window.Panel.Left && cursor.X < Window.Panel.Right;
        if (atEdge || _inside || _menu.IsOpen || _previews.IsOpen)
        {
            _awayFor = 0;
            _slide.Target = 0;
        }
        else if ((_awayFor += 0.1) > 0.5)
        {
            _slide.Target = 1;
        }
    }

    /// <summary>
    /// Есть ли окно, которое доходит до низа экрана там, где стоит Dock: развёрнутое
    /// или прикреплённое к краю. Небольшое окно, задевшее Dock, его не прячет.
    /// </summary>
    private bool IsCovered()
    {
        var half = (_items.Sum(RestWidth) + (2 * Padding)) * Host.Scale / 2f;
        var center = (Host.Screen.Left + Host.Screen.Right) / 2f;
        var top = Host.Screen.Bottom - ((PlateHeight + Margin) * Host.Scale);
        return _shell.Apps.Running.SelectMany(app => app.Windows).Any(window =>
            !Win32.IsIconic(window.Handle)
            && WindowInspector.IsShown(window.Handle)
            && WindowInspector.TryGetFrame(window.Handle, out var frame)
            && frame.Bottom >= Host.Screen.Bottom - 2 && frame.Top < top
            && frame.Left < center + half && frame.Right > center - half);
    }

    public override void Dispose()
    {
        _edge.Dispose();
        base.Dispose();
    }
}
