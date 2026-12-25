namespace LiquidShell.Core.Search;

/// <summary>
/// Отличает программы, ради которых открывают Launchpad, от служебных ярлыков: деинсталляторов,
/// справки, инструментов администратора. Такие по умолчанию скрыты, но их находит поиск
/// и можно вернуть вручную.
/// </summary>
public static class AppClutter
{
    private static readonly string[] Names =
    [
        "uninstall", "documentation", "manual", "readme", "release notes", "command prompt", "additional tools", "pydoc", "сайт игры",
    ];

    private static readonly string[] NameStarts = ["удалить ", "деинсталл", "справка ", "руководство ", "сайт "];

    private static readonly string[] Identifiers =
    [
        "MicrosoftWindows.Client.", "Microsoft.Windows.AdministrativeTools", "Microsoft.Windows.Shell.RunDialog",
        "Microsoft.WindowsFeedbackHub_", "Microsoft.GetHelp_", "Microsoft.Windows.DevHome_",
    ];

    // Из папки Windows пользователю нужны только эти программы
    private static readonly string[] SystemPrograms = ["taskmgr.exe", "cmd.exe", "powershell.exe", "mstsc.exe", "mspaint.exe", "notepad.exe", "calc.exe"];

    /// <summary>Деинсталлятор: его не показывает даже поиск, чтобы не удалить программу по ошибке.</summary>
    public static bool IsUninstaller(string name, string? target)
    {
        var file = Path.GetFileName(target) ?? "";
        return name.Contains("uninstall", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("Удалить ", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("Деинсталл", StringComparison.OrdinalIgnoreCase)
            || file.StartsWith("unins", StringComparison.OrdinalIgnoreCase);
    }

    /// <param name="windows">Папка Windows.</param>
    public static bool IsClutter(string id, string name, string? target, string windows)
    {
        if (IsUninstaller(name, target)
            || Names.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase))
            || NameStarts.Any(word => name.StartsWith(word, StringComparison.OrdinalIgnoreCase))
            || Identifiers.Any(start => id.StartsWith(start, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (string.IsNullOrEmpty(target))
        {
            return false;
        }

        if (target.Contains(@"\Windows Kits\", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var file = Path.GetFileName(target);
        return target.StartsWith(windows.TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase)
            && (!SystemPrograms.Contains(file, StringComparer.OrdinalIgnoreCase)
                || target.Contains(@"\syswow64\", StringComparison.OrdinalIgnoreCase)
                || (IsConsole(file) && !id.EndsWith(file, StringComparison.OrdinalIgnoreCase))); // ярлык чужой программы, открывающий консоль
    }

    private static bool IsConsole(string file) =>
        file.Equals("cmd.exe", StringComparison.OrdinalIgnoreCase) || file.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase);
}