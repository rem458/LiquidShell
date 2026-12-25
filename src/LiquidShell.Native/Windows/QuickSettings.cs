namespace LiquidShell.Native.Windows;

/// <summary>Стандартная панель быстрых настроек Windows: Win+A или щелчок по значкам сети и звука в трее.</summary>
public static unsafe class QuickSettings
{
    public static bool Owns(nint window)
    {
        const int capacity = 64;
        var name = stackalloc char[capacity];
        return new string(name, 0, Win32.GetClassName(window, name, capacity)) == "ControlCenterWindow";
    }

    /// <summary>То же сочетание закрывает открытую панель.</summary>
    public static void Close() => Shell.Keyboard.Press(Shell.Keyboard.Windows, (byte)'A');
}