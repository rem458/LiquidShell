using System.Runtime.InteropServices;
using LiquidShell.Native;
using LiquidShell.Rendering.Composition;
using LiquidShell.Rendering.Glass;
using Vortice.Direct3D11;
using Vortice.Mathematics;
using Windows.Foundation.Metadata;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace LiquidShell.Rendering.Capture;

/// <summary>
/// Непрерывный захват окна или монитора в видеопамять. Новые кадры приходят, только когда
/// содержимое меняется. Окно снимается целиком, даже если его закрывают другие.
/// </summary>
public sealed unsafe partial class LiveCapture : IDisposable
{
    /// <summary>Кадр теряется, только когда заняты все буферы, то есть ждут хотя бы два.</summary>
    private const int BufferCount = 3;

    private static readonly Guid CaptureItemId = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid CaptureItemInteropId = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    private static readonly Guid DxgiInterfaceAccessId = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");

    private readonly GraphicsDevice _graphics;
    private readonly IDirect3DDevice _captureDevice;
    private readonly GraphicsCaptureItem _item;
    private readonly Direct3D11CaptureFramePool _pool;
    private readonly GraphicsCaptureSession _session;
    private readonly AutoResetEvent _frameArrived;
    private readonly bool _reportsChanges;
    private SizeInt32 _size;
    private readonly List<RectInt32> _changes = [];
    private RenderTexture? _latest;
    private bool _touched;
    private bool _uncertain;

    private LiveCapture(GraphicsDevice graphics, GraphicsCaptureItem item, NativeRect bounds, AutoResetEvent frameArrived, TimeSpan? interval = null, bool cursor = false)
    {
        _graphics = graphics;
        _frameArrived = frameArrived;
        Bounds = bounds;
        _captureDevice = CreateCaptureDevice(graphics);
        _item = item;
        _size = item.Size;
        _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(
            _captureDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, BufferCount, _size);
        _pool.FrameArrived += OnFrameArrived;
        _session = _pool.CreateCaptureSession(_item);
        _session.IsCursorCaptureEnabled = cursor;

        const string sessionType = "Windows.Graphics.Capture.GraphicsCaptureSession";
        if (ApiInformation.IsPropertyPresent(sessionType, "IsBorderRequired"))
        {
            _session.IsBorderRequired = false; // без жёлтой рамки вокруг экрана
        }

        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100)
            && ApiInformation.IsPropertyPresent(sessionType, "MinUpdateInterval"))
        {
            _session.MinUpdateInterval = interval ?? TimeSpan.FromMilliseconds(1); // не ограничивать 60 кадрами
        }

        // Windows 11 24H2 и новее сообщает, какие области экрана изменились
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100)
            && ApiInformation.IsPropertyPresent(sessionType, "DirtyRegionMode"))
        {
            _session.DirtyRegionMode = GraphicsCaptureDirtyRegionMode.ReportOnly;
            _reportsChanges = true;
        }

        _item.Closed += OnItemClosed;
        _session.StartCapture();
    }

    /// <param name="frameArrived">Событие, которое включается с приходом кадра.</param>
    public static LiveCapture OfMonitor(GraphicsDevice graphics, nint monitor, AutoResetEvent frameArrived, bool cursor = false)
    {
        var info = new Win32.MonitorInfo { Size = (uint)sizeof(Win32.MonitorInfo) };
        return Win32.GetMonitorInfo(monitor, ref info)
            ? new LiveCapture(graphics, CreateItem(monitor, isWindow: false), info.Bounds, frameArrived, cursor: cursor)
            : throw new InvalidOperationException("Монитор отключён");
    }

    /// <param name="interval">Не присылать кадры чаще; null — без ограничения.</param>
    /// <returns>null, если Windows не разрешает снимать это окно.</returns>
    public static LiveCapture? OfWindow(GraphicsDevice graphics, nint window, NativeRect bounds, AutoResetEvent frameArrived, TimeSpan? interval = null, bool cursor = false)
    {
        try
        {
            return new LiveCapture(graphics, CreateItem(window, isWindow: true), bounds, frameArrived, interval, cursor);
        }
        catch (Exception error) when (error is COMException or ArgumentException or InvalidOperationException && !graphics.IsLost)
        {
            return null;
        }
    }

    /// <summary>Окно закрыто или монитор отключён. Вызывается в чужом потоке.</summary>
    public event Action? Closed;

    /// <summary>Положение на общем рабочем столе. Окно двигается, поэтому его положение обновляют снаружи.</summary>
    public NativeRect Bounds { get; set; }

    internal RenderTexture? Texture => _latest;

    /// <summary>Сколько кадров получено с начала захвата.</summary>
    public long FrameCount { get; private set; }

    /// <summary>Последний кадр или null, если захват ещё не начался.</summary>
    public Backdrop? Latest => _latest is { } frame
        ? new Backdrop(frame.View, frame.Width, frame.Height, Bounds.Left, Bounds.Top)
        : null;

    /// <summary>Забирает самый свежий кадр. Вызывается из потока отрисовки.</summary>
    /// <param name="area">Интересующая область рабочего стола; null — весь монитор.</param>
    /// <returns>true, если область могла измениться.</returns>
    public bool Update(NativeRect? area = null)
    {
        _touched = false;
        Direct3D11CaptureFrame? newest = null;
        var received = 0;
        _changes.Clear();
        while (_pool.TryGetNextFrame() is { } next)
        {
            received++;
            if (_reportsChanges && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
            {
                _changes.AddRange(next.DirtyRegions);
            }

            newest?.Dispose();
            newest = next;
        }

        if (newest is null)
        {
            return false;
        }

        FrameCount++;
        var resized = false;
        using (newest)
        using (var source = GetTexture(newest.Surface))
        {
            // Окно могло изменить размер, а буферы ещё прежние: лишнее поле не копируем
            var description = source.Description;
            var content = newest.ContentSize;
            var width = (uint)Math.Clamp(content.Width, 1, (int)description.Width);
            var height = (uint)Math.Clamp(content.Height, 1, (int)description.Height);
            RenderTexture.Ensure(ref _latest, _graphics.Device, width, height);
            _graphics.Context.CopySubresourceRegion(
                _latest!.Texture, 0, 0, 0, 0, source, 0, new Box(0, 0, 0, (int)width, (int)height, 1));
            if (content != _size && content is { Width: > 0, Height: > 0 })
            {
                _size = content;
                resized = true;
            }
        }

        if (resized)
        {
            _pool.Recreate(_captureDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, BufferCount, _size);
        }

        // Если кадры копились, часть могла пропасть вместе со сведениями об изменениях
        _touched = true;
        _uncertain = !_reportsChanges || received > 1 || resized || FrameCount == 1;
        return area is null || WasTouched(area.Value);
    }

    /// <summary>Мог ли последний вызов <see cref="Update"/> изменить область рабочего стола.</summary>
    public bool WasTouched(NativeRect area) => _touched && (_uncertain || Touches(area));

    /// <summary>Добавляет области рабочего стола, которые изменил последний кадр.</summary>
    internal void CollectChanges(List<NativeRect> areas)
    {
        if (_uncertain)
        {
            areas.Add(Bounds);
            return;
        }

        foreach (var change in _changes)
        {
            var (left, top) = (change.X + Bounds.Left, change.Y + Bounds.Top);
            areas.Add(new NativeRect { Left = left, Top = top, Right = left + change.Width, Bottom = top + change.Height });
        }
    }

    private bool Touches(NativeRect area)
    {
        foreach (var change in _changes)
        {
            var left = change.X + Bounds.Left;
            var top = change.Y + Bounds.Top;
            if (left < area.Right && left + change.Width > area.Left && top < area.Bottom && top + change.Height > area.Top)
            {
                return true;
            }
        }

        return false;
    }

    private void OnItemClosed(GraphicsCaptureItem sender, object args) => Closed?.Invoke();

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        try
        {
            _frameArrived.Set();
        }
        catch (ObjectDisposedException)
        {
            // Последний кадр пришёл уже после остановки
        }
    }

    private static IDirect3DDevice CreateCaptureDevice(GraphicsDevice graphics)
    {
        Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(graphics.Dxgi.NativePointer, out var pointer));
        try
        {
            return MarshalInterface<IDirect3DDevice>.FromAbi(pointer);
        }
        finally
        {
            Marshal.Release(pointer);
        }
    }

    private static GraphicsCaptureItem CreateItem(nint handle, bool isWindow)
    {
        const string className = "Windows.Graphics.Capture.GraphicsCaptureItem";
        Marshal.ThrowExceptionForHR(WindowsCreateString(className, className.Length, out var name));
        nint factory = 0;
        nint item = 0;
        try
        {
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(name, CaptureItemInteropId, out factory));

            // IGraphicsCaptureItemInterop: IUnknown (3 метода), CreateForWindow, CreateForMonitor
            var table = *(nint**)factory;
            var create = (delegate* unmanaged<nint, nint, Guid*, nint*, int>)table[isWindow ? 3 : 4];
            var id = CaptureItemId;
            Marshal.ThrowExceptionForHR(create(factory, handle, &id, &item));
            return GraphicsCaptureItem.FromAbi(item);
        }
        finally
        {
            if (item != 0)
            {
                Marshal.Release(item);
            }

            if (factory != 0)
            {
                Marshal.Release(factory);
            }

            _ = WindowsDeleteString(name);
        }
    }

    private static ID3D11Texture2D GetTexture(IDirect3DSurface surface)
    {
        var native = ((IWinRTObject)surface).NativeObject.ThisPtr;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(native, DxgiInterfaceAccessId, out var access));
        try
        {
            // IDirect3DDxgiInterfaceAccess: IUnknown (3 метода), GetInterface
            var table = *(nint**)access;
            var getInterface = (delegate* unmanaged<nint, Guid*, nint*, int>)table[3];
            var id = typeof(ID3D11Texture2D).GUID;
            nint texture;
            Marshal.ThrowExceptionForHR(getInterface(access, &id, &texture));
            return new ID3D11Texture2D(texture);
        }
        finally
        {
            Marshal.Release(access);
        }
    }

    /// <summary>Останавливает захват и отдаёт последний кадр; null, если кадров не было.</summary>
    public WindowPicture? Detach()
    {
        var picture = _latest is null ? null : new WindowPicture(_latest);
        _latest = null;
        Dispose();
        return picture;
    }

    /// <summary>Последний кадр, который остаётся у захвата: освобождать его не нужно.</summary>
    public WindowPicture? Picture => _latest is null ? null : new WindowPicture(_latest);

    public void Dispose()
    {
        _pool.FrameArrived -= OnFrameArrived;
        _item.Closed -= OnItemClosed;
        _session.Dispose();
        _pool.Dispose();
        _captureDevice.Dispose();
        _latest?.Dispose();
    }

    [LibraryImport("d3d11.dll")]
    private static partial int CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, out nint graphicsDevice);

    [LibraryImport("combase.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int WindowsCreateString(string source, int length, out nint result);

    [LibraryImport("combase.dll")]
    private static partial int WindowsDeleteString(nint value);

    [LibraryImport("combase.dll")]
    private static partial int RoGetActivationFactory(nint className, in Guid id, out nint factory);
}
