using System.Runtime.InteropServices;

namespace LiquidShell.Native.Shell;

/// <summary>Точки экрана вокруг курсора: для пипетки.</summary>
public static unsafe partial class ScreenPixels
{
    /// <summary>Квадрат экрана с центром в точке, BGRA. За краем экрана — чёрное.</summary>
    /// <param name="side">Нечётная сторона квадрата.</param>
    public static byte[] Read(NativePoint center, int side)
    {
        var result = new byte[side * side * 4];
        var screen = GetDC(0);
        var memory = Win32.CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, side, side);
        var previous = Win32.SelectObject(memory, bitmap);
        try
        {
            const uint copy = 0x00CC0020;
            BitBlt(memory, 0, 0, side, side, screen, center.X - (side / 2), center.Y - (side / 2), copy);
            Win32.SelectObject(memory, previous);
            var header = new Win32.BitmapHeader { Size = (uint)sizeof(Win32.BitmapHeader), Width = side, Height = -side, Planes = 1, BitCount = 32 };
            fixed (byte* start = result)
            {
                _ = Win32.GetDIBits(screen, bitmap, 0, (uint)side, start, ref header, 0);
            }
        }
        finally
        {
            Win32.DeleteObject(bitmap);
            Win32.DeleteDC(memory);
            _ = ReleaseDC(0, screen);
        }

        for (var i = 3; i < result.Length; i += 4)
        {
            result[i] = 255;
        }

        return result;
    }

    [LibraryImport("user32.dll")]
    private static partial nint GetDC(nint window);

    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(nint window, nint context);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateCompatibleBitmap(nint context, int width, int height);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool BitBlt(nint target, int x, int y, int width, int height, nint source, int sourceX, int sourceY, uint operation);
}