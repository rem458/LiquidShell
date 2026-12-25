using System.IO.Enumeration;
using LiquidShell.Core.Settings;

namespace LiquidShell.Core.Rules;

/// <summary>Решает по имени программы, можно ли оформлять её окна.</summary>
public sealed class ProcessRules(WindowStyleSettings settings)
{
    private const string Extension = ".exe";

    private readonly bool _include = settings.Mode == ProcessListMode.Include;
    private readonly string[] _names =
        [.. (settings.Mode == ProcessListMode.Include ? settings.Included : settings.Excluded).Select(Trim)];

    /// <param name="processName">Имя файла программы или null, если Windows его не сообщила.</param>
    public bool Allows(string? processName)
    {
        if (string.IsNullOrEmpty(processName))
        {
            return false; // неизвестную программу безопаснее не трогать
        }

        var name = Trim(processName);
        var listed = Array.Exists(_names, pattern => FileSystemName.MatchesSimpleExpression(pattern, name));
        return listed == _include;
    }

    private static string Trim(string name) =>
        name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) ? name[..^Extension.Length] : name;
}
