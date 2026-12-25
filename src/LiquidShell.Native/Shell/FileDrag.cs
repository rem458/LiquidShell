using System.Runtime.InteropServices;

namespace LiquidShell.Native.Shell;

/// <summary>Читает переносимые файлы и сам отдаёт файлы другим программам.</summary>
public static unsafe partial class FileDrag
{
    private const ushort Files = 15; // CF_HDROP
    private const uint AnyEffect = 7; // копировать, переместить или сослаться: решает тот, кто принимает

    /// <summary>Есть ли среди переносимого файлы: текст и ссылки полке не нужны.</summary>
    internal static bool HasFiles(nint data)
    {
        var format = Format();
        var query = (delegate* unmanaged<nint, FormatRequest*, int>)(*(void***)data)[5];
        return query(data, &format) == 0;
    }

    /// <summary>Пути переносимых файлов.</summary>
    internal static IReadOnlyList<string> Read(nint data)
    {
        var format = Format();
        StorageMedium medium;
        var get = (delegate* unmanaged<nint, FormatRequest*, StorageMedium*, int>)(*(void***)data)[3];
        if (get(data, &format, &medium) != 0)
        {
            return [];
        }

        try
        {
            var result = new List<string>();
            var count = DragQueryFile(medium.Handle, 0xFFFFFFFF, null, 0);
            for (var i = 0u; i < count; i++)
            {
                var length = DragQueryFile(medium.Handle, i, null, 0);
                var path = new char[length + 1];
                fixed (char* start = path)
                {
                    result.Add(new string(start, 0, (int)DragQueryFile(medium.Handle, i, start, length + 1)));
                }
            }

            return result;
        }
        finally
        {
            ReleaseStgMedium(ref medium);
        }
    }

    /// <summary>
    /// Переносит файлы курсором, как из Проводника. Левая кнопка мыши уже зажата.
    /// Возвращается, когда её отпустят.
    /// </summary>
    /// <returns>true, если файлы приняли.</returns>
    public static bool Drag(nint window, IReadOnlyList<string> paths) => Drag(window, Create(paths));

    /// <summary>Переносит текст, как из редактора.</summary>
    /// <returns>true, если его приняли.</returns>
    public static bool DragText(nint window, string text) => Drag(window, CreateText(text));

    private static bool Drag(nint window, nint data)
    {
        if (data == 0)
        {
            return false;
        }

        try
        {
            const int dropped = 0x00040100; // DRAGDROP_S_DROP
            return SHDoDragDrop(window, data, 0, AnyEffect, out _) == dropped;
        }
        finally
        {
            Marshal.Release(data);
        }
    }

    /// <summary>Текст в том виде, в каком его отдают редакторы; 0, если Windows не хватило памяти.</summary>
    internal static nint CreateText(string text)
    {
        const ushort unicodeText = 13; // CF_UNICODETEXT
        const uint movable = 2;
        var type = new Guid("0000010E-0000-0000-C000-000000000046"); // IDataObject
        nint data;
        if (SHCreateDataObject(0, 0, null, 0, &type, &data) < 0)
        {
            return 0;
        }

        var memory = GlobalAlloc(movable, (nuint)((text.Length + 1) * sizeof(char)));
        var target = memory == 0 ? null : GlobalLock(memory);
        if (target is not null)
        {
            text.CopyTo(new Span<char>(target, text.Length));
            ((char*)target)[text.Length] = '\0';
            _ = GlobalUnlock(memory);
            var format = Format() with { Format = unicodeText };
            var medium = new StorageMedium { Kind = 1, Handle = memory };
            var set = (delegate* unmanaged<nint, FormatRequest*, StorageMedium*, int, int>)(*(void***)data)[7];
            if (set(data, &format, &medium, 1) >= 0)
            {
                return data; // память теперь принадлежит набору данных
            }
        }

        if (memory != 0)
        {
            _ = GlobalFree(memory);
        }

        Marshal.Release(data);
        return 0;
    }

    /// <summary>Набор файлов в том виде, в каком его отдаёт Проводник; 0, если ни одного файла уже нет.</summary>
    internal static nint Create(IReadOnlyList<string> paths)
    {
        var items = new List<nint>();
        foreach (var path in paths)
        {
            if (SHParseDisplayName(path, 0, out var item, 0, out _) >= 0 && item != 0)
            {
                items.Add(item);
            }
        }

        if (items.Count == 0)
        {
            return 0;
        }

        try
        {
            fixed (nint* start = CollectionsMarshal.AsSpan(items))
            {
                if (SHCreateShellItemArrayFromIDLists((uint)items.Count, start, out var array) < 0)
                {
                    return 0;
                }

                try
                {
                    var handler = new Guid("B8C0BD9F-ED24-455C-83E6-D5390C4FE8C4"); // BHID_DataObject
                    var type = new Guid("0000010E-0000-0000-C000-000000000046"); // IDataObject
                    nint data;
                    var bind = (delegate* unmanaged<nint, nint, Guid*, Guid*, nint*, int>)(*(void***)array)[3];
                    return bind(array, 0, &handler, &type, &data) >= 0 ? data : 0;
                }
                finally
                {
                    Marshal.Release(array);
                }
            }
        }
        finally
        {
            items.ForEach(Marshal.FreeCoTaskMem);
        }
    }

    private static FormatRequest Format() => new() { Format = Files, Aspect = 1, Index = -1, Medium = 1 };

    [StructLayout(LayoutKind.Sequential)]
    private struct FormatRequest
    {
        public ushort Format;
        public nint Device;
        public uint Aspect;
        public int Index;
        public uint Medium;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StorageMedium
    {
        public uint Kind;
        public nint Handle;
        public nint Owner;
    }

    [LibraryImport("shell32.dll", EntryPoint = "DragQueryFileW")]
    private static partial uint DragQueryFile(nint drop, uint index, char* path, uint capacity);

    [LibraryImport("ole32.dll")]
    private static partial void ReleaseStgMedium(ref StorageMedium medium);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHParseDisplayName(string name, nint context, out nint item, uint request, out uint attributes);

    [LibraryImport("shell32.dll")]
    private static partial int SHCreateShellItemArrayFromIDLists(uint count, nint* items, out nint array);

    [LibraryImport("shell32.dll")]
    private static partial int SHCreateDataObject(nint folder, uint count, nint* items, nint inner, Guid* type, nint* data);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalAlloc(uint flags, nuint size);

    [LibraryImport("kernel32.dll")]
    private static partial void* GlobalLock(nint memory);

    [LibraryImport("kernel32.dll")]
    private static partial int GlobalUnlock(nint memory);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalFree(nint memory);

    [LibraryImport("shell32.dll")]
    private static partial int SHDoDragDrop(nint window, nint data, nint source, uint allowed, out uint effect);
}