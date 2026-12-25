using System.Runtime.InteropServices;

namespace LiquidShell.Native.Shell;

/// <summary>Отправка сочетаний клавиш активной программе.</summary>
public static partial class Keyboard
{
    public const byte Control = 0x11;
    public const byte Shift = 0x10;
    public const byte Alt = 0x12;
    public const byte Windows = 0x5B;

    /// <summary>Метка собственных нажатий: по ней перехватчик отличает их от чужих.</summary>
    internal const nuint Signature = 0x4C535348;

    private const uint KeyUp = 2;

    /// <summary>Нажимает клавиши по порядку и отпускает в обратном.</summary>
    public static void Press(params ReadOnlySpan<byte> keys)
    {
        foreach (var key in keys)
        {
            SendKey(key, 0, 0, Signature);
        }

        for (var i = keys.Length - 1; i >= 0; i--)
        {
            SendKey(keys[i], 0, KeyUp, Signature);
        }
    }

    /// <summary>Удерживается ли клавиша.</summary>
    public static bool IsHeld(int key) => Win32.GetAsyncKeyState(key) < 0;

    /// <summary>Включён ли Caps Lock. Поток, у которого есть окна, видел бы устаревшее состояние, поэтому вызывать в фоне.</summary>
    public static bool IsCapsLockOn() => (GetKeyState(0x14) & 1) != 0;

    [LibraryImport("user32.dll")]
    private static partial short GetKeyState(int key);

    /// <summary>Блокирует компьютер. Послать Win+L нельзя: Windows принимает его только с клавиатуры.</summary>
    public static void LockScreen() => LockWorkStation();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool LockWorkStation();

    [LibraryImport("user32.dll", EntryPoint = "keybd_event")]
    internal static partial void SendKey(byte key, byte scan, uint flags, nuint extra);
}
