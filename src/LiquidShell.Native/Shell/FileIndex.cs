using System.Globalization;
using System.Runtime.InteropServices;
using LiquidShell.Core.Search;

namespace LiquidShell.Native.Shell;

/// <summary>Найденный файл или папка.</summary>
public sealed record FoundFile(string Path, string Name, bool IsFolder, DateTime Modified);

/// <summary>
/// Поиск файлов по готовому списку, который Windows ведёт для Проводника. Сами мы диск не читаем,
/// поэтому находится то, что входит в этот список. Методы медленные, вызывать в фоне.
/// </summary>
public static class FileIndex
{
    private const int ContentLength = 4; // короче искать внутри документов незачем: совпадёт почти всё

    /// <summary>Отвечает ли служба поиска Windows.</summary>
    public static bool IsAvailable => Query("System.FileName LIKE '%a%'", 1) is not null;

    /// <returns>Пустой список, если ничего не нашлось или поиск Windows отключён.</returns>
    public static IReadOnlyList<FoundFile> Find(string query, int limit)
    {
        var words = FileRank.Words(query);
        if (words.Count == 0)
        {
            return [];
        }

        var found = Query(string.Join(" AND ", words.Select(word => $"System.FileName LIKE '%{word}%'")), limit * 8);
        if (found is null)
        {
            return [];
        }

        var files = FileRank.Order(query, found, file => file.Name, file => file.Modified).Take(limit).ToList();
        if (files.Count < limit && words.Any(word => word.Length >= ContentLength))
        {
            // В именах нашлось мало: смотрим внутри документов
            var inside = Query(string.Join(" AND ", words.Select(word => $"CONTAINS(System.Search.Contents, '\"{word}*\"')")), limit * 4);
            files.AddRange((inside ?? []).Where(file => files.TrueForAll(known => known.Path != file.Path)).Take(limit - files.Count));
        }

        return files;
    }

    private static List<FoundFile>? Query(string condition, int limit)
    {
        // Служебные папки программ пользователю не нужны
        var program = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + @"\AppData";
        object? connection = null;
        object? rows = null;
        try
        {
            connection = Activator.CreateInstance(Type.GetTypeFromProgID("ADODB.Connection", throwOnError: true)!)!;
            dynamic database = connection;
            database.Open("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';");
            rows = database.Execute(
                $"SELECT TOP {limit} System.ItemPathDisplay, System.ItemUrl, System.DateModified, System.ItemType FROM SystemIndex " +
                $"WHERE SCOPE='file:' AND {condition} " +
                "AND NOT SCOPE='file:" + profile.Replace('\\', '/') + "' AND NOT SCOPE='file:" + program.Replace('\\', '/') + "' " +
                "ORDER BY System.DateModified DESC");
            dynamic table = rows!;
            var result = new List<FoundFile>();
            while (!(bool)table.EOF)
            {
                // Показанный путь переведён («Пользователи»), настоящий есть в адресе
                if (table.Fields.Item(1).Value is string url && ToPath(url) is { } path && IsVisible(path))
                {
                    var type = table.Fields.Item(3).Value as string;
                    var modified = table.Fields.Item(2).Value is DateTime time ? DateTime.SpecifyKind(time, DateTimeKind.Utc).ToLocalTime() : default;
                    result.Add(new FoundFile(path, Path.GetFileName(path), type == "Directory", modified));
                }

                table.MoveNext();
            }

            return result;
        }
        catch (Exception error) when (error is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return null; // поиск Windows отключён или перестраивает список
        }
        finally
        {
            foreach (var item in (object?[])[rows, connection])
            {
                if (item is not null)
                {
                    Marshal.FinalReleaseComObject(item);
                }
            }
        }
    }

    internal static string? ToPath(string url) =>
        url.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ? url[5..].Replace('/', '\\') is var path && !path.StartsWith(@"\\\", StringComparison.Ordinal)
            ? path
            : path.TrimStart('\\')
        : null;

    /// <summary>Файл на месте и не служебный. Список Windows отстаёт от диска.</summary>
    private static bool IsVisible(string path)
    {
        try
        {
            return (File.GetAttributes(path) & (FileAttributes.Hidden | FileAttributes.System)) == 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}