using System.ComponentModel;
using System.Runtime.InteropServices;

namespace LiquidShell.Native.Windows;

/// <summary>
/// Широкая мягкая тень под одним чужим окном. Это отдельное прозрачное для мыши окно,
/// которое стоит сразу под целью; сама цель не меняется.
/// </summary>
public sealed unsafe class WindowShadow : IDisposable
{
    private const string ClassName = "LiquidShell.Shadow";
    private const float Sigma = 20f;
    private const float OffsetY = 14f;
    private const float Strength = 0.42f;
    private const float WindowRadius = 8f;
    private const uint UseAlpha = 2;
    private const uint SourceAlphaBlend = 0x01FF0000; // AC_SRC_ALPHA, общая непрозрачность 255

    private static bool _registered;

    private readonly nint _window;
    private (int Width, int Height, float Scale) _drawn;
    private bool _visible;

    /// <summary>Создавать в потоке с очередью сообщений и использовать только в нём.</summary>
    public WindowShadow()
    {
        Register();
        _window = Win32.CreateWindowEx(
            Win32.WsExLayered | Win32.WsExTransparent | Win32.WsExToolWindow | Win32.WsExNoActivate,
            ClassName, null, Win32.WsPopup, 0, 0, 1, 1, 0, 0, 0, 0);
        if (_window == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    /// <summary>Дескриптор окна тени.</summary>
    public nint Handle => _window;

    public void Hide()
    {
        if (_visible)
        {
            Win32.ShowWindow(_window, Win32.SwHide);
            _visible = false;
        }
    }

    /// <summary>Помещает тень под окно. Рисует заново, только если изменился размер.</summary>
    public void Place(nint target)
    {
        if (!WindowInspector.TryGetFrame(target, out var frame) || frame.Width <= 0 || frame.Height <= 0)
        {
            Hide();
            return;
        }

        var scale = Win32.GetDpiForWindow(target) / 96f;
        var padding = (int)MathF.Ceiling(((Sigma * 3f) + OffsetY) * scale);
        if (_drawn != (frame.Width, frame.Height, scale))
        {
            Draw(frame, padding, scale);
            _drawn = (frame.Width, frame.Height, scale);
        }

        Win32.SetWindowPos(
            _window, target, frame.Left - padding, frame.Top - padding, 0, 0, Win32.SwpNoSize | Win32.SwpNoActivate);
        if (!_visible)
        {
            Win32.ShowWindow(_window, Win32.SwShowNa);
            _visible = true;
        }
    }

    private void Draw(NativeRect frame, int padding, float scale)
    {
        var width = frame.Width + (2 * padding);
        var height = frame.Height + (2 * padding);
        var context = Win32.CreateCompatibleDC(0);
        var header = new Win32.BitmapHeader
        {
            Size = (uint)sizeof(Win32.BitmapHeader), Width = width, Height = -height, Planes = 1, BitCount = 32,
        };
        var bitmap = Win32.CreateDIBSection(context, header, 0, out var bits, 0, 0);
        if (bitmap == 0)
        {
            Win32.DeleteDC(context);
            throw new InvalidOperationException(Tr("Не хватило памяти для тени окна"));
        }

        var previous = Win32.SelectObject(context, bitmap);
        try
        {
            Paint((uint*)bits, width, height, padding, scale);
            var position = new NativePoint { X = frame.Left - padding, Y = frame.Top - padding };
            var size = new NativePoint { X = width, Y = height };
            if (!Win32.UpdateLayeredWindow(_window, 0, position, size, context, default, 0, SourceAlphaBlend, UseAlpha))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
        }
        finally
        {
            Win32.SelectObject(context, previous);
            Win32.DeleteObject(bitmap);
            Win32.DeleteDC(context);
        }
    }

    /// <summary>Чёрная тень: в пикселе заполняется только прозрачность.</summary>
    private static void Paint(uint* bits, int width, int height, int padding, float scale)
    {
        var sigma = Sigma * scale;
        var offset = OffsetY * scale;
        var radius = WindowRadius * scale;
        var shadowRadius = radius + sigma;
        var halfWidth = (width / 2f) - padding;
        var halfHeight = (height / 2f) - padding;

        // Размытый край плоскости описывается функцией ошибок; таблица с шагом 1/8 пикселя
        const int steps = 8;
        var reach = (int)MathF.Ceiling(sigma * 3f);
        var falloff = new byte[(2 * reach * steps) + 1];
        for (var i = 0; i < falloff.Length; i++)
        {
            var distance = ((float)i / steps) - reach;
            falloff[i] = (byte)MathF.Round(255f * Strength / (1f + MathF.Exp(1.7f * distance / sigma)));
        }

        Parallel.For(0, height, y =>
        {
            var row = bits + ((long)y * width);
            var py = y + 0.5f - (height / 2f);
            for (var x = 0; x < width; x++)
            {
                var px = x + 0.5f - (width / 2f);

                // Под самим окном тени нет, иначе она просвечивала бы через прозрачные программы
                if (Distance(px, py, halfWidth, halfHeight, radius) < -1f)
                {
                    row[x] = 0;
                    continue;
                }

                var distance = Distance(px, py - offset, halfWidth, halfHeight, shadowRadius);
                var index = (int)((distance + reach) * steps);
                row[x] = index >= falloff.Length ? 0u : (uint)falloff[Math.Max(index, 0)] << 24;
            }
        });
    }

    private static float Distance(float x, float y, float halfWidth, float halfHeight, float radius)
    {
        var limited = Math.Min(radius, Math.Min(halfWidth, halfHeight));
        var qx = Math.Abs(x) - halfWidth + limited;
        var qy = Math.Abs(y) - halfHeight + limited;
        var outside = qx > 0f && qy > 0f ? MathF.Sqrt((qx * qx) + (qy * qy)) : Math.Max(qx, qy);
        return outside - limited;
    }

    private static void Register()
    {
        if (_registered)
        {
            return;
        }

        fixed (char* name = ClassName)
        {
            var description = new Win32.WindowClass
            {
                Size = (uint)sizeof(Win32.WindowClass), Procedure = &Procedure, ClassName = name,
            };
            if (Win32.RegisterClassEx(description) == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
        }

        _registered = true;
    }

    [UnmanagedCallersOnly]
    private static nint Procedure(nint window, uint message, nuint wParam, nint lParam) =>
        Win32.DefWindowProc(window, message, wParam, lParam);

    public void Dispose() => Win32.DestroyWindow(_window);
}
