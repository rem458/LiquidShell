using System.Diagnostics;
using System.Runtime.InteropServices;
using LiquidShell.Native.Devices;

namespace LiquidShell.Native.Shell;

/// <summary>Установленная программа из меню «Пуск».</summary>
/// <param name="Id">Идентификатор приложения Windows (AUMID) или путь к файлу.</param>
/// <param name="Name">Название.</param>
/// <param name="Target">Файл программы, если это не приложение из Магазина.</param>
public sealed record InstalledApp(string Id, string Name, string? Target)
{
    /// <summary>Адрес для проводника: по нему берётся значок и запускается программа.</summary>
    public string Location => Path.IsPathRooted(Id) && File.Exists(Id) ? Id : @"shell:AppsFolder\" + Id;

    /// <summary>Файл, у которого нужно взять значок, если у самой программы его нет: ярлык игры из Steam.</summary>
    public string? IconFile { get; init; }

    /// <summary>Файл программы на диске или null: у приложений из Магазина и ссылок его нет.</summary>
    public string? FilePath => new[] { Id, Target }.FirstOrDefault(path => path is not null && Path.IsPathRooted(path) && File.Exists(path));
}

/// <summary>Значок: BGRA сверху вниз, цвет умножен на прозрачность.</summary>
public sealed record IconImage(int Width, int Height, byte[] Pixels);

/// <summary>Список программ, их значки и запуск. Методы медленные, вызывать в фоне.</summary>
public static unsafe class AppCatalog
{
    private static readonly PropertyKey AppId = new(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);
    private static readonly PropertyKey LinkTarget = new(new Guid("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25"), 2);
    private static readonly Guid EnumItems = new("94f60519-2850-4924-aa5a-d15e84868039");

    /// <summary>Все программы, которые показывает меню «Пуск».</summary>
    public static IReadOnlyList<InstalledApp> Load()
    {
        var folder = Item("shell:AppsFolder");
        var handler = EnumItems;
        var id = typeof(IEnumShellItems).GUID;
        folder.BindToHandler(0, ref handler, ref id, out var enumerator);
        var items = (IEnumShellItems)enumerator;
        var links = LinkFiles();
        var apps = new List<InstalledApp>();
        while (items.Next(1, out var item, out _) == 0)
        {
            const int parentRelativeParsing = unchecked((int)0x80018001);
            item.GetDisplayName(0, out var name);
            item.GetDisplayName(parentRelativeParsing, out var parsing);
            string? target = null;
            var key = LinkTarget;
            if (item is IShellItem2 details && details.GetString(ref key, out var path) >= 0)
            {
                target = path;
            }

            // Ссылки на сайты, справка и папки программой не считаются, а steam://… запускает игру
            var isLink = parsing.Contains("://", StringComparison.Ordinal);
            if (!parsing.StartsWith("http", StringComparison.OrdinalIgnoreCase) && (isLink || target is null || IsProgram(target)))
            {
                apps.Add(new InstalledApp(parsing, name, target) { IconFile = isLink ? links.GetValueOrDefault(parsing) : null });
            }
        }

        return [.. apps.OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Ярлыки-ссылки из меню «Пуск» по их адресам.</summary>
    private static Dictionary<string, string> LinkFiles()
    {
        var links = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var folder in (Environment.SpecialFolder[])[Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms])
        {
            var path = Environment.GetFolderPath(folder);
            foreach (var file in Directory.Exists(path) ? Directory.EnumerateFiles(path, "*.url", options) : [])
            {
                try
                {
                    var lines = File.ReadAllLines(file);
                    var icon = Value("IconFile=");
                    if (Value("URL=") is { } address)
                    {
                        links.TryAdd(address, File.Exists(icon) ? icon : file);
                    }

                    string? Value(string key) => lines.FirstOrDefault(line => line.StartsWith(key, StringComparison.OrdinalIgnoreCase))?[key.Length..].Trim();
                }
                catch (IOException)
                {
                    // Ярлык удаляется прямо сейчас: обойдёмся без его значка
                }
            }
        }

        return links;
    }

    /// <summary>Файлы программ, закреплённых на панели задач.</summary>
    public static IReadOnlyList<string> TaskbarPins()
    {
        var folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
        var targets = new List<string>();
        foreach (var link in Directory.Exists(folder) ? Directory.GetFiles(folder, "*.lnk") : [])
        {
            var key = LinkTarget;
            if (Item(link) is IShellItem2 details && details.GetString(ref key, out var target) >= 0)
            {
                targets.Add(target);
            }
        }

        return targets;
    }

    private static bool IsProgram(string path) =>
        path.StartsWith("::", StringComparison.Ordinal) // системный объект вроде Проводника
        || Path.GetExtension(path).ToUpperInvariant() is ".EXE" or ".MSC" or ".CPL" or ".BAT" or ".CMD" or ".COM" or ".APPREF-MS";

    /// <summary>Идентификатор приложения, который окно сообщило Windows, или null.</summary>
    public static string? WindowAppId(nint window)
    {
        var id = typeof(IPropertyStore).GUID;
        if (SHGetPropertyStoreForWindow(window, ref id, out var properties) < 0)
        {
            return null;
        }

        var key = AppId;
        properties.GetValue(ref key, out var value);
        var result = value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) : null;
        _ = PropVariantClear(ref value);
        return string.IsNullOrEmpty(result) ? null : result;
    }

    /// <summary>Значок программы или файла.</summary>
    public static IconImage? LoadIcon(string location, int size)
    {
        const int iconOnly = 4;
        const int allowBigger = 1;
        return LoadImage(location, size, iconOnly | allowBigger);
    }

    /// <summary>Эскиз содержимого файла, а если его нет — значок.</summary>
    public static IconImage? LoadThumbnail(string path, int size) => LoadImage(path, size, 0);

    /// <summary>Название файла или папки, как в Проводнике: у системных папок оно переведено.</summary>
    public static string DisplayName(string path)
    {
        try
        {
            Item(path).GetDisplayName(0, out var name);
            return name;
        }
        catch (Exception error) when (error is COMException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Path.GetFileName(path.TrimEnd('\\'));
        }
    }

    /// <summary>Папка «Загрузки»: пользователь мог перенести её на другой диск.</summary>
    public static string DownloadsFolder => KnownFolder("374DE290-123F-4565-9164-39C4925E467B")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    /// <summary>Папка, куда Windows складывает снимки экрана.</summary>
    public static string ScreenshotsFolder => KnownFolder("B7BEDE81-DF94-4682-A7D8-57A52620B86F")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");

    private static string? KnownFolder(string name)
    {
        var id = new Guid(name);
        return SHGetKnownFolderPath(ref id, 0, 0, out var path) >= 0 ? path : null;
    }

    private static IconImage? LoadImage(string location, int size, int options)
    {
        try
        {
            var factory = (IShellItemImageFactory)Item(location);
            if (factory.GetImage(new NativePoint { X = size, Y = size }, options, out var bitmap) < 0)
            {
                return null;
            }

            try
            {
                return ReadBitmap(bitmap);
            }
            finally
            {
                Win32.DeleteObject(bitmap);
            }
        }
        catch (Exception error) when (error is COMException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <param name="owner">
    /// Активное окно, от имени которого идёт запуск: без него запрос прав администратора
    /// появляется свёрнутым на панели задач. Windows сообщает в нём и о причине неудачи.
    /// </param>
    /// <param name="elevated">Запросить права администратора.</param>
    public static void Launch(string location, string? arguments = null, nint owner = 0, bool elevated = false) => Process.Start(new ProcessStartInfo(location)
    {
        UseShellExecute = true,
        Verb = elevated ? "runas" : "",
        Arguments = arguments ?? "",
        ErrorDialog = owner != 0,
        ErrorDialogParentHandle = owner,
    })?.Dispose();

    /// <summary>Копирует точки значка, даже если он принадлежит другой программе.</summary>
    internal static IconImage? ReadIcon(nint icon)
    {
        if (!Win32.GetIconInfo(icon, out var info))
        {
            return null;
        }

        try
        {
            if (info.Color == 0 || ReadPoints(info.Color) is not { } image)
            {
                return null;
            }

            // У старых значков прозрачность записана отдельной чёрно-белой картинкой
            var pixels = image.Pixels;
            if (!HasAlpha(pixels) && ReadPoints(info.Mask) is { } mask && mask.Pixels.Length == pixels.Length)
            {
                for (var i = 0; i < pixels.Length; i += 4)
                {
                    pixels[i + 3] = (byte)(255 - mask.Pixels[i]);
                }
            }

            Normalize(pixels);
            return image;
        }
        finally
        {
            Win32.DeleteObject(info.Color);
            Win32.DeleteObject(info.Mask);
        }
    }

    private static bool HasAlpha(byte[] pixels)
    {
        for (var i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] != 0)
            {
                return true;
            }
        }

        return false;
    }

    private static IconImage? ReadBitmap(nint bitmap)
    {
        var image = ReadPoints(bitmap);
        if (image is not null)
        {
            Normalize(image.Pixels);
        }

        return image;
    }

    private static IconImage? ReadPoints(nint bitmap)
    {
        var context = Win32.CreateCompatibleDC(0);
        try
        {
            var header = new Win32.BitmapHeader { Size = (uint)sizeof(Win32.BitmapHeader) };
            if (Win32.GetDIBits(context, bitmap, 0, 0, null, ref header, 0) == 0)
            {
                return null;
            }

            var (width, height) = (header.Width, Math.Abs(header.Height));
            header = new Win32.BitmapHeader
            {
                Size = (uint)sizeof(Win32.BitmapHeader), Width = width, Height = -height, Planes = 1, BitCount = 32,
            };
            var pixels = new byte[width * height * 4];
            fixed (byte* data = pixels)
            {
                Win32.GetDIBits(context, bitmap, 0, (uint)height, data, ref header, 0);
            }

            return new IconImage(width, height, pixels);
        }
        finally
        {
            Win32.DeleteDC(context);
        }
    }

    /// <summary>Старые значки бывают без прозрачности или с неумноженным цветом.</summary>
    private static void Normalize(byte[] pixels)
    {
        var transparent = true;
        var straight = false;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            transparent &= pixels[i + 3] == 0;
            straight |= Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2])) > pixels[i + 3];
        }

        for (var i = 0; (transparent || straight) && i < pixels.Length; i += 4)
        {
            if (transparent)
            {
                pixels[i + 3] = 255;
                continue;
            }

            var alpha = pixels[i + 3];
            pixels[i] = (byte)(pixels[i] * alpha / 255);
            pixels[i + 1] = (byte)(pixels[i + 1] * alpha / 255);
            pixels[i + 2] = (byte)(pixels[i + 2] * alpha / 255);
        }
    }

    private static IShellItem Item(string location)
    {
        var id = typeof(IShellItem).GUID;
        SHCreateItemFromParsingName(location, 0, ref id, out var item);
        return item;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, nint context, ref Guid id, out IShellItem item);

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, nint token, [MarshalAs(UnmanagedType.LPWStr)] out string path);

    [DllImport("shell32.dll")]
    private static extern int SHGetPropertyStoreForWindow(nint window, ref Guid id, out IPropertyStore properties);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropertyValue value);
}

/// <summary>Корзина.</summary>
public static unsafe partial class RecycleBin
{
    public static bool IsEmpty()
    {
        var info = new Info { Size = (uint)sizeof(Info) };
        return SHQueryRecycleBin(null, ref info) < 0 || info.Count == 0;
    }

    public static void Open() => AppCatalog.Launch("shell:RecycleBinFolder");

    /// <summary>Очищает корзину. Windows сама спрашивает подтверждение.</summary>
    public static void Empty() => SHEmptyRecycleBin(0, null, 0);

    [StructLayout(LayoutKind.Sequential)]
    private struct Info
    {
        public uint Size;
        public long Bytes;
        public long Count;
    }

    [LibraryImport("shell32.dll", EntryPoint = "SHQueryRecycleBinW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHQueryRecycleBin(string? root, ref Info info);

    [LibraryImport("shell32.dll", EntryPoint = "SHEmptyRecycleBinW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHEmptyRecycleBin(nint window, string? root, uint flags);
}

[ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItem
{
    void BindToHandler(nint context, ref Guid handler, ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object result);

    void GetParent(out IShellItem parent);

    void GetDisplayName(int kind, [MarshalAs(UnmanagedType.LPWStr)] out string name);

    void GetAttributes(uint mask, out uint attributes);

    void Compare(IShellItem item, uint hint, out int order);
}

[ComImport, Guid("7e9fb0d3-919f-4307-ab2e-9b1860310c93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItem2
{
    void BindToHandler(nint context, ref Guid handler, ref Guid id, out nint result);

    void GetParent(out nint parent);

    void GetDisplayName(int kind, out nint name);

    void GetAttributes(uint mask, out uint attributes);

    void Compare(nint item, uint hint, out int order);

    void GetPropertyStore(int flags, ref Guid id, out nint store);

    void GetPropertyStoreWithCreateObject(int flags, nint factory, ref Guid id, out nint store);

    void GetPropertyStoreForKeys(nint keys, uint count, int flags, ref Guid id, out nint store);

    void GetPropertyDescriptionList(ref PropertyKey type, ref Guid id, out nint list);

    void Update(nint context);

    void GetProperty(ref PropertyKey key, out PropertyValue value);

    void GetCLSID(ref PropertyKey key, out Guid value);

    void GetFileTime(ref PropertyKey key, out long value);

    void GetInt32(ref PropertyKey key, out int value);

    [PreserveSig]
    int GetString(ref PropertyKey key, [MarshalAs(UnmanagedType.LPWStr)] out string value);
}

[ComImport, Guid("70629033-e363-4a28-a567-0db78006e6d7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IEnumShellItems
{
    [PreserveSig]
    int Next(uint count, out IShellItem item, out uint fetched);
}

[ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItemImageFactory
{
    [PreserveSig]
    int GetImage(NativePoint size, int flags, out nint bitmap);
}
