using System.Diagnostics;
using System.Globalization;
using System.IO;
using LiquidShell.App.Safety;
using LiquidShell.Core.Settings;
using LiquidShell.Native.Shell;
using Microsoft.Win32;

namespace LiquidShell.App.Setup;

/// <summary>Куда ставится программа. Тесты подставляют свои папки и раздел реестра.</summary>
/// <param name="Entry">Раздел HKCU со списком «Установленные приложения».</param>
/// <param name="IsReal">Настоящая установка: можно останавливать программу и менять задачу входа.</param>
internal sealed record SetupPlace(string Program, string Data, string Shortcut, string Entry, bool IsReal)
{
    public static SetupPlace User { get; } = new(
        Autostart.InstalledPath, AppPaths.Data,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "LiquidShell.lnk"),
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall\LiquidShell", IsReal: true);

    public string Settings => Path.Combine(Data, "settings.json");
}

/// <summary>
/// Ставит, обновляет и удаляет программу для текущего пользователя. Права администратора не нужны:
/// всё лежит в его папке, его меню «Пуск» и его разделе реестра.
/// </summary>
/// <param name="source">Файл, из которого идёт установка.</param>
internal sealed class Installer(SetupPlace place, string source)
{
    public const string RemoveArgument = "--uninstall";
    public const string InstallArgument = "--install";
    public const string QuietArgument = "--quiet";

    /// <summary>Работать прямо из этого файла, ничего не устанавливая.</summary>
    public const string PortableArgument = "--portable";

    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(8);

    public SetupPlace Place => place;

    /// <summary>Установленная версия или null.</summary>
    public Version? Installed => File.Exists(place.Program) ? VersionOf(place.Program) : null;

    public Version Current { get; } = VersionOf(source);

    /// <summary>Сколько места займёт программа, в мегабайтах.</summary>
    public int Megabytes => (int)Math.Ceiling(new FileInfo(source).Length / 1048576.0);

    /// <summary>Копирует программу и записывает её в меню «Пуск» и список приложений.</summary>
    /// <param name="settings">Выбранные настройки; null — оставить прежние.</param>
    /// <param name="autostart">Запускать вместе с Windows; null — оставить как было.</param>
    /// <param name="progress">Доля сделанного от 0 до 1. Вызывается в том же потоке.</param>
    public void Install(AppSettings? settings, bool? autostart, Action<double> progress)
    {
        if (place.IsReal)
        {
            StopRunning();
        }

        progress(0.05);
        if (!string.Equals(source, place.Program, StringComparison.OrdinalIgnoreCase))
        {
            CopyProgram(share => progress(0.05 + (share * 0.85)));
        }

        if (settings is not null)
        {
            new SettingsStore(place.Settings).Save(settings);
        }

        Register(place);
        if (place.IsReal && autostart is { } enabled)
        {
            if (enabled)
            {
                Autostart.Register(place.Program);
            }
            else
            {
                Autostart.Disable();
            }
        }

        progress(1);
    }

    /// <summary>Удаляет программу.</summary>
    /// <param name="withData">Удалить и настройки, журнал, тексты песен, закреплённое в буфере обмена.</param>
    public void Remove(bool withData)
    {
        if (place.IsReal)
        {
            StopRunning();
            SafeRevert.Run(AppPaths.Journal); // панель задач должна вернуться, даже если прошлый запуск оборвался
            Autostart.Disable();
        }

        File.Delete(place.Shortcut);
        Registry.CurrentUser.DeleteSubKeyTree(place.Entry, throwOnMissingSubKey: false);
        if (withData && Directory.Exists(place.Data))
        {
            Directory.Delete(place.Data, recursive: true);
        }

        var folder = Path.GetDirectoryName(place.Program)!;
        string[] files = [place.Program, place.Program + ".old", place.Program + ".new", place.Program + ".previous"];
        if (string.Equals(source, place.Program, StringComparison.OrdinalIgnoreCase))
        {
            DeleteLater(files, folder); // работающий файл Windows удалить не даёт
            return;
        }

        foreach (var file in files)
        {
            File.Delete(file);
        }

        if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
        {
            Directory.Delete(folder);
        }
    }

    /// <summary>Записывает программу в меню «Пуск» и в «Установленные приложения».</summary>
    public static void Register(SetupPlace place)
    {
        Shortcut.Create(place.Shortcut, place.Program, Tr("Строка меню, Dock и панели на стекле"));
        using var key = Registry.CurrentUser.CreateSubKey(place.Entry);
        key.SetValue("DisplayName", "LiquidShell");
        key.SetValue("DisplayVersion", VersionOf(place.Program).ToString(3));
        key.SetValue("Publisher", "rem458");
        key.SetValue("DisplayIcon", place.Program);
        key.SetValue("InstallLocation", Path.GetDirectoryName(place.Program)!);
        key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
        key.SetValue("UninstallString", $"\"{place.Program}\" {RemoveArgument}");
        key.SetValue("QuietUninstallString", $"\"{place.Program}\" {RemoveArgument} {QuietArgument}");
        key.SetValue("EstimatedSize", (int)(new FileInfo(place.Program).Length / 1024), RegistryValueKind.DWord);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    public void Launch() => Process.Start(new ProcessStartInfo(place.Program) { UseShellExecute = false })?.Dispose();

    private void CopyProgram(Action<double> progress)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(place.Program)!);
        var fresh = place.Program + ".new";
        using (var from = File.OpenRead(source))
        using (var to = File.Create(fresh))
        {
            var buffer = new byte[1024 * 1024];
            for (var read = from.Read(buffer); read > 0; read = from.Read(buffer))
            {
                to.Write(buffer, 0, read);
                progress((double)to.Length / from.Length);
            }
        }

        Autostart.Replace(fresh, place.Program);
    }

    /// <summary>Просит работающую программу закрыться и ждёт, пока она вернёт обычный вид Windows.</summary>
    private static void StopRunning()
    {
        // Скачанный файл могли переименовать: «LiquidShell (1).exe»
        var others = Process.GetProcesses()
            .Where(process => process.Id != Environment.ProcessId && process.ProcessName.StartsWith("LiquidShell", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var stopped = new HashSet<string>();
        foreach (var process in others)
        {
            if (!EventWaitHandle.TryOpenExisting(WatchdogSignals.Stop(process.Id), out var stop))
            {
                continue; // это сторож: он закроется следом
            }

            using (stop)
            {
                stop.Set();
            }

            stopped.Add(process.ProcessName);
            if (!process.WaitForExit(StopTimeout))
            {
                process.Kill(); // зависла: обычный вид вернёт сторож
            }
        }

        foreach (var process in others)
        {
            if (stopped.Contains(process.ProcessName))
            {
                process.WaitForExit(StopTimeout);
            }

            process.Dispose();
        }
    }
    private static void DeleteLater(string[] files, string folder)
    {
        var list = string.Join(' ', files.Select(file => $"\"{file}\""));
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            // Пауза: этот процесс должен успеть закрыться. rmdir без ключей не тронет папку, если в ней что-то осталось
            Arguments = $"/d /c \"ping -n 4 127.0.0.1 >nul & del /f /q {list} & rmdir \"{folder}\"\"",
            CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory,
        })?.Dispose();
    }

    private static Version VersionOf(string path)
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
    }
}