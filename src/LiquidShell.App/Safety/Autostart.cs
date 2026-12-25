using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;
using LiquidShell.App.Setup;
using Microsoft.Win32;

namespace LiquidShell.App.Safety;

/// <summary>
/// Запуск вместе с Windows через задачу входа. Обычную автозагрузку Проводник
/// откладывает на несколько секунд, а задача стартует одновременно с ним.
/// </summary>
internal static class Autostart
{
    /// <summary>Параметр, с которым программу запускает задача входа.</summary>
    public const string Argument = "--logon";

    /// <summary>Параметр для включения и выключения из командной строки: --autostart on или off.</summary>
    public const string SwitchArgument = "--autostart";

    private const string TaskName = "LiquidShell";
    private const string FileName = "LiquidShell.exe";

    /// <summary>Постоянное место программы: папку, из которой её запустили, могут удалить.</summary>
    public static string InstalledPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "LiquidShell", FileName);

    public static bool IsEnabled => RunScheduler("/query", "/tn", TaskName) == 0;

    /// <summary>Копирует программу в постоянное место и создаёт задачу входа.</summary>
    /// <exception cref="InvalidOperationException">Windows отказалась создать задачу.</exception>
    public static void Enable()
    {
        var program = Install();
        if (IsSingleFile)
        {
            Installer.Register(SetupPlace.User); // иначе копию потом не найти и не удалить
        }

        Register(program);
    }

    /// <summary>Создаёт задачу входа для уже установленной программы.</summary>
    public static void Register(string program)
    {
        var file = Path.Combine(Path.GetTempPath(), $"liquidshell-{Guid.NewGuid():N}.xml");
        try
        {
            using var user = WindowsIdentity.GetCurrent();
            File.WriteAllText(file, CreateTask(program, user.Name), Encoding.Unicode);
            if (RunScheduler("/create", "/tn", TaskName, "/xml", file, "/f") != 0)
            {
                throw new InvalidOperationException(Tr("Планировщик заданий Windows не создал задачу входа"));
            }
        }
        finally
        {
            File.Delete(file);
        }

        RemoveOldEntry();
    }

    public static void Disable()
    {
        RemoveOldEntry();
        if (IsEnabled && RunScheduler("/delete", "/tn", TaskName, "/f") != 0)
        {
            throw new InvalidOperationException(Tr("Планировщик заданий Windows не удалил задачу входа"));
        }
    }

    /// <summary>Описание задачи в формате планировщика.</summary>
    internal static string CreateTask(string program, string user)
    {
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var task = new XElement(ns + "Task", new XAttribute("version", "1.2"),
            new XElement(ns + "Triggers",
                new XElement(ns + "LogonTrigger", new XElement(ns + "Enabled", true), new XElement(ns + "UserId", user))),
            new XElement(ns + "Principals",
                new XElement(ns + "Principal", new XAttribute("id", "Author"),
                    new XElement(ns + "UserId", user),
                    new XElement(ns + "LogonType", "InteractiveToken"),
                    new XElement(ns + "RunLevel", "LeastPrivilege"))),
            new XElement(ns + "Settings",
                new XElement(ns + "MultipleInstancesPolicy", "IgnoreNew"),
                new XElement(ns + "DisallowStartIfOnBatteries", false),
                new XElement(ns + "StopIfGoingOnBatteries", false),
                new XElement(ns + "ExecutionTimeLimit", "PT0S"), // без ограничения времени работы
                new XElement(ns + "Priority", 4)), // обычный приоритет: по умолчанию задачи получают пониженный
            new XElement(ns + "Actions", new XAttribute("Context", "Author"),
                new XElement(ns + "Exec",
                    new XElement(ns + "Command", program),
                    new XElement(ns + "Arguments", Argument))));
        return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" + task;
    }

    /// <summary>Сборка для разработки состоит из многих файлов, копировать один из них бессмысленно.</summary>
    public static bool IsSingleFile =>
        !File.Exists(Path.ChangeExtension(Environment.ProcessPath!, ".dll"));

    /// <returns>Путь, по которому программу нужно запускать.</returns>
    private static string Install()
    {
        var source = Environment.ProcessPath!;
        if (!IsSingleFile || string.Equals(source, InstalledPath, StringComparison.OrdinalIgnoreCase))
        {
            return source;
        }

        // Сначала полная копия рядом, затем замена: обрыв не оставит испорченный файл
        Directory.CreateDirectory(Path.GetDirectoryName(InstalledPath)!);
        var fresh = InstalledPath + ".new";
        File.Copy(source, fresh, overwrite: true);
        Replace(fresh, InstalledPath);
        return InstalledPath;
    }

    /// <summary>
    /// Заменяет файл программы. Пока Windows держит прежний, перезаписать его нельзя, зато можно
    /// переименовать: он удалится при следующем обновлении.
    /// </summary>
    internal static void Replace(string fresh, string target)
    {
        var old = target + ".old";
        try
        {
            File.Move(fresh, target, overwrite: true);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException)
        {
            File.Move(target, old, overwrite: true);
            File.Move(fresh, target);
        }

        try
        {
            File.Delete(old);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException)
        {
            // Прежняя программа ещё работает
        }
    }

    /// <summary>Версия 1.0 записывала себя в обычную автозагрузку.</summary>
    private static void RemoveOldEntry()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
        key?.DeleteValue("LiquidShell", throwOnMissingValue: false);
    }

    private static int RunScheduler(params string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(start)!;
        process.WaitForExit();
        return process.ExitCode;
    }
}
