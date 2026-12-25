using LiquidShell.Core.Imaging;
using LiquidShell.Core.Search;
using LiquidShell.Core.Settings;
using Xunit;

namespace LiquidShell.Tests;

public sealed class AdditionTests
{
    [Theory]
    [InlineData("таймер 10 мин", 600)]
    [InlineData("Таймер 10", 600)]
    [InlineData("таймер на 1 ч 30 мин", 5400)]
    [InlineData("таймер 1,5 часа", 5400)]
    [InlineData("таймер 1:30", 90)]
    [InlineData("таймер 1:00:05", 3605)]
    [InlineData("таймер полчаса", 1800)]
    [InlineData("таймер 45 секунд", 45)]
    [InlineData("timer 5m", 300)]
    public void Таймер_понимает_запись(string query, int seconds)
    {
        Assert.True(TimerQuery.TryParse(query, out var length));
        Assert.Equal(seconds, length.TotalSeconds);
    }

    [Theory]
    [InlineData("таймер")]
    [InlineData("таймер 0")]
    [InlineData("таймер 25 ч")]
    [InlineData("таймер 1:75")]
    [InlineData("таймеры 10")]
    [InlineData("таймер завтра")]
    [InlineData("таймер 11111111111111111111111111111111111111111111111111111111111111x")]
    [InlineData("10 мин")]
    public void Непонятное_таймером_не_становится(string query) => Assert.False(TimerQuery.TryParse(query, out _));

    [Fact]
    public void Длительность_описывается_словами()
    {
        Assert.Equal("1 ч 30 мин", TimerQuery.Describe(TimeSpan.FromMinutes(90)));
        Assert.Equal("45 сек", TimerQuery.Describe(TimeSpan.FromSeconds(45)));
        Assert.Equal("24 ч", TimerQuery.Describe(TimeSpan.FromHours(24)));
    }

    [Fact]
    public void Файлы_упорядочены_по_точности_и_времени()
    {
        var day = new DateTime(2026, 1, 1);
        (string Name, DateTime Time)[] files =
            [("Мойотчёт.txt", day), ("Старый отчёт.txt", day), ("Отчёт 1.txt", day), ("Другое.txt", day.AddYears(1)), ("Отчёт 2.txt", day.AddDays(1))];
        Assert.Equal(
            ["Отчёт 2.txt", "Отчёт 1.txt", "Старый отчёт.txt", "Мойотчёт.txt", "Другое.txt"],
            FileRank.Order("отчёт", files, file => file.Name, file => file.Time).Select(file => file.Name));
        Assert.Equal(["а_б", "___"], FileRank.Words("  а'б  %*\" "));
        Assert.Empty(FileRank.Words("   "));
    }

    [Theory]
    [InlineData(22, 8, 23, true)]
    [InlineData(22, 8, 3, true)]
    [InlineData(22, 8, 8, false)]
    [InlineData(7, 20, 7, true)]
    [InlineData(7, 20, 20, false)]
    [InlineData(5, 5, 5, false)]
    public void Часть_суток_переходит_через_полночь(int from, int to, int hour, bool inside) =>
        Assert.Equal(inside, DayPeriod.Contains(new DateTime(2026, 12, 22, hour, 0, 0), from, to));

    [Fact]
    public void Часы_расписания_исправляются_и_сравниваются()
    {
        var settings = new ShellSettings { LightFrom = -3, DarkFrom = 99 }.Normalized();
        Assert.Equal((0, 23), (settings.LightFrom, settings.DarkFrom));
        Assert.NotEqual(new ShellSettings(), new ShellSettings { QuietTo = 9 });
        Assert.NotEqual(new ShellSettings(), new ShellSettings { MacCursor = false });
        Assert.NotEqual(new ShellSettings(), new ShellSettings { ThemeByTime = true });
    }

    [Fact]
    public void Пометка_рисуется_на_месте_и_не_портит_исходник()
    {
        const int size = 60;
        var source = new byte[size * size * 4];
        Array.Fill(source, (byte)255);
        var marked = ShotPainter.Render(source, size, size, [new ShotMark(ShotTool.Pen, [new(10, 30), new(50, 30)], 0xFF0000, 6f)]);
        Assert.All(source, value => Assert.Equal(255, value));
        Assert.Equal([0, 0, 255, 255], marked.AsSpan(((30 * size) + 30) * 4, 4).ToArray());
        Assert.Equal([255, 255, 255, 255], marked.AsSpan(((10 * size) + 30) * 4, 4).ToArray());

        // За краем снимка ничего не ломается
        ShotPainter.Render(source, size, size, [new ShotMark(ShotTool.Arrow, [new(-50, -50), new(500, 300)], 0, 6f), new ShotMark(ShotTool.Hide, [new(50, 50), new(90, 90)], 0, 6f)]);
    }

    [Fact]
    public void Замазанное_нельзя_прочитать()
    {
        // Два разных «текста» с одинаковой долей чёрного: после замазывания клетки почти не отличаются
        const int width = 160;
        const int height = 40;
        var first = Hidden(x => x / 4 % 2 == 0);
        var second = Hidden(x => x / 4 % 2 == 1);
        var difference = first.Zip(second, (a, b) => Math.Abs(a - b)).Max();
        Assert.InRange(difference, 0, 50);

        byte[] Hidden(Func<int, bool> dark)
        {
            var data = new byte[width * height * 4];
            for (var i = 0; i < width * height; i++)
            {
                data.AsSpan(i * 4, 3).Fill(dark(i % width) ? (byte)0 : (byte)255);
                data[(i * 4) + 3] = 255;
            }

            return ShotPainter.Render(data, width, height, [new ShotMark(ShotTool.Hide, [new(0, 0), new(width, height)], 0, 1f)]);
        }
    }

    [Fact]
    public void Увеличение_сохраняет_ровный_цвет()
    {
        var source = Enumerable.Repeat((byte)77, 5 * 3 * 4).ToArray();
        var big = ShotPainter.Double(source, 5, 3);
        Assert.Equal(10 * 6 * 4, big.Length);
        Assert.All(big, value => Assert.Equal(77, value));
    }
}