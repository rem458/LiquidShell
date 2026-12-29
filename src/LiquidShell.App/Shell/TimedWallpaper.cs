using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiquidShell.Core.Festive;
using LiquidShell.Core.Imaging;
using LiquidShell.Core.Safety;
using LiquidShell.Native.Shell;

namespace LiquidShell.App.Shell;

/// <summary>
/// Меняет обои от утра к ночи. Прежние записаны в журнал и возвращаются при выключении, выходе и сбое.
/// Если пользователь сам поставит другую картинку, программа уступает и выключает смену.
/// </summary>
internal sealed class TimedWallpaper
{
    private const int Version = 1; // другой рисунок — другие файлы

    private readonly ShellController _shell;
    private readonly SessionJournal _journal;
    private string? _set;
    private bool _busy;

    public TimedWallpaper(ShellController shell, SessionJournal journal)
    {
        (_shell, _journal) = (shell, journal);
        shell.Host.Every(20, Apply);
    }

    /// <summary>Обращения к Windows: тесты подставляют свои, чтобы не менять настоящие обои.</summary>
    internal Func<(bool IsPicture, IReadOnlyList<MonitorWallpaper> Current)>? Read { get; set; }

    internal Func<string, bool> Set { get; set; } = DesktopWallpaper.Set;

    internal Func<WallpaperBackup, bool> Restore { get; set; } = DesktopWallpaper.Restore;

    internal Func<DateTime> Clock { get; set; } = () => DateTime.Now;

    internal string Folder { get; set; } = AppPaths.Wallpapers;

    /// <summary>Приводит обои в соответствие с настройкой и временем.</summary>
    public void Apply()
    {
        if (_busy || (Read is null && !_shell.OwnsDesktop))
        {
            return;
        }

        var options = _shell.Host.Settings.Shell.Lively;
        if (!options.WallpaperByTime)
        {
            Return();
            return;
        }

        if (_shell.Host.IsSuspended)
        {
            return; // смена обоев заметно нагружает Проводник: подождёт до конца игры
        }

        var part = DayParts.At(Clock());
        var picture = DayParts.PictureOf(options, part);
        var (width, height) = (_shell.Host.Screen.Width, _shell.Host.Screen.Height);
        var path = picture.Length > 0 && File.Exists(picture) ? picture : Path.Combine(Folder, $"{part}-{width}x{height}-{Version}.jpg".ToLowerInvariant());
        if (path == _set)
        {
            return;
        }

        _busy = true;
        _shell.Host.Background(() =>
        {
            if (!File.Exists(path))
            {
                Save(part, width, height, path);
            }

            return Read is { } read ? read() : (DesktopWallpaper.IsPicture, DesktopWallpaper.Read());
        }, now => Change(path, now.Item1, now.Item2), () => _busy = false);
    }

    private void Change(string path, bool isPicture, IReadOnlyList<MonitorWallpaper> current)
    {
        _busy = false;
        if (!_shell.Host.Settings.Shell.Lively.WallpaperByTime)
        {
            return;
        }

        if (_journal.Wallpaper is { } known)
        {
            if (!current.Any(item => Same(item.Path, known.Current)))
            {
                _journal.ForgetWallpaper(); // картинку выбрал пользователь: она и останется
                Refuse(Tr("Вы выбрали свои обои, поэтому смена по времени выключена"));
                return;
            }

            if (Same(known.Current, path))
            {
                _set = path; // программу перезапустили, а картинка уже на месте
                return;
            }
        }
        else if (!isPicture || current.Count == 0 || current.All(item => item.Path.Length == 0))
        {
            Refuse(Tr("Смена обоев работает, когда в параметрах Windows выбрана обычная картинка"));
            return;
        }

        var original = _journal.Wallpaper?.Original;
        _busy = true;
        _shell.Host.Background(() =>
        {
            _journal.RecordWallpaper(new WallpaperBackup(original ?? [.. current.Select(Keep)], path));
            return Set(path);
        }, done =>
        {
            _busy = false;
            _set = done ? path : null;
        }, () => _busy = false);
    }

    /// <summary>Файл прежних обоев могли удалить: тогда сохраняем копию, которую держит сама Windows.</summary>
    private MonitorWallpaper Keep(MonitorWallpaper item)
    {
        var copy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
        if (item.Path.Length == 0 || File.Exists(item.Path) || !File.Exists(copy))
        {
            return item;
        }

        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, "original.jpg");
        File.Copy(copy, path, overwrite: true);
        return item with { Path = path };
    }

    private void Return()
    {
        _set = null;
        if (_journal.Wallpaper is not { } backup)
        {
            return;
        }

        _busy = true;
        _shell.Host.Background(() =>
        {
            if (Restore(backup))
            {
                _journal.ForgetWallpaper();
            }

            return true;
        }, _ => _busy = false, () => _busy = false);
    }

    private void Refuse(string reason)
    {
        _set = null;
        _shell.Update(settings => settings with { Shell = settings.Shell with { Lively = settings.Shell.Lively with { WallpaperByTime = false } } });
        _shell.Notice.Show(Tr("Обои по времени суток"), reason);
    }

    private static bool Same(string first, string second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    internal static void Save(DayPart part, int width, int height, string path)
    {
        var pixels = WallpaperArt.Draw(part, width, height);
        var encoder = new JpegBitmapEncoder { QualityLevel = 95 };
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4)));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        AtomicFile.WriteAllBytes(path, stream.ToArray());
    }
}
