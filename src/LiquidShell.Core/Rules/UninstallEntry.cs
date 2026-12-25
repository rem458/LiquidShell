namespace LiquidShell.Core.Rules;

/// <summary>Запись из списка «Установленные приложения».</summary>
/// <param name="Folder">Папка программы, если она указана.</param>
/// <param name="Icon">Файл значка: часто это сама программа.</param>
/// <param name="Command">Команда удаления, как её записал установщик.</param>
public sealed record UninstallEntry(string Name, string Folder, string Icon, string Command)
{
    /// <summary>Находит запись, которая относится к программе. Сомнительные совпадения не годятся: удалить чужое хуже, чем не найти.</summary>
    /// <param name="name">Название программы в меню «Пуск».</param>
    /// <param name="target">Её файл.</param>
    public static UninstallEntry? Find(IReadOnlyList<UninstallEntry> entries, string name, string target)
    {
        var known = entries.Where(entry => entry.Command.Trim().Length > 0).ToList();
        var byIcon = known.Where(entry => Same(IconFile(entry.Icon), target)).ToList();
        if (byIcon.Count == 1)
        {
            return byIcon[0];
        }

        // Самая глубокая папка точнее: набор программ и одна из них могут лежать друг в друге
        var byFolder = known.Where(entry => Holds(entry.Folder, target)).OrderByDescending(entry => entry.Folder.Length).ToList();
        if (byFolder.Count > 0 && byFolder.Count(entry => Same(Trim(entry.Folder), Trim(byFolder[0].Folder))) == 1)
        {
            return byFolder[0];
        }

        var byName = known.Where(entry => Same(entry.Name.Trim(), name.Trim())).ToList();
        return byName.Count == 1 ? byName[0] : null;
    }

    /// <summary>Делит команду на файл и параметры. Путь с пробелами часто записан без кавычек.</summary>
    /// <param name="exists">Есть ли такой файл на диске.</param>
    public static (string File, string Arguments) Split(string command, Func<string, bool> exists)
    {
        command = command.Trim();
        if (command.StartsWith('"') && command.IndexOf('"', 1) is > 1 and var end)
        {
            return (command[1..end], command[(end + 1)..].Trim());
        }

        for (var space = command.IndexOf(' '); space > 0; space = command.IndexOf(' ', space + 1))
        {
            if (exists(command[..space]))
            {
                return (command[..space], command[(space + 1)..].Trim());
            }
        }

        if (exists(command) || command.IndexOf(' ') is not (> 0 and var first))
        {
            return (command, "");
        }

        return Installer(command[..first], command[(first + 1)..].Trim());
    }

    /// <summary>Установщик Windows с ключом /I открывает изменение программы, а нужно удаление.</summary>
    private static (string File, string Arguments) Installer(string file, string arguments) =>
        file.StartsWith("msiexec", StringComparison.OrdinalIgnoreCase) && arguments.StartsWith("/I", StringComparison.OrdinalIgnoreCase)
            ? (file, "/X" + arguments[2..])
            : (file, arguments);

    /// <summary>Лежит ли файл в папке программы. Корень диска и общие папки ничего не говорят.</summary>
    private static bool Holds(string folder, string file)
    {
        folder = Trim(folder);
        return folder.Count(symbol => symbol == '\\') >= 2
            && !folder.EndsWith(@"\System32", StringComparison.OrdinalIgnoreCase)
            && file.StartsWith(folder + '\\', StringComparison.OrdinalIgnoreCase);
    }

    private static string Trim(string folder) => folder.Trim().Trim('"').TrimEnd('\\');

    /// <summary>«C:\Папка\Программа.exe,0» — файл и номер значка в нём.</summary>
    private static string IconFile(string icon)
    {
        icon = icon.Trim().Trim('"');
        var comma = icon.LastIndexOf(',');
        return (comma > 0 && int.TryParse(icon[(comma + 1)..], out _) ? icon[..comma] : icon).Trim('"');
    }

    private static bool Same(string first, string second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
}
