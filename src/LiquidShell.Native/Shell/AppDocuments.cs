using System.Runtime.InteropServices;

namespace LiquidShell.Native.Shell;

/// <summary>
/// Файлы, которые недавно открывала программа: тот же список, что Windows показывает по правому щелчку на панели задач.
/// </summary>
public static class AppDocuments
{
    private const uint FileSystemPath = 0x80058000;

    /// <summary>Пути от свежих к старым. Методы медленные, вызывать в фоне.</summary>
    /// <param name="appId">Идентификатор программы из папки «Приложения».</param>
    public static IReadOnlyList<string> Read(string appId, int count) => DesktopView.RunSta<IReadOnlyList<string>>(() =>
    {
        object? lists = null;
        IObjectArray? items = null;
        try
        {
            lists = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("86BEC222-30F2-47E0-9F25-60D11CD75C28"), throwOnError: true)!)!;
            var documents = (IApplicationDocumentLists)lists;
            if (documents.SetAppID(appId) < 0 || documents.GetList(0, (uint)count, typeof(IObjectArray).GUID, out items) < 0 || items is null)
            {
                return [];
            }

            items.GetCount(out var found);
            List<string> paths = [];
            for (var i = 0u; i < found; i++)
            {
                if (items.GetAt(i, typeof(IShellItem).GUID, out var item) >= 0 && item is not null)
                {
                    if (item.GetDisplayName(FileSystemPath, out var path) >= 0 && path is { Length: > 3 })
                    {
                        paths.Add(path);
                    }

                    Marshal.FinalReleaseComObject(item);
                }
            }

            return paths;
        }
        catch (Exception error) when (error is COMException or InvalidCastException)
        {
            return []; // программа не ведёт такой список
        }
        finally
        {
            if (items is not null)
            {
                Marshal.FinalReleaseComObject(items);
            }

            if (lists is not null)
            {
                Marshal.FinalReleaseComObject(lists);
            }
        }
    });

    [ComImport, Guid("3C594F9F-9F30-47A1-979A-C9E83D3D0A06"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationDocumentLists
    {
        [PreserveSig]
        int SetAppID([MarshalAs(UnmanagedType.LPWStr)] string appId);

        [PreserveSig]
        int GetList(int type, uint count, in Guid id, out IObjectArray? items);
    }

    [ComImport, Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IObjectArray
    {
        void GetCount(out uint count);

        [PreserveSig]
        int GetAt(uint index, in Guid id, out IShellItem? item);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(nint context, in Guid handler, in Guid id, out nint result);

        void GetParent(out nint parent);

        [PreserveSig]
        int GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string? name);
    }
}
