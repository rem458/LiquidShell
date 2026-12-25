using System.Text.Json;
using System.Text.Json.Nodes;

namespace LiquidShell.Core.Settings;

/// <summary>
/// Настройки в файле для другого компьютера. Имя пользователя в него не попадает: пути внутри его папки
/// записываются от %USERPROFILE% и на новом месте раскрываются в папку нового пользователя.
/// </summary>
public static class SettingsTransfer
{
    private const string Program = "LiquidShell";
    private const string Home = "%USERPROFILE%";

    /// <param name="profile">Папка пользователя.</param>
    public static string Export(AppSettings settings, Version version, string profile) => new JsonObject
    {
        ["Program"] = Program,
        ["Version"] = version.ToString(3),
        ["Settings"] = Replace(JsonSerializer.SerializeToNode(settings, SettingsStore.Options), text => MoveRoot(text, profile, Home)),
    }.ToJsonString(SettingsStore.Options);

    /// <summary>Читает такой файл. Папки и файлы, которых на этом компьютере нет, пропускаются.</summary>
    /// <param name="exists">Есть ли файл или папка с таким путём.</param>
    /// <exception cref="FormatException">Это не файл настроек программы.</exception>
    public static AppSettings Import(string text, string profile, Predicate<string> exists)
    {
        AppSettings? settings = null;
        try
        {
            if (JsonNode.Parse(text) is JsonObject root && root["Program"]?.ToString() == Program && root["Settings"] is JsonObject content)
            {
                settings = Replace(content.DeepClone(), value => MoveRoot(value, Home, profile)).Deserialize<AppSettings>(SettingsStore.Options);
            }
        }
        catch (JsonException)
        {
            // Ответ ниже один на все виды порчи
        }

        if (settings is null)
        {
            throw new FormatException(Tr("Это не файл настроек LiquidShell или он повреждён."));
        }

        settings = settings.Normalized();
        var shell = settings.Shell;
        return settings with
        {
            Shell = shell with
            {
                Pinned = shell.Pinned?.Where(id => !Path.IsPathFullyQualified(id) || exists(id)).ToArray(),
                DockFolders = shell.DockFolders?.Where(exists.Invoke).ToArray(),
                LaunchpadAdded = [.. shell.LaunchpadAdded.Where(exists.Invoke)],
                Commands = [.. shell.Commands.Select(command => command with { Items = [.. command.Items.Where(IsSafe)] }).Where(command => command.Items.Count > 0)],
            },
        };

        // Файл мог прислать другой человек: команды из него открывают только сайты и то, что уже есть на этом компьютере
        bool IsSafe(string item) => item.Contains("://", StringComparison.Ordinal) ? UserCommand.AddressOf(item) is not null
            : !item.StartsWith(@"\\", StringComparison.Ordinal) && !item.StartsWith("//", StringComparison.Ordinal) && (!Path.IsPathFullyQualified(item) || exists(item));
    }

    private static string MoveRoot(string text, string from, string to) =>
        text.StartsWith(from, StringComparison.OrdinalIgnoreCase) && (text.Length == from.Length || text[from.Length] is '\\' or '/')
            ? to + text[from.Length..] : text;

    private static JsonNode? Replace(JsonNode? node, Func<string, string> change)
    {
        switch (node)
        {
            case JsonObject item:
                foreach (var (name, value) in item.ToArray())
                {
                    if (value is JsonValue plain && plain.TryGetValue<string>(out var text))
                    {
                        item[name] = change(text);
                    }
                    else
                    {
                        Replace(value, change);
                    }
                }

                break;

            case JsonArray list:
                for (var i = 0; i < list.Count; i++)
                {
                    if (list[i] is JsonValue plain && plain.TryGetValue<string>(out var text))
                    {
                        list[i] = change(text);
                    }
                    else
                    {
                        Replace(list[i], change);
                    }
                }

                break;
        }

        return node;
    }
}
