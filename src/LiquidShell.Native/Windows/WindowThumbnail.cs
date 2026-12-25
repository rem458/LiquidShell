using System.Runtime.InteropServices;

namespace LiquidShell.Native.Windows;

/// <summary>
/// Живая миниатюра чужого окна. Её рисует сама Windows на видеокарте, как на панели задач,
/// поэтому снимать содержимое окна не нужно.
/// </summary>
public sealed partial class WindowThumbnail : IDisposable
{
    private nint _handle;
    private (NativeRect Area, byte Opacity, NativeRect? Source) _shown;

    private WindowThumbnail(nint handle) => _handle = handle;

    /// <summary>Размер исходного окна, физические пиксели.</summary>
    public (int Width, int Height) SourceSize =>
        DwmQueryThumbnailSourceSize(_handle, out var size) >= 0 ? (size.X, size.Y) : (0, 0);

    /// <param name="destination">Своё окно верхнего уровня, в котором появится миниатюра.</param>
    /// <returns>null, если Windows отказала: например, окно уже закрыто.</returns>
    public static WindowThumbnail? Create(nint destination, nint source) =>
        DwmRegisterThumbnail(destination, source, out var handle) >= 0 ? new WindowThumbnail(handle) : null;

    /// <param name="area">Место в окне назначения, физические пиксели.</param>
    /// <param name="part">Часть исходного окна; null — окно целиком.</param>
    public void Show(NativeRect area, float opacity, NativeRect? part = null)
    {
        const uint destination = 1;
        const uint source = 2;
        const uint transparency = 4;
        const uint visible = 8;
        var wanted = (area, (byte)Math.Clamp(MathF.Round(opacity * 255f), 0f, 255f), part);
        if (_handle == 0 || Equals(_shown, wanted))
        {
            return;
        }

        _shown = wanted;
        DwmUpdateThumbnailProperties(_handle, new Properties
        {
            Flags = destination | transparency | visible | (part is null ? 0 : source), Destination = area, Source = part ?? default, Opacity = wanted.Item2, Visible = 1,
        });
    }

    public void Dispose()
    {
        if (_handle != 0)
        {
            DwmUnregisterThumbnail(_handle);
            _handle = 0;
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Properties
    {
        public uint Flags;
        public NativeRect Destination;
        public NativeRect Source;
        public byte Opacity;
        public int Visible;
        public int ClientAreaOnly;
    }

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmRegisterThumbnail(nint destination, nint source, out nint thumbnail);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmUnregisterThumbnail(nint thumbnail);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmQueryThumbnailSourceSize(nint thumbnail, out NativePoint size);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmUpdateThumbnailProperties(nint thumbnail, in Properties properties);
}