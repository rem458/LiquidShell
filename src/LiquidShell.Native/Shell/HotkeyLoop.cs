using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LiquidShell.Native.Shell;

/// <summary>Что прервало ожидание.</summary>
public enum HotkeyLoopResult
{
    HotkeyPressed,
    ProcessExited,
}

/// <summary>
/// Глобальная горячая клавиша Ctrl+Alt+Shift+R и ожидание завершения процесса
/// в одном потоке. Окно для этого не требуется.
/// </summary>
public sealed unsafe class HotkeyLoop : IDisposable
{
    private const int HotkeyId = 1;
    private const uint ModAlt = 0x1;
    private const uint ModControl = 0x2;
    private const uint ModShift = 0x4;
    private const uint ModNoRepeat = 0x4000;
    private const uint QueueAllInput = 0x04FF;
    private const uint InputAvailable = 0x0004;
    private const uint Infinite = 0xFFFFFFFF;
    private const uint WaitFailed = 0xFFFFFFFF;

    /// <summary>Регистрирует клавишу. Ожидать её нужно в том же потоке.</summary>
    /// <exception cref="Win32Exception">Сочетание уже занято другой программой.</exception>
    public HotkeyLoop()
    {
        if (!Win32.RegisterHotKey(0, HotkeyId, ModAlt | ModControl | ModShift | ModNoRepeat, 'R'))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    /// <summary>Ждёт нажатия клавиши или завершения процесса.</summary>
    public HotkeyLoopResult Wait(SafeProcessHandle process)
    {
        var handle = process.DangerousGetHandle();
        while (true)
        {
            while (Win32.PeekMessage(out var message, 0, 0, 0, remove: 1))
            {
                if (message.Id == Win32.WmHotkey)
                {
                    return HotkeyLoopResult.HotkeyPressed;
                }
            }

            var result = Win32.MsgWaitForMultipleObjectsEx(1, &handle, Infinite, QueueAllInput, InputAvailable);
            if (result == 0)
            {
                return HotkeyLoopResult.ProcessExited;
            }

            if (result == WaitFailed)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
        }
    }

    public void Dispose() => Win32.UnregisterHotKey(0, HotkeyId);
}
