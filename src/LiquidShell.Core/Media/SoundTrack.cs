namespace LiquidShell.Core.Media;

/// <summary>
/// Звуковая дорожка записи. Пока ничего не играет, Windows звук не присылает, поэтому тишину
/// приходится вставлять самим: иначе звук уехал бы от картинки.
/// </summary>
/// <param name="rate">Отсчётов в секунду на канал; каналов два.</param>
public sealed class SoundTrack(int rate)
{
    private const double Gap = 0.12; // меньшие расхождения — обычная неровность доставки

    private readonly List<short> _waiting = [];
    private long _written; // отсчётов на канал с начала записи
    private long _read;

    /// <summary>До какого времени звук уже отдан.</summary>
    public TimeSpan Position => TimeSpan.FromSeconds(_read / (double)rate);

    /// <summary>Добавляет только что услышанное.</summary>
    /// <param name="now">Время записи.</param>
    public void Add(ReadOnlySpan<short> samples, TimeSpan now)
    {
        var length = samples.Length / 2;
        var behind = (long)(now.TotalSeconds * rate) - length - _written;
        if (behind > Gap * rate)
        {
            Silence(behind);
        }

        _waiting.AddRange(samples);
        _written += length;
    }

    /// <summary>Отдаёт кусок дорожки. Чего так и не прислали, считается тишиной.</summary>
    /// <param name="latency">Сколько ждать опоздавший звук.</param>
    /// <returns>null, если ещё рано.</returns>
    public byte[]? Take(int length, TimeSpan now, TimeSpan latency)
    {
        var missing = _read + length - _written;
        if (missing > 0)
        {
            if ((now - latency).TotalSeconds * rate < _read + length)
            {
                return null;
            }

            Silence(missing);
        }

        var bytes = new byte[length * 4];
        System.Runtime.InteropServices.MemoryMarshal.AsBytes(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_waiting)[..(length * 2)]).CopyTo(bytes);
        _waiting.RemoveRange(0, length * 2);
        _read += length;
        return bytes;
    }

    private void Silence(long length)
    {
        _waiting.AddRange(new short[length * 2]);
        _written += length;
    }
}
