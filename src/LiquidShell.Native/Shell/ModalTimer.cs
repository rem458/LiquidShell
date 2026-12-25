using System.Runtime.InteropServices;

namespace LiquidShell.Native.Shell;

/// <summary>
/// Пока Windows переносит файл, она сама разбирает сообщения потока и не возвращает управление.
/// Таймер продолжает вызывать действие, поэтому панели не застывают. Создавать и освобождать в одном потоке.
/// </summary>
public sealed unsafe partial class ModalTimer : IDisposable
{
    [ThreadStatic]
    private static ModalTimer? _current;

    private readonly Action _tick;
    private readonly nuint _id;
    private bool _busy;

    /// <param name="tick">Не должно бросать исключений.</param>
    public ModalTimer(Action tick)
    {
        (_tick, _current) = (tick, this);
        _id = SetTimer(0, 0, 10, &OnTimer);
    }

    [UnmanagedCallersOnly]
    private static void OnTimer(nint window, uint message, nuint id, uint time)
    {
        if (_current is { _busy: false } timer)
        {
            timer._busy = true;
            timer._tick();
            timer._busy = false;
        }
    }

    public void Dispose()
    {
        _current = null;
        KillTimer(0, _id);
    }

    [LibraryImport("user32.dll")]
    private static partial nuint SetTimer(nint window, nuint id, uint period, delegate* unmanaged<nint, uint, nuint, uint, void> callback);

    [LibraryImport("user32.dll")]
    private static partial int KillTimer(nint window, nuint id);
}