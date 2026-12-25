namespace LiquidShell.Core.Settings;

/// <summary>Папка с программами в Launchpad.</summary>
/// <param name="Apps">Имена программ в том порядке, в каком их складывали.</param>
public sealed record AppFolder(string Name, IReadOnlyList<string> Apps)
{
    public bool Has(string id) => Apps.Contains(id, StringComparer.OrdinalIgnoreCase);

    // Списки сравниваются по содержимому, а не по ссылке
    public bool Equals(AppFolder? other) => other is not null && Name == other.Name && Apps.SequenceEqual(other.Apps);

    public override int GetHashCode() => HashCode.Combine(Name, Apps.Count);

    /// <summary>Перекладывает программу в другую папку. Пустые папки исчезают.</summary>
    /// <param name="folder">Номер папки; null — вернуть программу на общие страницы.</param>
    public static AppFolder[] Move(IReadOnlyList<AppFolder> folders, string id, int? folder) =>
    [
        .. folders.Select((item, index) => item with
        {
            Apps = index == folder ? item.Has(id) ? item.Apps : [.. item.Apps, id]
                : [.. item.Apps.Where(app => !string.Equals(app, id, StringComparison.OrdinalIgnoreCase))],
        }).Where(item => item.Apps.Count > 0),
    ];

    /// <summary>Убирает повторы и пустые папки.</summary>
    public static AppFolder[] Clean(IReadOnlyList<AppFolder>? folders)
    {
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return
        [
            .. (folders ?? []).Where(folder => folder is not null)
                .Select(folder => new AppFolder((folder.Name ?? "").Trim(), [.. (folder.Apps ?? []).Where(id => !string.IsNullOrWhiteSpace(id) && known.Add(id))]))
                .Where(folder => folder.Apps.Count > 0),
        ];
    }
}

/// <summary>Своя команда для поиска: одно слово открывает всё из списка.</summary>
/// <param name="Items">Программы, файлы, папки и адреса сайтов.</param>
public sealed record UserCommand(string Name, IReadOnlyList<string> Items)
{
    public bool Equals(UserCommand? other) => other is not null && Name == other.Name && Items.SequenceEqual(other.Items);

    public override int GetHashCode() => HashCode.Combine(Name, Items.Count);

    /// <summary>Адрес сайта в полном виде; null, если это не адрес.</summary>
    public static string? AddressOf(string text)
    {
        text = text.Trim();
        var full = text.Contains("://", StringComparison.Ordinal) ? text : "https://" + text;
        return !text.Contains(' ') && Uri.TryCreate(full, UriKind.Absolute, out var address) && (address.Scheme is "http" or "https")
            && address.Host.Contains('.') && !address.Host.EndsWith('.') ? full : null;
    }

    internal static UserCommand[] Clean(IReadOnlyList<UserCommand>? commands) =>
    [
        .. (commands ?? []).Where(command => !string.IsNullOrWhiteSpace(command?.Name))
            .Select(command => new UserCommand(command.Name.Trim(), [.. (command.Items ?? []).Where(item => !string.IsNullOrWhiteSpace(item)).Distinct(StringComparer.OrdinalIgnoreCase)]))
            .Where(command => command.Items.Count > 0),
    ];
}
