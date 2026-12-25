using LiquidShell.Core.Rules;
using Xunit;

namespace LiquidShell.Tests;

/// <summary>Записи сняты с настоящего компьютера: общая и для отдельного монитора.</summary>
public sealed class NightLightTests
{
    private const string Common = "434201000A0201002A06B2D7AAD9062A2B0E1343420100D00A02C614FFEAF4E2D5C6E4EE0100000000";
    private const string Monitor = "434201000A0201002A0696E9B8D9062A2B0E1443420100D00A02C614FFEAF4E2D5C6E4EE010100000000";

    [Theory]
    [InlineData(Common)]
    [InlineData(Monitor)]
    public void Ночной_свет_включается_и_выключается_без_потерь(string record)
    {
        var off = Convert.FromHexString(record);
        var state = NightLightState.Read(off)!;
        Assert.False(state.IsOn);
        Assert.InRange(state.Time, 1_700_000_000, 2_000_000_000);

        var on = NightLightState.Change(off, on: true, state.Time + 100)!;
        Assert.Equal(new NightLightState(true, state.Time + 100), NightLightState.Read(on));
        Assert.Equal(off.Length + 2, on.Length);
        Assert.Equal(off[18] + 2, on[18]); // длина вложенной записи

        // Обратно — та же запись, отличается только время
        Assert.Equal(off, NightLightState.Change(on, on: false, 0)! is { } back ? [.. off[..10], .. off[10..15], .. back[15..]] : []);
        Assert.True(NightLightState.Read(NightLightState.Change(on, on: false, 0)!)!.Time > state.Time + 100);
        Assert.Equal(on.Length, NightLightState.Change(on, on: true, 0)!.Length); // повторное включение ничего не портит
    }

    [Fact]
    public void Незнакомая_запись_не_трогается()
    {
        var known = Convert.FromHexString(Common);
        for (var length = 0; length < 24; length++)
        {
            Assert.Null(NightLightState.Change(known.AsSpan(0, length), on: true, 1));
        }

        var other = (byte[])known.Clone();
        other[16] = 0x55;
        Assert.Null(NightLightState.Read(other));
        Assert.Null(NightLightState.Change([], on: true, 1));
    }
}
