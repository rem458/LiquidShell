using System.ComponentModel;
using System.Runtime.InteropServices;

namespace LiquidShell.Native.Windows;

/// <summary>
/// Затемняет всё, кроме одного окна: чёрная полупрозрачная накладка на все экраны стоит сразу под ним.
/// Мышь она не замечает, чужие окна не меняет и исчезает вместе с программой.
/// </summary>
public sealed unsafe class WindowDimmer : IDisposable
{
    private const string ClassName = "LiquidShell.Dimmer";
    private const uint ByAlpha = 2;

    private static bool _registered;

    private readonly nint _window;

    /// <summary>Создавать и использовать в одном потоке с очередью сообщений.</summary>
    public WindowDimmer()
    {
        Register();
        _window = Win32.CreateWindowEx(
            Win32.WsExLayered | Win32.WsExTransparent | Win32.WsExToolWindow | Win32.WsExNoActivate,
            ClassName, null, Win32.WsPopup, 0, 0, 1, 1, 0, 0, 0, 0);
        if (_window == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        Win32.SetProp(_window, "NonRudeHWND", 1); // Windows не должна принять накладку за полноэкранную программу
        SetStrength(0);
    }

    public nint Handle => _window;

    public bool IsVisible { get; private set; }

    /// <param name="strength">От 0 — накладки не видно — до 1.</param>
    public void SetStrength(float strength) =>
        Win32.SetLayeredWindowAttributes(_window, 0, (byte)Math.Clamp(MathF.Round(strength * 255f), 0f, 255f), ByAlpha);

    /// <summary>Ставит накладку под окно и под его диалоги.</summary>
    public void PlaceUnder(nint window)
    {
        const uint rootOwner = 3;
        const int extendedStyle = -20;
        const uint show = 0x0040; // SWP_SHOWWINDOW: ShowWindow подняла бы накладку поверх самого окна
        const int left = 76, top = 77, width = 78, height = 79; // SM_*VIRTUALSCREEN
        var owner = Win32.GetAncestor(window, rootOwner) is not 0 and var root && WindowInspector.IsShown(root) ? root : window;

        // Под окном «поверх всех» накладка сама стала бы такой же и закрыла бы панели
        var isTopmost = ((uint)Win32.GetWindowLongPtr(owner, extendedStyle) & Win32.WsExTopmost) != 0;
        Win32.SetWindowPos(
            _window, isTopmost ? 0 : owner, Win32.GetSystemMetrics(left), Win32.GetSystemMetrics(top),
            Win32.GetSystemMetrics(width), Win32.GetSystemMetrics(height), Win32.SwpNoActivate | show);
        IsVisible = true;
    }

    public void Hide()
    {
        if (IsVisible)
        {
            Win32.ShowWindow(_window, Win32.SwHide);
            IsVisible = false;
        }
    }

    private static void Register()
    {
        if (_registered)
        {
            return;
        }

        const int blackBrush = 4;
        fixed (char* name = ClassName)
        {
            var description = new Win32.WindowClass
            {
                Size = (uint)sizeof(Win32.WindowClass), Procedure = &Procedure, ClassName = name, Background = Win32.GetStockObject(blackBrush),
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
