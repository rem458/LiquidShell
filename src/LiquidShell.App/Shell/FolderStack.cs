using System.IO;
using System.Numerics;
using LiquidShell.Core.Settings;
using LiquidShell.Native.Shell;
using Vortice.DirectWrite;

namespace LiquidShell.App.Shell;

/// <summary>Последние файлы папки сеткой над Dock.</summary>
internal sealed class FolderStack : GlassPanel
{
    private const int Columns = 5;
    private const int Limit = 40;
    private const int MaxRows = 4;
    private const float CellWidth = 112f;
    private const float CellHeight = 112f;
    private const float Side = 12f;
    private const float Header = 44f;
    private const float Icon = 60f;

    private readonly ShellController _shell;
    private readonly ScrollArea _scroll = new();
    private readonly Dictionary<string, Pixels?> _pictures = [];
    private readonly SemaphoreSlim _gate = new(4);
    private IReadOnlyList<Entry> _entries = [];
    private string _path = "";
    private string _title = "";
    private string _hint = "";
    private float _center;
    private float _bottom;

    public FolderStack(ShellController shell)
        : base(shell.Host, "LiquidShell.Stack") => _shell = shell;

    internal sealed record Entry(string Path, string Name, bool IsFolder);

    protected override GlassPreset Preset => Host.Settings.ControlCenter;

    protected override float OverlayStrength => Math.Min(1f, Host.Settings.GlassTint + 0.1f);

    protected override Vector2 EntranceOrigin => new(Area.Width > 0f ? Math.Clamp((_center - Area.X) / Area.Width, 0f, 1f) : 0.5f, 1f);

    protected override float EntranceScale => 0.8f;

    internal int Count => _entries.Count;

    /// <summary>Читает папку и показывает её над значком. Повторный вызов закрывает.</summary>
    public void Toggle(string path, string title, float center, float bottom)
    {
        if (IsOpen && path == _path)
        {
            _shell.Popups.CloseAll();
            return;
        }

        Host.Background(() => Read(path), result => Show(path, title, result.Entries, result.Problem, center, bottom));
    }

    internal static (IReadOnlyList<Entry> Entries, string? Problem) Read(string path)
    {
        try
        {
            const FileAttributes invisible = FileAttributes.Hidden | FileAttributes.System;
            var entries = new DirectoryInfo(path).EnumerateFileSystemInfos()
                .Where(item => (item.Attributes & invisible) == 0)
                .OrderByDescending(item => item.CreationTimeUtc > item.LastWriteTimeUtc ? item.CreationTimeUtc : item.LastWriteTimeUtc)
                .Take(Limit)
                .Select(item => new Entry(item.FullName, item.Name, item is DirectoryInfo))
                .ToList();
            return (entries, null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return ([], Tr("Папка недоступна"));
        }
    }

    internal void Show(string path, string title, IReadOnlyList<Entry> entries, string? problem, float center, float bottom)
    {
        if (Host.IsSuspended)
        {
            return;
        }

        ReleasePictures();
        (_path, _title, _entries, _center, _bottom) = (path, title, entries, center, bottom);
        _hint = problem ?? (entries.Count == 0 ? Tr("Папка пуста") : "");
        _scroll.Reset();
        var columns = Math.Clamp(entries.Count, 3, Columns);
        var rows = Math.Max(1, (entries.Count + columns - 1) / columns);
        var width = (columns * CellWidth) + (2f * Side);
        var view = entries.Count == 0 ? 60f : Math.Min(rows, MaxRows) * CellHeight;
        var height = Header + view + Side;
        SetArea(new Box(
            MathF.Round(Math.Clamp(center - (width / 2f), 8f, Math.Max(8f, Host.ScreenWidth - width - 8f))), MathF.Round(_bottom - height),
            width, height));
        _scroll.Layout(new Box(Side, Header, width - (2f * Side), view), rows * CellHeight);
        _shell.Popups.Open(this, path);
    }

    protected override bool Step(double seconds) => _scroll.Step(seconds);

    protected override void Draw(Canvas canvas)
    {
        canvas.Text(_title, new Box(Side + 8f, 8f, Area.Width - 200f, 30f), 14f, Theme.Text, FontWeight.SemiBold);
        var open = Tr("Открыть в Проводнике");
        var width = canvas.Measure(open, 12f) + 22f;
        var button = new Box(Area.Width - Side - width - 2f, 10f, width, 26f);
        canvas.Fill(button, 13f, Equals(Hover, "открыть") ? Theme.ControlStrong : Theme.Control);
        canvas.Text(open, button, 12f, Theme.Text, align: Align.Center);
        Zone(button, "открыть", () => Run(_path));

        if (_entries.Count == 0)
        {
            canvas.Text(_hint, _scroll.View, 13f, Theme.Secondary, align: Align.Center);
            return;
        }

        Zone(_scroll.View, "список", () => { }, wheel: _scroll.Wheel);
        canvas.PushClip(_scroll.View);
        var columns = (int)MathF.Round(_scroll.View.Width / CellWidth);
        for (var i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            var cell = new Box(Side + (i % columns * CellWidth), _scroll.Top + (i / columns * CellHeight), CellWidth, CellHeight);
            if (!_scroll.IsVisible(cell))
            {
                continue;
            }

            if (Equals(Hover, entry.Path))
            {
                canvas.Fill(cell.Inset(3f, 3f), 12f, Theme.Hover);
            }

            var place = Box.Centered(cell.CenterX, cell.Y + 12f + (Icon / 2f), Icon, Icon);
            if (Picture(entry.Path) is { } picture)
            {
                canvas.Image(picture, WindowGrid.Fit(place, (picture.Width, picture.Height)));
            }
            else
            {
                canvas.Fill(place.Inset(6f, 6f), 10f, Theme.Control);
            }

            canvas.Text(
                entry.Name, new Box(cell.X + 6f, place.Bottom + 4f, cell.Width - 12f, 32f), 11f, Theme.Text, align: Align.Center, wrap: true);
            Zone(_scroll.Clip(cell), entry.Path, () => Run(entry.Path));
        }

        canvas.PopClip();
        _scroll.DrawBar(canvas, Theme);
    }

    private void Run(string path)
    {
        _shell.Popups.CloseAll();
        _shell.Launch(path);
    }

    /// <summary>Эскиз файла: загружается, когда ячейка впервые показана.</summary>
    private Pixels? Picture(string path)
    {
        if (_pictures.TryGetValue(path, out var known))
        {
            return known;
        }

        _pictures[path] = null;
        var folder = _path;
        Host.Background(
            () =>
            {
                _gate.Wait();
                try
                {
                    return AppCatalog.LoadThumbnail(path, (int)MathF.Ceiling(Icon * Host.Scale));
                }
                finally
                {
                    _gate.Release();
                }
            },
            image =>
            {
                if (image is not null && folder == _path && _pictures.ContainsKey(path))
                {
                    _pictures[path] = new Pixels(image.Width, image.Height, image.Pixels);
                    Invalidate();
                }
            });
        return null;
    }

    protected override void OnHidden() => ReleasePictures();

    private void ReleasePictures()
    {
        foreach (var picture in _pictures.Values.OfType<Pixels>())
        {
            Host.Canvas.Forget(picture);
        }

        _pictures.Clear();
    }

    public override void Dispose()
    {
        base.Dispose();
        _gate.Dispose();
    }
}
