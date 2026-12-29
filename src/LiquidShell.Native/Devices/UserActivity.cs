using System.Runtime.InteropServices;

namespace LiquidShell.Native.Devices;

/// <summary>Когда человек последний раз трогал мышь или клавиатуру и не просят ли программы держать экран включённым.</summary>
public static unsafe partial class UserActivity
{
    private const int SystemExecutionState = 16;
    private const uint DisplayRequired = 2;

    /// <summary>Время последнего нажатия или движения мыши по часам <see cref="Environment.TickCount"/>.</summary>
    public static uint LastInput
    {
        get
        {
            var info = new LastInputInfo { Size = (uint)sizeof(LastInputInfo) };
            return GetLastInputInfo(ref info) ? info.Time : (uint)Environment.TickCount;
        }
    }

    /// <summary>Сколько компьютер стоит без дела.</summary>
    public static TimeSpan Idle => TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - LastInput));

    /// <summary>Идёт видео, звонок или показ слайдов: программа попросила не гасить экран.</summary>
    public static bool IsDisplayNeeded
    {
        get
        {
            uint state = 0;
            return CallNtPowerInformation(SystemExecutionState, 0, 0, &state, sizeof(uint)) == 0 && (state & DisplayRequired) != 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLastInputInfo(ref LastInputInfo info);

    [LibraryImport("powrprof.dll")]
    private static partial int CallNtPowerInformation(int level, nint input, uint inputSize, void* output, uint outputSize);
}
