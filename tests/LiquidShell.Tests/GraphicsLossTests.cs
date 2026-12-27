using System.Collections.Concurrent;
using System.Drawing;
using System.Runtime.InteropServices;
using LiquidShell.App.Shell;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Rendering.Composition;
using SharpGen.Runtime;
using Vortice.Direct3D11;
using Xunit;

namespace LiquidShell.Tests;

/// <summary>
/// Сбой видеодрайвера. Устройство ломается по-настоящему, но только своё: Direct3D 11 работает
/// поверх Direct3D 12, а то умеет изображать потерю видеокарты. Другие программы этого не замечают.
/// </summary>
[Trait("Вид", "Рабочий стол")]
[Collection("Рабочий стол")]
public sealed unsafe partial class GraphicsLossTests(ITestOutputHelper output)
{
    private readonly ConcurrentQueue<string> _log = new();

    [Fact]
    public void Сбой_видеокарты_замечается_даже_когда_рисовать_нечего()
    {
        using var fragile = new FragileDevice();
        using var host = Start(fragile, out var panel);
        var frames = host.FramesRendered;
        fragile.Break();
        Eventually(() => fragile.Count == 2 && host.FramesRendered > frames, "Панель не нарисована заново");
        Eventually(() => Colors(panel.Window.View) > 1, "На панели ничего нет");

        host.Post(panel.Close);
        Eventually(() => !Win32.IsWindowVisible(panel.Window.View), "Панель не закрылась");
        Assert.Contains(_log, line => line.Contains("видеокарта, 0x887A", StringComparison.Ordinal));
    }

    [Fact]
    public void Сбой_во_время_открытия_и_закрытия_не_оставляет_панель_на_экране()
    {
        using var fragile = new FragileDevice();
        using var host = Start(fragile, out var panel);
        for (var i = 0; i < 4; i++)
        {
            var count = fragile.Count;
            host.Post(panel.Close);
            Thread.Sleep(30 * i);
            fragile.Break();
            Eventually(() => fragile.Count > count && !Win32.IsWindowVisible(panel.Window.View), "Закрытая панель осталась");

            count = fragile.Count;
            host.Post(panel.Open);
            Thread.Sleep(30 * i);
            fragile.Break();
            Eventually(() => fragile.Count > count && Colors(panel.Window.View) > 1, "Открытая панель пропала");
        }
    }

    [Fact]
    public void Видеокарта_возвращается_не_сразу()
    {
        using var fragile = new FragileDevice();
        using var host = Start(fragile, out var panel);
        fragile.Refusals = 3;
        fragile.Break();
        Eventually(() => fragile.Count == 2 && Colors(panel.Window.View) > 1, "Оболочка не дождалась видеокарты");
        Assert.DoesNotContain(_log, line => line.Contains("остановлен", StringComparison.Ordinal));
    }

    [Fact]
    public void После_нескольких_сбоев_живое_стекло_выключается()
    {
        using var fragile = new FragileDevice();
        var calmed = 0;
        using var host = Start(fragile, out var panel);
        host.Calmed += () => Interlocked.Increment(ref calmed);
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(i >= 3 ? 1 : 0, Volatile.Read(ref calmed));
            var count = fragile.Count;
            fragile.Break();
            Eventually(() => fragile.Count > count && Colors(panel.Window.View) > 1, "Панель не вернулась");
            Thread.Sleep(200);
        }

        Assert.Equal(1, Volatile.Read(ref calmed));
    }

    [Fact]
    public void Отказ_графики_внутри_щелчка_не_закрывает_программу()
    {
        using var fragile = new FragileDevice();
        using var host = Start(fragile, out var panel);
        panel.OnClick = () => throw new SharpGenException(new Result(unchecked((int)0x887A0005)));
        const uint down = 0x0201;
        const uint up = 0x0202;
        SendMessage(panel.Window.Input, down, 1, (100 << 16) | 100); // обработчик вызывает сама Windows
        SendMessage(panel.Window.Input, up, 0, (100 << 16) | 100);
        Eventually(() => fragile.Count == 2 && Colors(panel.Window.View) > 1, "Панель не нарисована заново");
    }

    private ShellHost Start(FragileDevice fragile, out Sample panel)
    {
        var host = new ShellHost(new AppSettings(), line =>
        {
            _log.Enqueue(line);
            output.WriteLine(line);
        }) { CreateGraphics = fragile.Create };
        Sample? created = null;
        host.Start(() =>
        {
            created = new Sample(host);
            created.Place();
            created.Open();
        }, () => { });
        Eventually(() => created is not null && Colors(created.Window.View) > 1, "Панель не появилась");
        panel = created!;
        return host;
    }

    private static void Eventually(Func<bool> condition, string message)
    {
        for (var i = 0; i < 120; i++)
        {
            if (condition())
            {
                return;
            }

            Thread.Sleep(50);
        }

        Assert.Fail(message);
    }

    /// <summary>Сколько разных цветов в окне: у пустого или спрятанного один.</summary>
    private static int Colors(nint window)
    {
        using var picture = new Bitmap(300, 300);
        using (var canvas = Graphics.FromImage(picture))
        {
            const uint wholeContent = 2;
            var context = canvas.GetHdc();
            PrintWindow(window, context, wholeContent);
            canvas.ReleaseHdc(context);
        }

        return Enumerable.Range(0, 2500).Select(i => picture.GetPixel(i % 50 * 6, i / 50 * 6).ToArgb()).Distinct().Count();
    }

    [LibraryImport("user32.dll")]
    private static partial int PrintWindow(nint window, nint context, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    private static partial nint SendMessage(nint window, uint message, nuint wParam, nint lParam);
    private sealed class Sample(ShellHost host) : GlassPanel(host, "LiquidShell.Sample")
    {
        protected override GlassPreset Preset => Host.Settings.ControlCenter;

        public void Place() => SetArea(new Box(100f, 100f, 200f, 200f));

        public Action? OnClick { get; set; }

        protected override void Draw(Canvas canvas)
        {
            Zone(new Box(0f, 0f, 200f, 200f), "всё", () => OnClick?.Invoke());
            canvas.Text("проба", new Box(0f, 0f, 200f, 40f), 14f, Theme.Text);
        }
    }

    private sealed partial class FragileDevice : IDisposable
    {
        private nint _device;

        public int Count { get; private set; }

        /// <summary>Сколько раз ещё отказать в новом устройстве.</summary>
        public int Refusals { get; set; }

        public GraphicsDevice Create()
        {
            if (Refusals-- > 0)
            {
                throw new COMException("видеокарта не готова", unchecked((int)0x887A0005));
            }

            GC.Collect(); // остатки прошлой проверки держали бы сломанное устройство
            GC.WaitForPendingFinalizers();
            Count++;
            Dispose();
            var id = new Guid("8b4f173b-2fea-4b80-8f58-4307191ab95d"); // ID3D12Device5
            Marshal.ThrowExceptionForHR(D3D12CreateDevice(0, 0xb000, id, out _device));
            var level = 0xb000;
            Marshal.ThrowExceptionForHR(D3D11On12CreateDevice(_device, 0x20, &level, 1, 0, 0, 0, out var device, out var context, 0));
            Marshal.Release(context);
            return new GraphicsDevice(new ID3D11Device(device));
        }

        /// <summary>ID3D12Device5::RemoveDevice.</summary>
        public void Break()
        {
            if (_device == 0)
            {
                return;
            }

            ((delegate* unmanaged<nint, void>)(*(nint**)_device)[58])(_device);
            Dispose(); // иначе Windows выдаст то же сломанное устройство ещё раз
        }

        public void Dispose()
        {
            if (_device != 0)
            {
                Marshal.Release(_device);
                _device = 0;
            }
        }

        [LibraryImport("d3d12.dll")]
        private static partial int D3D12CreateDevice(nint adapter, int level, in Guid id, out nint device);

        [LibraryImport("d3d11.dll")]
        private static partial int D3D11On12CreateDevice(
            nint device, uint flags, int* levels, uint levelCount, nint queues, uint queueCount, uint nodes, out nint result, out nint context, nint chosen);
    }
}
