using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using LiquidShell.Core.Media;

namespace LiquidShell.Native.Devices;

/// <summary>
/// Слушает, что играет одна программа, и сообщает громкость басов, середины и верхов. Берётся звук, который
/// компьютер и так воспроизводит: микрофон не участвует, ничего не сохраняется.
/// </summary>
public sealed unsafe class PlayerSound : IDisposable
{
    private const int Rate = 44100;
    private const int Tact = 33; // мс

    private readonly ManualResetEvent _stop = new(false);
    private readonly Action<string>? _log;
    private volatile float[]? _levels;

    /// <param name="source">Как проигрыватель назвал себя Windows. Если программу не найти, слушается весь звук, кроме нашего.</param>
    public PlayerSound(string source, Action<string>? log = null)
    {
        _log = log;
        var thread = new Thread(() => Run(source)) { IsBackground = true, Name = "Звук проигрывателя" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    /// <summary>Уровни от 0 до 1, от басов к верхам. null, пока звука нет или его не удалось получить.</summary>
    public float[]? Levels => _levels;

    /// <summary>Слушается именно проигрыватель, а не весь компьютер.</summary>
    public bool IsExact { get; private set; }

    /// <summary>Главный процесс проигрывателя: звук может идти из его дочернего.</summary>
    internal static int? FindProcess(string source)
    {
        var name = Path.GetFileNameWithoutExtension(source[(source.LastIndexOf('!') + 1)..]);
        var packaged = source.Contains('!');
        (int Id, DateTime Start)? found = null;
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if ((process.ProcessName.Equals(name, StringComparison.OrdinalIgnoreCase)
                            || (packaged && string.Equals(ProcessPath.GetPackagedId(process.Id), source, StringComparison.OrdinalIgnoreCase)))
                        && (found is null || process.StartTime < found.Value.Start))
                    {
                        found = (process.Id, process.StartTime);
                    }
                }
                catch (Exception error) when (error is InvalidOperationException or Win32Exception)
                {
                    // Процесс закрылся или принадлежит системе
                }
            }
        }

        return found?.Id;
    }

    private void Run(string source)
    {
        IAudioClient? client = null;
        try
        {
            var process = source.Length > 0 ? FindProcess(source) : null;
            IsExact = process is not null;
            client = Open(process ?? Environment.ProcessId, except: process is null);
            var capture = client.GetService(typeof(IAudioCaptureClient).GUID);
            var bands = new SoundBands(Rate);
            var clock = Stopwatch.StartNew();
            client.Start();
            while (!_stop.WaitOne(Tact))
            {
                Read((IAudioCaptureClient)capture, bands);
                var seconds = (float)clock.Elapsed.TotalSeconds;
                clock.Restart();
                _levels = bands.Read(seconds);
            }
        }
        catch (Exception error)
        {
            // Полоски — украшение: из-за них оболочка закрываться не должна ни при какой ошибке
            _log?.Invoke($"Звук проигрывателя недоступен: {error.Message}");
        }
        finally
        {
            _levels = null;
            if (client is not null)
            {
                _ = client.Stop();
                Marshal.FinalReleaseComObject(client);
            }
        }
    }

    private static void Read(IAudioCaptureClient capture, SoundBands bands)
    {
        const uint silent = 2;
        var any = false;
        while (capture.GetNextPacketSize(out var size) >= 0 && size > 0)
        {
            if (capture.GetBuffer(out var data, out var frames, out var flags, out _, out _) < 0)
            {
                break;
            }

            any = true;
            if ((flags & silent) != 0)
            {
                bands.AddSilence((int)frames);
            }
            else
            {
                bands.Add(new ReadOnlySpan<short>((void*)data, (int)frames * 2));
            }

            _ = capture.ReleaseBuffer(frames);
        }

        if (!any)
        {
            bands.AddSilence(Rate * Tact / 1000); // ничего не играет, и Windows ничего не присылает
        }
    }

    internal static IAudioClient Open(int process, bool except)
    {
        const ushort blob = 65;
        var target = new LoopbackTarget { Kind = 1, Process = process, Except = except ? 1 : 0 };
        var parameters = new PropertyValue { Type = blob, Pointer = sizeof(LoopbackTarget), Extra = (nint)(&target) };
        var id = typeof(IAudioClient).GUID;
        var waiter = new ActivationWaiter();
        Marshal.ThrowExceptionForHR(ActivateAudioInterfaceAsync(@"VAD\Process_Loopback", ref id, ref parameters, waiter, out _));
        var client = waiter.Wait();

        const uint loopback = 0x20000;
        const uint convert = 0x80000000;
        const long buffer = 2_000_000; // 200 мс
        var format = new WaveFormat
        {
            Tag = 1, Channels = 2, Rate = Rate, BytesPerSecond = Rate * 4, BlockAlign = 4, Bits = 16,
        };
        Marshal.ThrowExceptionForHR(client.Initialize(0, loopback | convert, buffer, 0, ref format, 0));
        return client;
    }

    public void Dispose() => _stop.Set();

    [DllImport("mmdevapi.dll", ExactSpelling = true)]
    private static extern int ActivateAudioInterfaceAsync(
        [MarshalAs(UnmanagedType.LPWStr)] string device, ref Guid id, ref PropertyValue parameters,
        IActivationHandler handler, out IActivationOperation operation);

    [StructLayout(LayoutKind.Sequential)]
    private struct LoopbackTarget
    {
        public int Kind;
        public int Process;
        public int Except;
    }

    private sealed class ActivationWaiter : IActivationHandler
    {
        private readonly ManualResetEventSlim _ready = new();
        private object? _client;
        private int _result;

        public void ActivateCompleted(IActivationOperation operation)
        {
            operation.GetActivateResult(out _result, out _client);
            _ready.Set();
        }

        public IAudioClient Wait()
        {
            if (!_ready.Wait(5000))
            {
                throw new TimeoutException(Tr("Windows не ответила"));
            }

            Marshal.ThrowExceptionForHR(_result);
            return (IAudioClient)_client!;
        }
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 2)]
internal struct WaveFormat
{
    public ushort Tag;
    public ushort Channels;
    public int Rate;
    public int BytesPerSecond;
    public ushort BlockAlign;
    public ushort Bits;
    public ushort Extra;
}

[ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IActivationHandler
{
    void ActivateCompleted(IActivationOperation operation);
}

[ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IActivationOperation
{
    void GetActivateResult(out int result, [MarshalAs(UnmanagedType.IUnknown)] out object? instance);
}

[ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioClient
{
    [PreserveSig]
    int Initialize(int mode, uint flags, long buffer, long period, ref WaveFormat format, nint session);

    void GetBufferSize(out uint frames);

    void GetStreamLatency(out long latency);

    void GetCurrentPadding(out uint frames);

    void IsFormatSupported();

    void GetMixFormat();

    void GetDevicePeriod(out long normal, out long minimum);

    void Start();

    [PreserveSig]
    int Stop();

    void Reset();

    void SetEventHandle(nint handle);

    [return: MarshalAs(UnmanagedType.IUnknown)]
    object GetService([MarshalAs(UnmanagedType.LPStruct)] Guid id);
}

[ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioCaptureClient
{
    [PreserveSig]
    int GetBuffer(out nint data, out uint frames, out uint flags, out ulong position, out ulong time);

    [PreserveSig]
    int ReleaseBuffer(uint frames);

    [PreserveSig]
    int GetNextPacketSize(out uint frames);
}