using System.Runtime.InteropServices;

namespace LiquidShell.Native.Devices;

/// <summary>
/// Весь звук компьютера, кроме нашего: стерео, 44100 Гц, 16 бит. Микрофон не участвует.
/// Создавать, читать и освобождать в одном потоке MTA.
/// </summary>
public sealed unsafe class SystemSound : IDisposable
{
    public const int Rate = 44100;

    private readonly IAudioClient _client;
    private readonly IAudioCaptureClient _capture;

    public SystemSound()
    {
        _client = PlayerSound.Open(Environment.ProcessId, except: true);
        _capture = (IAudioCaptureClient)_client.GetService(typeof(IAudioCaptureClient).GUID);
        _client.Start();
    }

    /// <summary>Забирает всё, что прозвучало с прошлого вызова. Когда ничего не играет, Windows ничего и не присылает.</summary>
    public void Read(List<short> into)
    {
        const uint silent = 2;
        while (_capture.GetNextPacketSize(out var size) >= 0 && size > 0)
        {
            if (_capture.GetBuffer(out var data, out var frames, out var flags, out _, out _) < 0)
            {
                return;
            }

            var count = (int)frames * 2;
            if ((flags & silent) != 0)
            {
                CollectionsMarshal.SetCount(into, into.Count + count);
                CollectionsMarshal.AsSpan(into)[^count..].Clear();
            }
            else
            {
                into.AddRange(new ReadOnlySpan<short>((void*)data, count));
            }

            _ = _capture.ReleaseBuffer(frames);
        }
    }

    public void Dispose()
    {
        _ = _client.Stop();
        Marshal.FinalReleaseComObject(_client);
    }
}
