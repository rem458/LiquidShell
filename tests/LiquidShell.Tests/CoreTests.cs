using System.IO;
using LiquidShell.Core.Animation;
using LiquidShell.Core.Safety;
using LiquidShell.Core.Settings;
using LiquidShell.Rendering.Glass;
using Xunit;

namespace LiquidShell.Tests;

public sealed class SpringTests
{
    [Theory]
    [InlineData(0.5)]
    [InlineData(1.0)]
    [InlineData(1.7)]
    public void Движение_не_зависит_от_частоты_кадров(double damping)
    {
        var slow = new Spring(0, 0.4, damping) { Target = 100 };
        var fast = new Spring(0, 0.4, damping) { Target = 100 };

        for (var i = 0; i < 6; i++)
        {
            slow.Advance(1.0 / 30);
        }

        for (var i = 0; i < 33; i++)
        {
            fast.Advance(1.0 / 165);
        }

        Assert.Equal(slow.Value, fast.Value, 6);
        Assert.Equal(slow.Velocity, fast.Velocity, 5);
        Assert.InRange(slow.Value, 1, 130);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(1.0)]
    [InlineData(1.7)]
    public void Пружина_останавливается_точно_в_цели(double damping)
    {
        var spring = new Spring(5, 0.3, damping) { Target = -20 };
        for (var i = 0; i < 1000 && !spring.IsSettled; i++)
        {
            spring.Advance(1.0 / 60);
        }

        Assert.True(spring.IsSettled);
        Assert.Equal(-20, spring.Value);
    }

    [Fact]
    public void Слабое_затухание_даёт_отскок_а_критическое_нет()
    {
        Assert.True(Peak(0.4) > 1.05);
        Assert.True(Peak(1.0) <= 1.0);

        static double Peak(double damping)
        {
            var spring = new Spring(0, 0.3, damping) { Target = 1 };
            var peak = 0.0;
            for (var i = 0; i < 300; i++)
            {
                spring.Advance(1.0 / 120);
                peak = Math.Max(peak, spring.Value);
            }

            return peak;
        }
    }
}

public sealed class StorageTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("liquidshell-tests-").FullName;

    private string JournalPath => Path.Combine(_folder, "journal.json");

    [Fact]
    public void Журнал_переживает_перезапуск()
    {
        var journal = new SessionJournal(JournalPath);
        journal.RecordTaskbar(new TaskbarBackup(AutoHide: true));
        journal.RecordTaskbar(new TaskbarBackup(AutoHide: false)); // уже наше состояние, не исходное
        journal.RecordWindow(new StyledWindow(10, 1));
        journal.RecordWindow(new StyledWindow(20, 2));
        journal.RecordWindow(new StyledWindow(20, 2));
        journal.ForgetWindow(10);

        var state = SessionJournal.Read(JournalPath);
        Assert.Equal(new TaskbarBackup(true), state.Taskbar);
        Assert.Equal([new StyledWindow(20, 2)], state.Windows);
        Assert.False(state.IsEmpty);

        journal.Clear();
        Assert.True(SessionJournal.Read(JournalPath).IsEmpty);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ \"Taskbar\": {")]
    [InlineData("null")]
    [InlineData("{ \"Windows\": null }")]
    public void Повреждённый_журнал_требует_полного_отката(string content)
    {
        File.WriteAllText(JournalPath, content);
        var state = SessionJournal.Read(JournalPath);
        Assert.True(state.Damaged);
        Assert.False(state.IsEmpty);
    }

    [Fact]
    public void Без_журнала_откатывать_нечего() => Assert.True(SessionJournal.Read(JournalPath).IsEmpty);

    [Fact]
    public void Настройки_сохраняются_и_читаются()
    {
        var store = new SettingsStore(Path.Combine(_folder, "settings.json"));
        var settings = new AppSettings { LiveGlass = false, Dock = GlassPresets.Lens };
        store.Save(settings);
        Assert.Equal(settings, store.Load());
    }

    [Fact]
    public void Недопустимые_значения_исправляются()
    {
        var path = Path.Combine(_folder, "settings.json");
        File.WriteAllText(path, """{ "Dock": { "Blur": 900, "CornerRadius": -5 }, "TopBar": null }""");
        var settings = new SettingsStore(path).Load();
        Assert.Equal(3f, settings.Dock.Blur);
        Assert.Equal(0f, settings.Dock.CornerRadius);
        Assert.Equal(GlassPresets.MenuBar, settings.TopBar);
        Assert.Equal(0.69f, new GlassPreset { Refraction = float.NaN }.Clamped().Refraction);
    }

    [Fact]
    public void Испорченные_настройки_откладываются_а_не_теряются()
    {
        var path = Path.Combine(_folder, "settings.json");
        File.WriteAllText(path, "не JSON");
        Assert.Equal(new AppSettings(), new SettingsStore(path).Load());
        Assert.Equal("не JSON", File.ReadAllText(path + ".bad"));
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);
}

public sealed class GlassGeometryTests
{
    [Theory]
    [InlineData(40, 200, 1)]
    [InlineData(40, 45, 1)]
    [InlineData(40, 40, 1)]
    [InlineData(65, 20, 1)]
    [InlineData(40, 200, 0)]
    public void Срез_угла_совпадает_с_дугой_окружности(float radius, float half, float smoothing)
    {
        var (extended, exponent) = GlassGeometry.Corner(radius, half, smoothing);
        var limited = Math.Min(radius, half);

        Assert.InRange(extended, limited, half);
        Assert.InRange(exponent, 1.999f, 4f);

        // Глубина среза по диагонали: r·(1 − 2^(−1/n))
        var inset = extended * (1 - Math.Pow(2, -1 / exponent));
        Assert.Equal(limited * (1 - Math.Sqrt(0.5)), inset, 3);
    }

    [Theory]
    [InlineData(0.05f, 1f)]
    [InlineData(0.25f, 1f)]
    [InlineData(0.5f, 1f)]
    [InlineData(1f, 1f)]
    [InlineData(1f, 2f)]
    [InlineData(3f, 1.5f)]
    public void Размытие_даёт_нужную_сигму(float blur, float scale)
    {
        var plan = GlassGeometry.PlanBlur(blur, scale);
        Assert.InRange(plan.Taps.Length, 1, 8);
        Assert.Equal(1.0, plan.CenterWeight + (2 * plan.Taps.Sum(tap => (double)tap.Weight)), 5);

        // Дисперсия складывается из ядра Гаусса и уменьшения картинки
        var factor = 1 << plan.Downsamples;
        var variance = (2 * plan.Taps.Sum(tap => (double)tap.Weight * tap.Offset * tap.Offset) * factor * factor)
            + (((factor * factor) - 1) / 12.0);
        var expected = blur * GlassGeometry.FullBlurSigma * scale;
        Assert.InRange(Math.Sqrt(variance) / expected, 0.93, 1.07);
    }

    [Fact]
    public void Нулевое_размытие_пропускается() => Assert.True(GlassGeometry.PlanBlur(0f, 1f).IsEmpty);
}
