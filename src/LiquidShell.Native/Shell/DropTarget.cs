using System.Runtime.InteropServices;

namespace LiquidShell.Native.Shell;

/// <summary>
/// Замечает, что над окном несут файл: во время перетаскивания обычных сообщений мыши Windows не присылает.
/// Сам файл окно не разбирает. Если под курсором папка или корзина, перетаскивание передаётся ей,
/// и дальше всё происходит как в Проводнике: перемещение, копирование, вопросы, отмена.
/// Создавать и освобождать нужно в потоке окна.
/// </summary>
public sealed class DropTarget : DropTarget.IDropTarget, IDisposable
{
    /// <summary>Корзина в виде, понятном <see cref="Bind"/>.</summary>
    public const string RecycleBin = "shell:RecycleBinFolder";

    /// <summary>Файлы нужны самому окну: оно получит их пути, а файлы останутся на месте.</summary>
    public const string Own = "liquidshell:own";

    private readonly nint _window;
    private readonly Func<NativePoint?, string?> _moved;
    private readonly IDropTargetHelper? _picture;
    private readonly bool _registered;
    private nint _data;
    private IReadOnlyList<string>? _files;
    private string? _place;

    /// <summary>Над окном несут именно файлы, а не текст или ссылку.</summary>
    public bool HasFiles { get; private set; }

    /// <summary>Пути файлов, которые несут над окном.</summary>
    public IReadOnlyList<string> Files => _files ??= _data != 0 && HasFiles ? FileDrag.Read(_data) : [];

    /// <summary>Файлы отпустили там, где окно берёт их себе.</summary>
    public event Action<IReadOnlyList<string>>? Dropped;

    private IDropTarget? _receiver;

    /// <param name="moved">
    /// Получает положение курсора на экране; null — файл унесли или отпустили.
    /// Возвращает папку, которая принимает файл в этой точке, или null.
    /// </param>
    public DropTarget(nint window, Func<NativePoint?, string?> moved)
    {
        (_window, _moved) = (window, moved);
        if (OleInitialize(0) < 0)
        {
            return;
        }

        _registered = RegisterDragDrop(window, this) >= 0;
        try
        {
            _picture = (IDropTargetHelper)Activator.CreateInstance(
                Type.GetTypeFromCLSID(new Guid("4657278A-411B-11D2-839A-00C04FD918D0"), throwOnError: true)!)!;
        }
        catch (Exception error) when (error is COMException or InvalidCastException)
        {
            // Без помощника картинка файла над панелью просто пропадает
        }
    }

    int IDropTarget.DragEnter(nint data, uint keys, NativePoint point, ref uint effect)
    {
        Forget();
        _data = data;
        Marshal.AddRef(data);
        HasFiles = FileDrag.HasFiles(data);
        Deliver(keys, point, ref effect);
        _picture?.DragEnter(_window, data, point, effect);
        return 0;
    }

    int IDropTarget.DragOver(uint keys, NativePoint point, ref uint effect)
    {
        Deliver(keys, point, ref effect);
        _picture?.DragOver(point, effect);
        return 0;
    }

    int IDropTarget.DragLeave()
    {
        _picture?.DragLeave();
        _receiver?.DragLeave();
        Forget();
        _moved(null);
        return 0;
    }

    int IDropTarget.Drop(nint data, uint keys, NativePoint point, ref uint effect)
    {
        var allowed = effect;
        Deliver(keys, point, ref effect);
        _picture?.Drop(data, point, effect);
        if (_place == Own && effect != 0)
        {
            Dropped?.Invoke(FileDrag.Read(data));
        }
        else if (_receiver is null || effect == 0)
        {
            _receiver?.DragLeave();
            effect = 0;
        }
        else
        {
            effect = allowed;
            if (_receiver.Drop(data, keys, point, ref effect) < 0)
            {
                effect = 0;
            }
        }

        Forget();
        _moved(null);
        return 0;
    }

    /// <summary>Передаёт движение папке под курсором.</summary>
    /// <param name="effect">На входе — что разрешает источник, на выходе — что произойдёт с файлом.</param>
    private void Deliver(uint keys, NativePoint point, ref uint effect)
    {
        var place = _moved(point);
        var isNew = place != _place;
        if (isNew)
        {
            _receiver?.DragLeave();
            Release();
            _place = place;
            _receiver = place is null or Own ? null : Bind(place);
        }

        if (place == Own)
        {
            // Ссылка, а не копия: источник не должен ничего делать с самими файлами
            const uint link = 4;
            const uint copy = 1;
            effect = !HasFiles ? 0 : (effect & link) != 0 ? link : effect & copy;
            return;
        }

        if (_receiver is null
            || (isNew ? _receiver.DragEnter(_data, keys, point, ref effect) : _receiver.DragOver(keys, point, ref effect)) < 0)
        {
            effect = 0;
        }
    }

    /// <summary>Приёмник файлов самой папки или корзины; null, если её нет.</summary>
    internal static IDropTarget? Bind(string place)
    {
        var item = typeof(IShellItem).GUID;
        var target = typeof(IDropTarget).GUID;
        var asObject = new Guid("3981E225-F559-11D3-8E3A-00C04F6837D5"); // BHID_SFUIObject
        return SHCreateItemFromParsingName(place, 0, item, out var found) >= 0 && found is not null
            && found.BindToHandler(0, asObject, target, out var receiver) >= 0
            ? receiver as IDropTarget
            : null;
    }

    private void Forget()
    {
        Release();
        if (_data != 0)
        {
            Marshal.Release(_data);
            _data = 0;
        }

        (HasFiles, _files) = (false, null);
    }

    private void Release()
    {
        if (_receiver is not null)
        {
            Marshal.ReleaseComObject(_receiver);
        }

        (_receiver, _place) = (null, null);
    }

    public void Dispose()
    {
        if (_registered)
        {
            _ = RevokeDragDrop(_window);
        }

        Forget();
    }

    [ComImport, Guid("00000122-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IDropTarget
    {
        [PreserveSig]
        int DragEnter(nint data, uint keys, NativePoint point, ref uint effect);

        [PreserveSig]
        int DragOver(uint keys, NativePoint point, ref uint effect);

        [PreserveSig]
        int DragLeave();

        [PreserveSig]
        int Drop(nint data, uint keys, NativePoint point, ref uint effect);
    }

    /// <summary>Рисует картинку переносимого файла под курсором.</summary>
    [ComImport, Guid("4657278B-411B-11D2-839A-00C04FD918D0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDropTargetHelper
    {
        [PreserveSig]
        int DragEnter(nint window, nint data, in NativePoint point, uint effect);

        [PreserveSig]
        int DragLeave();

        [PreserveSig]
        int DragOver(in NativePoint point, uint effect);

        [PreserveSig]
        int Drop(nint data, in NativePoint point, uint effect);

        [PreserveSig]
        int Show([MarshalAs(UnmanagedType.Bool)] bool show);
    }

    /// <summary>Файл, папка или корзина. Остальные методы не нужны.</summary>
    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig]
        int BindToHandler(nint context, in Guid handler, in Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object? result);
    }

    [DllImport("ole32.dll")]
    private static extern int OleInitialize(nint reserved);

    [DllImport("ole32.dll")]
    private static extern int RegisterDragDrop(nint window, IDropTarget target);

    [DllImport("ole32.dll")]
    private static extern int RevokeDragDrop(nint window);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string name, nint context, in Guid id, out IShellItem? item);
}