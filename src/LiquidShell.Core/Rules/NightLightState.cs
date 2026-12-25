namespace LiquidShell.Core.Rules;

/// <summary>
/// Запись, в которой Windows хранит, включён ли ночной свет. Способа переключить его для программ нет, поэтому
/// меняется сама запись. Вид у неё жёсткий: при малейшем отличии от известного она не трогается.
/// </summary>
/// <param name="Time">Когда запись изменили, в секундах с 1970 года.</param>
public sealed record NightLightState(bool IsOn, long Time)
{
    private const int TimeStart = 10;
    private const byte InnerField = 0x0E;

    private static ReadOnlySpan<byte> Outer => [0x43, 0x42, 0x01, 0x00, 0x0A, 0x02, 0x01, 0x00, 0x2A, 0x06];

    private static ReadOnlySpan<byte> Middle => [0x2A, 0x2B, InnerField];

    private static ReadOnlySpan<byte> Header => [0x43, 0x42, 0x01, 0x00];

    private static ReadOnlySpan<byte> OnMark => [0x10, 0x00];

    /// <returns>null, если запись устроена иначе, чем ожидалось.</returns>
    public static NightLightState? Read(ReadOnlySpan<byte> data) =>
        Find(data, out var time, out var inner) ? new NightLightState(data[(inner + Header.Length)..].StartsWith(OnMark), time) : null;

    /// <summary>Та же запись, но с включённым или выключенным ночным светом.</summary>
    /// <param name="now">Время изменения. Запись старее прежней Windows не примет, поэтому оно всегда растёт.</param>
    /// <returns>null, если запись незнакомая.</returns>
    public static byte[]? Change(ReadOnlySpan<byte> data, bool on, long now)
    {
        if (Read(data) is not { } state)
        {
            return null;
        }

        Find(data, out _, out var inner);
        var length = data[inner - 1];
        var rest = data[(inner + Header.Length)..];
        if (state.IsOn)
        {
            rest = rest[OnMark.Length..];
            length -= (byte)OnMark.Length;
        }

        if (on)
        {
            length += (byte)OnMark.Length;
        }

        return [.. Outer, .. Pack(Math.Max(now, state.Time + 1)), .. Middle, length, .. Header, .. on ? OnMark : [], .. rest];
    }

    private static bool Find(ReadOnlySpan<byte> data, out long time, out int inner)
    {
        (time, inner) = (0, 0);
        if (!data.StartsWith(Outer))
        {
            return false;
        }

        var at = TimeStart;
        for (var shift = 0; ; shift += 7, at++)
        {
            if (at >= data.Length || shift > 35)
            {
                return false;
            }

            time |= (long)(data[at] & 0x7F) << shift;
            if (data[at] < 0x80)
            {
                break;
            }
        }

        at++;
        inner = at + Middle.Length + 1;
        return data[at..].StartsWith(Middle) && inner < data.Length && data[inner..].StartsWith(Header)
            && data[inner - 1] is > 6 and < 0x7E && inner + data[inner - 1] <= data.Length;
    }

    /// <summary>Число по семь бит в байте, младшие вперёд.</summary>
    private static byte[] Pack(long value)
    {
        var bytes = new List<byte>();
        for (; value >= 0x80; value >>= 7)
        {
            bytes.Add((byte)(value | 0x80));
        }

        bytes.Add((byte)value);
        return [.. bytes];
    }
}
