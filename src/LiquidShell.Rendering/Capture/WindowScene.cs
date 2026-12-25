using System.Diagnostics;
using System.Numerics;
using LiquidShell.Native;
using LiquidShell.Native.Windows;
using LiquidShell.Rendering.Composition;
using LiquidShell.Rendering.Glass;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.Mathematics;

namespace LiquidShell.Rendering.Capture;

/// <summary>
/// Живой фон под панелями: рабочий стол и окна, снятые по отдельности и сложенные
/// в том же порядке, что на экране. Самих панелей в нём нет, поэтому их не нужно прятать
/// от записи экрана: программы записи отказываются работать, пока на экране есть скрытое окно.
/// </summary>
public sealed class WindowScene : IDisposable
{
    private const int MaxWindows = 12;
    private static readonly TimeSpan CheckPeriod = TimeSpan.FromMilliseconds(250); // на случай пропущенного события
    private static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(200);

    private readonly GraphicsDevice _graphics;
    private readonly NativeRect _screen;
    private readonly AutoResetEvent _frameArrived;
    private readonly Predicate<nint> _skip;
    private readonly Func<Backdrop> _wallpaper;
    private readonly TimeSpan? _interval;
    private readonly WindowStack _stack = new();
    private readonly RenderTexture _scene;
    private readonly ID3D11VertexShader _fullscreen;
    private readonly ID3D11PixelShader _layer;
    private readonly ID3D11SamplerState _sampler;
    private readonly ID3D11RasterizerState _clipped;
    private readonly ID3D11BlendState _blend;
    private readonly ID3D11Buffer _constants;
    private readonly Dictionary<nint, Layer> _layers = [];
    private readonly HashSet<nint> _refused = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<NativeRect> _touched = [];
    private List<StackedWindow> _order = [];
    private NativeRect[] _areas = [];
    private TimeSpan _checked = TimeSpan.MinValue;
    private bool _outdated = true;
    private bool _isDesktopRefused;

    /// <param name="frameArrived">Событие, которое включается с приходом кадра.</param>
    /// <param name="skip">Окна, которых в фоне быть не должно: сами панели.</param>
    /// <param name="wallpaper">Замена рабочему столу, если Windows не даёт его снять.</param>
    /// <param name="interval">Обновлять окна не чаще; null — с частотой монитора.</param>
    public WindowScene(
        GraphicsDevice graphics, NativeRect screen, AutoResetEvent frameArrived, Predicate<nint> skip, Func<Backdrop> wallpaper, TimeSpan? interval = null)
    {
        (_graphics, _screen, _frameArrived, _skip, _wallpaper, _interval) = (graphics, screen, frameArrived, skip, wallpaper, interval);
        var device = graphics.Device;
        _scene = new RenderTexture(device, (uint)screen.Width, (uint)screen.Height);
        _fullscreen = device.CreateVertexShader(GraphicsDevice.LoadShader("FullscreenVS"));
        _layer = device.CreatePixelShader(GraphicsDevice.LoadShader("LayerPS"));
        _sampler = device.CreateSamplerState(new SamplerDescription(
            Filter.MinMagMipLinear, TextureAddressMode.Clamp, TextureAddressMode.Clamp, TextureAddressMode.Clamp));
        _clipped = device.CreateRasterizerState(new RasterizerDescription(CullMode.None, FillMode.Solid) { ScissorEnable = true });
        _constants = device.CreateBuffer(new BufferDescription(16, BindFlags.ConstantBuffer));
        _blend = device.CreateBlendState(new BlendDescription(Blend.One, Blend.InverseSourceAlpha));
    }

    /// <summary>Готов только в областях, переданных в <see cref="Update"/>.</summary>
    public Backdrop Backdrop => new(_scene.View, _scene.Width, _scene.Height, _screen.Left, _screen.Top);

    /// <summary>Сколько окон снимается сейчас, вместе с рабочим столом.</summary>
    public int WindowCount => _layers.Count;

    /// <summary>Мог ли последний вызов <see cref="Update"/> изменить область рабочего стола.</summary>
    public bool WasTouched(NativeRect area) => _touched.Exists(touched => WindowStack.Intersects(touched, area));

    /// <summary>Забирает новые кадры и собирает фон заново там, где он изменился.</summary>
    /// <param name="areas">Нужные области рабочего стола.</param>
    public void Update(IReadOnlyList<NativeRect> areas)
    {
        _touched.Clear();
        var isNewPlace = !_areas.AsSpan().SequenceEqual([.. areas.Select(OnScreen)]);
        if (isNewPlace)
        {
            _areas = [.. areas.Select(OnScreen)];
            _outdated = true; // здесь ещё ничего не собрано, даже если окна прежние
        }

        if (isNewPlace || _stack.IsChanged || _clock.Elapsed - _checked > CheckPeriod)
        {
            _stack.IsChanged = false;
            _checked = _clock.Elapsed;
            Arrange();
        }

        foreach (var layer in _layers.Values)
        {
            if (layer.Capture.Update())
            {
                layer.Capture.CollectChanges(_touched);
            }
        }

        // Пока новое окно не прислало первый кадр, остаётся прежняя картина: иначе фон мигнёт
        var isWaiting = _layers.Values.Any(layer => layer.Capture.Texture is null && !IsLate(layer));
        if (_outdated && (isNewPlace || !isWaiting))
        {
            _outdated = isWaiting;
            _touched.AddRange(_areas);
        }
        else if (_outdated)
        {
            _touched.Clear(); // соберём всё сразу, когда кадр придёт
            return;
        }

        foreach (var area in _areas)
        {
            if (WasTouched(area))
            {
                Compose(area);
            }
        }
    }

    private void Arrange()
    {
        var order = WindowStack.Read(_areas, window => _refused.Contains(window) || _skip(window));
        if (order.Count > MaxWindows)
        {
            order.RemoveRange(MaxWindows - 1, order.Count - MaxWindows); // рабочий стол внизу нужен всегда
        }

        if (order.SequenceEqual(_order))
        {
            return;
        }

        _outdated = true;
        foreach (var gone in _layers.Keys.Where(window => !order.Exists(item => item.Handle == window)).ToList())
        {
            _layers.Remove(gone, out var layer);
            layer!.Capture.Dispose();
        }

        foreach (var (window, frame, _) in order)
        {
            if (_layers.TryGetValue(window, out var known))
            {
                known.Capture.Bounds = frame;
            }
            else if (LiveCapture.OfWindow(_graphics, window, frame, _frameArrived, _interval) is { } capture)
            {
                _layers[window] = new Layer(capture, _clock.Elapsed);
            }
            else
            {
                _refused.Add(window);
                _isDesktopRefused |= WindowInspector.IsDesktop(window);
            }
        }

        order.RemoveAll(item => !_layers.ContainsKey(item.Handle));
        _order = order;
    }

    private bool IsLate(Layer layer) => layer.Capture.Texture is null && _clock.Elapsed - layer.Added >= Patience;

    private void Compose(NativeRect area)
    {
        var context = _graphics.Context;
        context.IASetInputLayout(null);
        context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        context.VSSetShader(_fullscreen);
        context.PSSetShader(_layer);
        context.PSSetSampler(0, _sampler);
        context.RSSetState(_clipped);
        context.RSSetScissorRect(
            area.Left - _screen.Left, area.Top - _screen.Top, area.Width, area.Height);
        context.OMSetBlendState(_blend);
        context.OMSetRenderTargets(_scene.Target);

        // Рабочего стола в списке нет и тогда, когда его целиком закрывает окно
        if (_isDesktopRefused || _order.Exists(item => WindowInspector.IsDesktop(item.Handle) && IsLate(_layers[item.Handle])))
        {
            Draw(_wallpaper().View, _screen, 1f);
        }

        for (var i = _order.Count - 1; i >= 0; i--)
        {
            var (window, frame, opacity) = _order[i];
            if (_layers[window].Capture.Texture is { } texture && WindowStack.Intersects(frame, area))
            {
                Draw(texture.View, frame, opacity);
            }
        }

        context.PSSetShaderResource(0, null!);
        context.UnsetRenderTargets();
        context.OMSetBlendState(null);
        context.RSSetState(null);
    }

    private void Draw(ID3D11ShaderResourceView source, in NativeRect place, float opacity)
    {
        var context = _graphics.Context;
        context.UpdateSubresource(new Vector4(opacity, 0f, 0f, 0f), _constants);
        context.PSSetConstantBuffer(1, _constants);
        context.RSSetViewport(place.Left - _screen.Left, place.Top - _screen.Top, place.Width, place.Height);
        context.PSSetShaderResource(0, source);
        context.Draw(3, 0);
    }

    private NativeRect OnScreen(NativeRect area) => new()
    {
        Left = Math.Clamp(area.Left, _screen.Left, _screen.Right),
        Top = Math.Clamp(area.Top, _screen.Top, _screen.Bottom),
        Right = Math.Clamp(area.Right, _screen.Left, _screen.Right),
        Bottom = Math.Clamp(area.Bottom, _screen.Top, _screen.Bottom),
    };

    public void Dispose()
    {
        _stack.Dispose();
        foreach (var layer in _layers.Values)
        {
            layer.Capture.Dispose();
        }

        _constants.Dispose();
        _blend.Dispose();
        _clipped.Dispose();
        _sampler.Dispose();
        _layer.Dispose();
        _fullscreen.Dispose();
        _scene.Dispose();
    }

    private sealed record Layer(LiveCapture Capture, TimeSpan Added);
}