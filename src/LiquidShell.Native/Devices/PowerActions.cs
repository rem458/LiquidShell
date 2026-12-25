using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LiquidShell.Native.Devices;

/// <summary>Что сделать с компьютером.</summary>
public enum PowerAction
{
    Sleep,
    Restart,
    ShutDown,
    SignOut,
}

/// <summary>Сон, перезагрузка и выключение, как в меню «Пуск».</summary>
public static partial class PowerActions
{
    /// <summary>Умеет ли компьютер спать.</summary>
    public static bool CanSleep => IsPwrSuspendAllowed();

    /// <summary>
    /// Программы с несохранёнными документами Windows, как обычно, не закрывает силой, а спрашивает о них.
    /// </summary>
    public static void Run(PowerAction action)
    {
        if (action == PowerAction.Sleep)
        {
            SetSuspendState(hibernate: false, force: false, wakeEventsDisabled: false);
            return;
        }

        var arguments = action switch
        {
            PowerAction.Restart => "/r /t 0",
            PowerAction.ShutDown => "/s /hybrid /t 0", // с быстрым запуском, как стандартная кнопка
            _ => "/l",
        };
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), arguments)
        {
            CreateNoWindow = true, UseShellExecute = false,
        })?.Dispose();
    }

    [LibraryImport("powrprof.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool IsPwrSuspendAllowed();

    [LibraryImport("powrprof.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool SetSuspendState(
        [MarshalAs(UnmanagedType.U1)] bool hibernate, [MarshalAs(UnmanagedType.U1)] bool force, [MarshalAs(UnmanagedType.U1)] bool wakeEventsDisabled);
}