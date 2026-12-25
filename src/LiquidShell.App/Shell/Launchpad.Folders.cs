using LiquidShell.Core.Animation;
using LiquidShell.Core.Settings;
using LiquidShell.Native.Shell;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace LiquidShell.App.Shell;

/// <summary>
/// Папки в Launchpad. Значок берут, задержав на нём кнопку мыши, и кладут на другой значок или на папку.
/// Из открытой папки программу вытаскивают за её край.
/// </summary>
internal sealed partial class Launchpad
{
    private const int FolderColumns = 4;
    private const int FolderRows = 3;
    private const long HoldTime = 350;
    private const long EdgeTime = 650;

    private readonly TextInput _name;
    private readonly ShellTimer _holding;
    private readonly Spring _unfold = new(0, response: 0.3, damping: 0.86);
    private readonly List<(Tile Tile, Box Icon)> _cells = [];
    private AppFolder? _folder;
    private Box _folderBox;
    private int _folderTop;
    private bool _naming;

    // Значок под нажатой кнопкой мыши
    private InstalledApp? _held;
    private (float X, float Y) _from;
    private (float X, float Y) _at;
    private long _heldAt;
    private long _edgeAt;
    private bool _lifted;
    private bool _sliding;
    private bool _handled;
    private Tile? _target;

    /// <summary>Место на странице: программа или папка.</summary>
    private sealed record Tile(InstalledApp? App, AppFolder? Folder);

    private IReadOnlyList<AppFolder> Folders => Host.Settings.Shell.LaunchpadFolders;

    private bool IsFolderOpen => _folder is not null && _unfold.Target > 0;

    /// <summary>Открытая папка: нужно тестам.</summary>
    internal AppFolder? OpenedFolder => IsFolderOpen ? _folder : null;

    internal bool IsLifted => _lifted;

    /// <summary>Папки впереди, за ними программы, которых в папках нет.</summary>
    private List<Tile> Arrange(IReadOnlyList<InstalledApp> shown)
    {
        if (_folder is not null && !Folders.Contains(_folder))
        {
            // Из папки что-то забрали: показываем её новый состав, а если её больше нет, закрываем
            if (Folders.FirstOrDefault(folder => folder.Apps.Any(_folder.Has)) is { } changed)
            {
                _folder = changed;
            }
            else
            {
                CloseFolder();
            }
        }

        return
        [
            .. Folders.Where(folder => shown.Any(app => folder.Has(app.Id))).Select(folder => new Tile(null, folder)),
            .. shown.Where(app => !Folders.Any(folder => folder.Has(app.Id))).Select(app => new Tile(app, null)),
        ];
    }

    private List<InstalledApp> AppsOf(AppFolder folder) =>
        [.. folder.Apps.Select(_shell.Apps.Find).OfType<InstalledApp>().Where(_shell.IsInLaunchpad)];

    private void Save(AppFolder[] folders)
    {
        var clean = AppFolder.Clean(folders);
        _shell.Update(settings => settings with { Shell = settings.Shell with { LaunchpadFolders = clean } });
    }

    // --- Действия ---------------------------------------------------------------

    private void OpenFolder(AppFolder folder, bool naming = false)
    {
        (_folder, _folderTop) = (folder, 0);
        _unfold.Target = 1;
        if (naming)
        {
            BeginNaming();
        }

        Invalidate();
    }

    private void CloseFolder()
    {
        EndNaming(save: true);
        _unfold.Target = 0;
        Invalidate();
    }

    /// <summary>Убирает всё, что связано с папками и переносом, без анимации.</summary>
    private void ForgetFolder()
    {
        EndNaming(save: true);
        _unfold.Snap(0);
        (_folder, _held, _target, _lifted, _sliding) = (null, null, null, false, false);
        _holding.Enabled = false;
    }

    private void BeginNaming()
    {
        _name.Set(_folder!.Name == Tr("Папка") ? "" : _folder.Name);
        _naming = true;
        Invalidate();
    }

    private void EndNaming(bool save)
    {
        if (!_naming)
        {
            return;
        }

        _naming = false;
        Invalidate();
        if (save && _folder is { } folder && _name.Text.Trim() is { Length: > 0 } name && name != folder.Name)
        {
            _folder = folder with { Name = name };
            Save([.. Folders.Select(item => item == folder ? _folder : item)]);
        }
    }

    /// <summary>Кладёт программу к другой программе или в папку.</summary>
    private void Put(InstalledApp app, Tile target)
    {
        AppFolder[] folders;
        if (target.Folder is { } folder)
        {
            folders = AppFolder.Move(Folders, app.Id, Folders.ToList().IndexOf(folder));
            Save(folders);
            return;
        }

        CreateFolder([target.App!, app]);
    }

    private void CreateFolder(InstalledApp[] apps)
    {
        IReadOnlyList<AppFolder> folders = Folders;
        foreach (var app in apps)
        {
            folders = AppFolder.Move(folders, app.Id, null);
        }

        var created = new AppFolder(Tr("Папка"), [.. apps.Select(app => app.Id)]);
        Save([.. folders, created]);
        OpenFolder(created, naming: true); // сразу предлагаем назвать
    }

    private void TakeOut(InstalledApp app) => Save(AppFolder.Move(Folders, app.Id, null));

    private MenuEntry FolderEntry(InstalledApp app) => Folders.Any(folder => folder.Has(app.Id))
        ? new(Tr("Убрать из папки"), () => TakeOut(app))
        : new(Tr("Положить в папку"))
        {
            Children = () =>
            [
                .. Folders.Select((folder, index) => new MenuEntry(folder.Name, () => Save(AppFolder.Move(Folders, app.Id, index)))),
                .. Folders.Count > 0 ? (MenuEntry[])[MenuEntry.Separator] : [],
                new(Tr("Новая папка##launchpad"), () => CreateFolder([app])),
            ],
        };

    private void ShowFolderMenu(AppFolder folder, Box box) => _menu.Show(
        [
            new(Tr("Открыть"), () => OpenFolder(folder)), new(Tr("Переименовать"), () => OpenFolder(folder, naming: true)), MenuEntry.Separator,
            new(Tr("Расформировать папку"), () => Save([.. Folders.Where(item => item != folder)])),
        ],
        box.CenterX, box.CenterY, above: false, folder);

    // --- Перенос мышью ------------------------------------------------------------

    /// <summary>Мышь нажата на значке. Быстрое движение листает страницы, задержка поднимает значок.</summary>
    private void Hold(InstalledApp app, float x, float y)
    {
        _at = (x, y);
        if (_held is null)
        {
            (_held, _from, _heldAt, _handled) = (app, _at, Environment.TickCount64, false);
            _holding.Restart();
            return;
        }

        const float slack = 8f; // дрожание руки при щелчке
        var (side, down) = (Math.Abs(x - _from.X), Math.Abs(y - _from.Y));
        if (_lifted)
        {
            Aim();
        }
        else if (_sliding || (side > slack && side >= down && CanPan && !_editing))
        {
            _sliding = true;
            OnPan(x - _from.X);
        }
        else if (Math.Max(side, down) > slack && (_editing || IsFolderOpen || down > side))
        {
            Lift();
        }
    }

    private void Lift()
    {
        _lifted = !_showsHidden && _input.Text.Trim().Length == 0; // из поиска и скрытых в папки не кладут
        if (_lifted)
        {
            _shell.Popups.CloseAll();
            Aim();
        }
    }

    /// <summary>Находит, над чем сейчас значок.</summary>
    private void Aim()
    {
        if (IsFolderOpen && !_folderBox.Inset(-16f, -16f).Contains(_at.X, _at.Y))
        {
            CloseFolder(); // вытащили за край: дальше значок летит над страницей
        }

        _target = IsFolderOpen ? null : _cells.Find(cell => cell.Tile.App != _held && cell.Icon.Contains(_at.X, _at.Y)).Tile;
        Invalidate();
    }

    /// <summary>Пока кнопка нажата: поднимает значок после задержки и листает страницу у края экрана.</summary>
    internal void WatchHold()
    {
        var now = Environment.TickCount64;
        if (_held is null)
        {
            _holding.Enabled = false;
        }
        else if (!_lifted)
        {
            if (!_sliding && now - _heldAt >= HoldTime)
            {
                Lift();
                Invalidate();
            }
        }
        else if (!IsFolderOpen && Math.Min(_at.X, Area.Width - _at.X) < 50f)
        {
            if (_edgeAt == 0)
            {
                _edgeAt = now;
            }
            else if (now - _edgeAt >= EdgeTime)
            {
                GoTo(_page + (_at.X < 50f ? -1 : 1));
                _edgeAt = now;
            }
        }
        else
        {
            _edgeAt = 0;
        }
    }

    /// <summary>Кнопку отпустили.</summary>
    private void Drop()
    {
        var (app, target, lifted, sliding) = (_held, _target, _lifted, _sliding);
        (_held, _target, _lifted, _sliding, _edgeAt) = (null, null, false, false, 0);
        _holding.Enabled = false;
        _handled = lifted || sliding;
        if (sliding)
        {
            OnPanEnd();
        }
        else if (lifted && app is not null)
        {
            if (target is not null)
            {
                Put(app, target);
            }
            else if (!IsFolderOpen && Folders.Any(folder => folder.Has(app.Id)))
            {
                TakeOut(app);
            }
        }

        Invalidate();
    }

    /// <summary>Щелчок, если это не конец переноса или листания.</summary>
    private void Click(Action action)
    {
        if (!_handled)
        {
            action();
        }
    }

    // --- Рисование ----------------------------------------------------------------

    private void DrawFolderTile(Canvas canvas, AppFolder folder, int index, Box box, float width)
    {
        var plate = Equals(Pressed, index) ? box.Inset(box.Width * 0.03f, box.Width * 0.03f) : box;
        var size = plate.Width;
        canvas.Fill(plate, size * 0.23f, Theme.ControlStrong);
        canvas.Stroke(plate, size * 0.23f, Theme.Separator);
        var small = size * 0.21f;
        var gap = (size - (3f * small)) / 4.6f;
        var start = (size - (3f * small) - (2f * gap)) / 2f;
        foreach (var (place, app) in AppsOf(folder).Take(9).Index())
        {
            _shell.Apps.DrawIcon(canvas, app, new Box(plate.X + start + (place % 3 * (small + gap)), plate.Y + start + (place / 3 * (small + gap)), small, small));
        }

        canvas.Text(folder.Name, new Box(box.CenterX - (width / 2f), box.Bottom + 5f, width, 18f), 12.5f, Theme.Text, FontWeight.Medium, Align.Center);
        Zone(box.Inset(-6f, -6f) with { Height = box.Height + 34f }, index, () => OpenFolder(folder), () => ShowFolderMenu(folder, box));
    }

    private void DrawFolder(Canvas canvas, Box full, float icon)
    {
        if (_folder is not { } folder)
        {
            return;
        }

        var apps = AppsOf(folder);
        var rows = (apps.Count + FolderColumns - 1) / FolderColumns;
        var visible = Math.Clamp(rows, 1, FolderRows);
        _folderTop = Math.Clamp(_folderTop, 0, Math.Max(0, rows - FolderRows));
        var cell = (Width: icon + 58f, Height: icon + 58f);
        var box = Box.Centered(full.CenterX, full.CenterY - 30f, (FolderColumns * cell.Width) + 48f, (visible * cell.Height) + 92f);
        _folderBox = box;
        var value = (float)Math.Clamp(_unfold.Value, 0, 1);
        if (IsFolderOpen)
        {
            Zone(full, "вне папки", CloseFolder, wheel: _ => { });
        }

        canvas.Fill(full, 0f, Theme.Black(0.32f * value));
        if (value < 1f)
        {
            canvas.PushOpacity(full, value);
        }

        canvas.PushScale(0.86f + (0.14f * (float)_unfold.Value), box.CenterX, box.CenterY);
        canvas.Fill(box, 30f, new Color4(Theme.Glass.X, Theme.Glass.Y, Theme.Glass.Z, 0.9f));
        canvas.Stroke(box, 30f, Theme.Separator);
        if (IsFolderOpen)
        {
            Zone(box, "папка", () => EndNaming(save: true), wheel: delta =>
            {
                _folderTop -= Math.Sign(delta);
                Invalidate();
            });
        }

        DrawFolderName(canvas, folder, box);
        var area = new Box(box.X + 24f, box.Y + 66f, box.Width - 48f, visible * cell.Height);
        foreach (var (index, app) in apps.Index().Skip(_folderTop * FolderColumns).Take(FolderRows * FolderColumns))
        {
            var place = index - (_folderTop * FolderColumns);
            var x = area.X + ((place % FolderColumns) + 0.5f) * cell.Width;
            var y = area.Y + (place / FolderColumns * cell.Height) + 8f + (icon / 2f);
            DrawApp(canvas, app, ("в папке", app.Id), Box.Centered(x, y, icon, icon), cell.Width - 8f);
        }

        if (rows > FolderRows)
        {
            // Полоска справа показывает, что ниже есть ещё
            var track = new Box(box.Right - 12f, area.Y, 4f, area.Height);
            canvas.Fill(track, 2f, Theme.Control);
            canvas.Fill(track with { Y = track.Y + (track.Height * _folderTop / rows), Height = track.Height * FolderRows / rows }, 2f, Theme.Tertiary);
        }

        canvas.PopScale();
        if (value < 1f)
        {
            canvas.PopOpacity();
        }
    }

    private void DrawFolderName(Canvas canvas, AppFolder folder, Box box)
    {
        const float size = 20f;
        var line = new Box(box.X + 40f, box.Y + 18f, box.Width - 80f, 34f);
        if (!_naming)
        {
            canvas.Text(folder.Name, line, size, Theme.Text, FontWeight.SemiBold, Align.Center);
            if (IsFolderOpen)
            {
                Zone(line, "имя папки", BeginNaming);
            }

            return;
        }

        var field = Box.Centered(box.CenterX, line.CenterY, 300f, 34f);
        canvas.Fill(field, 9f, Theme.Control);
        canvas.Stroke(field, 9f, Theme.Accent);
        _name.Draw(canvas, Theme, field.Inset(12f, 0f), 16f, Tr("Название папки"));
        Zone(field, "имя папки", () => { });
    }

    /// <summary>Поднятый значок летит за курсором поверх всего.</summary>
    private void DrawLifted(Canvas canvas, float icon)
    {
        if (_lifted && _held is { } app)
        {
            var size = icon * (_target is null ? 1.08f : 0.8f);
            _shell.Apps.DrawIcon(canvas, app, Box.Centered(_at.X, _at.Y, size, size));
        }
    }
}
