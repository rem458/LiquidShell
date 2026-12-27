using System.Reflection;
using Vortice.Direct2D1;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;
using FeatureLevel = Vortice.Direct3D.FeatureLevel;

namespace LiquidShell.Rendering.Composition;

/// <summary>
/// Графические устройства одного потока отрисовки: Direct3D для стекла,
/// Direct2D для текста и DirectComposition для вывода на экран.
/// </summary>
public sealed class GraphicsDevice : IDisposable
{
    private readonly ID3D11DeviceContext4 _signals;
    private readonly ID3D11Fence _fence;
    private readonly AutoResetEvent _finished = new(false);
    private ulong _fenceValue;

    public GraphicsDevice()
        : this(Create())
    {
    }

    /// <param name="device">Готовое устройство: тесты дают такое, которое можно сломать.</param>
    public GraphicsDevice(ID3D11Device device)
    {
        Device = device;
        Context = device.ImmediateContext;

        // Захват экрана обращается к устройству из собственных потоков
        using (var multithread = Context.QueryInterface<ID3D11Multithread>())
        {
            multithread.SetMultithreadProtected(true);
        }

        _signals = Context.QueryInterface<ID3D11DeviceContext4>();
        using (var device5 = Device.QueryInterface<ID3D11Device5>())
        {
            _fence = device5.CreateFence<ID3D11Fence>(0, FenceFlags.None);
        }

        Dxgi = Device.QueryInterface<IDXGIDevice>();
        using (var factory = D2D1.D2D1CreateFactory<ID2D1Factory1>())
        {
            Direct2D = factory.CreateDevice(Dxgi);
        }

        Composition = DComp.DCompositionCreateDevice<IDCompositionDevice>(Dxgi);
        using var adapter = Dxgi.GetAdapter();
        AdapterName = adapter.Description.Description.TrimEnd('\0', ' ');
    }

    private static ID3D11Device Create()
    {
        D3D11.D3D11CreateDevice(
            null,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport,
            [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0],
            out ID3D11Device? device).CheckError();
        return device!;
    }

    public ID3D11Device Device { get; }

    public ID3D11DeviceContext Context { get; }

    public IDXGIDevice Dxgi { get; }

    public ID2D1Device Direct2D { get; }

    public IDCompositionDevice Composition { get; }

    /// <summary>Название видеокарты.</summary>
    public string AdapterName { get; }

    /// <summary>Видеодрайвер перезапущен или обновлён: все ресурсы нужно создать заново.</summary>
    public bool IsLost => Device.DeviceRemovedReason.Failure;

    /// <summary>Почему устройство потеряно: завис драйвер, обновлён, сбой внутри него.</summary>
    public string LossReason
    {
        get
        {
            var reason = Device.DeviceRemovedReason;
            return $"0x{reason.Code:X8} {reason.ApiCode}";
        }
    }

    /// <summary>Ждёт, пока видеокарта выполнит всё отправленное. Поток при этом спит.</summary>
    /// <returns>false, если видеокарта не ответила.</returns>
    internal bool WaitForCompletion()
    {
        _signals.Signal(_fence, ++_fenceValue);
        _fence.SetEventOnCompletion(_fenceValue, _finished);
        Context.Flush();
        return _finished.WaitOne(1000);
    }

    /// <summary>Читает шейдер, скомпилированный при сборке.</summary>
    internal static byte[] LoadShader(string entry)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(entry + ".cso")
            ?? throw new InvalidOperationException($"В сборке нет шейдера {entry}");
        var bytecode = new byte[stream.Length];
        stream.ReadExactly(bytecode);
        return bytecode;
    }

    public void Dispose()
    {
        Composition.Dispose();
        Direct2D.Dispose();
        Dxgi.Dispose();
        _fence.Dispose();
        _signals.Dispose();
        _finished.Dispose();
        Context.Dispose();
        Device.Dispose();
    }
}
