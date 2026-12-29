using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using LiquidShell.Core.Settings;
using LiquidShell.Native.Devices;
using LiquidShell.Native.Shell;
using LiquidShell.Native.Windows;
using Vortice.DirectWrite;

namespace LiquidShell.App.Shell;

/// <summary>Недавно открытые файлы: тот же список, который ведёт сама Windows.</summary>
internal sealed class RecentFiles(ShellHost host)
{
    private const int Count = 12;
    private const int Checked = 60;

    /// <summary>Пути, начиная с самого свежего.</summary>
    public IReadOnlyList<string> Items { get; private set; } = [];

    /// <summary>Перечитывает список в фоне: ярлыков бывают сотни.</summary>
    public void Refresh()
    {
        if (!host.IsHeadless)
        {
            host.Background(() => Read(Environment.GetFolderPath(Environment.SpecialFolder.Recent)), SetSample);
        }
    }

    internal void SetSample(IReadOnlyList<string> files) => Items = files;

    internal static IReadOnlyList<string> Read(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return [];
        }

        return
        [
            .. new DirectoryInfo(folder).EnumerateFiles("*.lnk").OrderByDescending(link => link.LastWriteTimeUtc).Take(Checked)
                .Select(link => Shortcut.Read(link.FullName)?.Target ?? "")
                .Where(path => path.Length > 3 && !path.StartsWith(@"\\", StringComparison.Ordinal) && File.Exists(path)) // выключенный сетевой диск отвечал бы минуту
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(Count),
        ];
    }
}

/// <summary>Файлы, которые недавно открывала каждая программа. Читаются в фоне, когда курсор подходит к значку.</summary>
internal sealed class AppRecents(ShellHost host)
{
    private const int Count = 6;
    private const int Fresh = 15_000;

    private readonly Dictionary<string, (long Time, IReadOnlyList<string> Files)> _known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>То, что уже прочитано.</summary>
    public IReadOnlyList<string> Of(string app) => _known.TryGetValue(app, out var known) ? known.Files : [];

    public void Prepare(string app)
    {
        if (host.IsHeadless || (_known.TryGetValue(app, out var known) && Environment.TickCount64 - known.Time < Fresh))
        {
            return;
        }

        _known[app] = (Environment.TickCount64, Of(app)); // пока читается, второй раз не начинаем
        host.Background(() => Read(app), files => SetSample(app, files));
    }

    internal void SetSample(string app, IReadOnlyList<string> files) => _known[app] = (Environment.TickCount64, files);

    internal static IReadOnlyList<string> Read(string app) =>
    [
        .. AppDocuments.Read(app, Count * 3)
            .Where(path => !path.StartsWith(@"\\", StringComparison.Ordinal) && Path.Exists(path)).Take(Count),
    ];

    /// <summary>Подписи для меню: одинаковые имена различаются папкой.</summary>
    public static IEnumerable<(string Path, string Name)> Names(IReadOnlyList<string> files) => files.Select(path =>
    {
        var name = NameOf(path);
        return files.Count(other => name.Equals(NameOf(other), StringComparison.OrdinalIgnoreCase)) > 1 && Path.GetDirectoryName(path.TrimEnd('\\')) is { Length: > 0 } folder
            ? (path, $"{name} — {NameOf(folder)}")
            : (path, name);
    });

    public static string NameOf(string path) => Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } name ? name : path;
}

/// <summary>Пункты меню капли, которым нужно чуть больше одной строки.</summary>
internal sealed class SystemMenu(ShellController shell)
{
    public RecentFiles Recent { get; } = new(shell.Host);

    internal Func<nint, int> ProcessOf { get; set; } = window => WindowInspector.ProcessOf(window, exact: true);

    /// <summary>Завершает процессы: тесты подставляют своё.</summary>
    internal Func<IReadOnlyList<int>, bool> Kill { get; set; } = KillAll;

    public IReadOnlyList<MenuEntry> RecentEntries()
    {
        if (Recent.Items.Count == 0)
        {
            return [new(Tr("Недавних файлов нет"))];
        }

        return
        [
            .. AppRecents.Names(Recent.Items).Select(file => new MenuEntry(file.Name, () => shell.Launch(file.Path))),
            MenuEntry.Separator,
            new(Tr("Все недавние…"), () => shell.Launch("explorer.exe", "shell:Recent")),
        ];
    }

    /// <summary>Программы, которые можно завершить. Второй шаг нужен, чтобы не потерять несохранённое случайным щелчком.</summary>
    public IReadOnlyList<MenuEntry> QuitEntries()
    {
        var running = shell.Apps.Running.Where(app => app.Windows.Count > 0 && !app.App.Id.Equals("Microsoft.Windows.Explorer", StringComparison.OrdinalIgnoreCase)).ToList();
        return running.Count == 0 ? [new(Tr("Открытых программ нет"))] :
        [
            .. running.Select(app => new MenuEntry(app.App.Name)
            {
                Children = () =>
                [
                    new(Tr("Несохранённое пропадёт")),
                    new(Tr("Завершить"), () => Quit(app)),
                ],
            }),
            MenuEntry.Separator,
            new(Tr("Диспетчер задач"), () => shell.Launch("taskmgr.exe")) { Shortcut = "Ctrl+Shift+Esc" },
        ];
    }

    private void Quit(RunningApp app)
    {
        IReadOnlyList<int> processes = [.. app.Windows.Select(window => ProcessOf(window.Handle)).Where(id => id != 0 && id != Environment.ProcessId).Distinct()];
        if (processes.Count == 0)
        {
            app.Windows.ToList().ForEach(window => WindowActions.CloseWindow(window.Handle)); // спящее приложение из Магазина: закроет его сама Windows
            return;
        }

        shell.Host.Background(() => Kill(processes), done =>
        {
            if (!done)
            {
                shell.Notice.Show(app.App.Name, Tr("Windows не дала её завершить: программа запущена с правами администратора"));
            }
        });
    }

    private static bool KillAll(IReadOnlyList<int> processes)
    {
        var done = true;
        foreach (var id in processes)
        {
            try
            {
                using var process = Process.GetProcessById(id);
                process.Kill();
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException)
            {
                // Уже закрылась сама
            }
            catch (Win32Exception)
            {
                done = false;
            }
        }

        return done;
    }
}

/// <summary>«Об этом компьютере»: модель, процессор, видеокарта, память, диск.</summary>
internal sealed class AboutPanel : GlassPanel
{
    private const float PanelWidth = 330f;
    private const float PanelHeight = 402f;
    private const int Escape = 0x1B;

    private readonly ShellController _shell;
    private ComputerInfo? _info;

    public AboutPanel(ShellController shell)
        : base(shell.Host, "LiquidShell.About") => _shell = shell;

    protected override GlassPreset Preset => Host.Settings.ControlCenter with { CornerRadius = 26f };

    protected override float OverlayStrength => Math.Min(1f, Host.Settings.GlassTint + 0.2f);

    protected override System.Numerics.Vector2 EntranceOrigin => new(0.5f, 0.5f);

    public void Show()
    {
        SetArea(new Box(MathF.Round((Host.ScreenWidth - PanelWidth) / 2f), MathF.Round((Host.ScreenHeight - PanelHeight) * 0.42f), PanelWidth, PanelHeight));
        if (!Host.IsHeadless)
        {
            Host.Background(ComputerInfo.Read, SetSample);
        }

        _shell.Popups.Open(this, "компьютер");
    }

    internal void SetSample(ComputerInfo info)
    {
        _info = info;
        Invalidate();
    }

    protected override void Draw(Canvas canvas)
    {
        Zone(new Box(0f, 0f, Area.Width, Area.Height), "фон", () => { });
        canvas.Glyph(Glyphs.Computer, new Box(0f, 26f, Area.Width, 74f), 62f, Theme.Text);
        if (_info is not { } info)
        {
            return;
        }

        canvas.Text(info.Model.Length > 0 ? info.Model : Tr("Этот компьютер"), new Box(20f, 110f, Area.Width - 40f, 30f), 20f, Theme.Text, FontWeight.SemiBold, Align.Center);
        canvas.Text(info.Windows, new Box(20f, 138f, Area.Width - 40f, 20f), 12f, Theme.Secondary, align: Align.Center);
        const double gigabyte = 1024d * 1024 * 1024;
        (string Name, string Value)[] rows =
        [
            (Tr("Процессор"), info.Processor), (Tr("Видеокарта"), Host.Graphics.AdapterName), (Tr("Память"), Trf($"{Math.Round(info.Memory):0} ГБ")),
            (Tr("Экран"), $"{Host.Screen.Width} × {Host.Screen.Height}"),
            (Tr("Диск"), Trf($"свободно {info.DiskFree / gigabyte:0} из {info.DiskSize / gigabyte:0} ГБ")),
        ];
        var y = 178f;
        foreach (var (name, value) in rows)
        {
            canvas.Text(name, new Box(20f, y, 92f, 24f), 12.5f, Theme.Secondary, align: Align.Right);
            canvas.Text(value, new Box(122f, y, Area.Width - 142f, 24f), 12.5f, Theme.Text, FontWeight.Medium);
            y += 27f;
        }

        var more = Box.Centered(Area.Width / 2f, Area.Height - 38f, 150f, 32f);
        canvas.Fill(more, 16f, Equals(Hover, "подробнее") ? Theme.ControlStrong : Theme.Control);
        canvas.Text(Tr("Подробнее…"), more, 13f, Theme.Text, FontWeight.Medium, Align.Center);
        Zone(more, "подробнее", () =>
        {
            _shell.Popups.CloseAll();
            _shell.Launch("ms-settings:about");
        });
    }

    protected override void OnKey(int key)
    {
        if (key == Escape)
        {
            _shell.Popups.CloseAll();
        }
    }
}
