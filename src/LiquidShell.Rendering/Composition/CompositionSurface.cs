using System.Numerics;
using Vortice.DCommon;
using Vortice.Direct2D1;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;

namespace LiquidShell.Rendering.Composition;

/// <summary>Полупрозрачная поверхность окна: сюда рисуются и стекло, и текст.</summary>
public sealed class CompositionSurface : IDisposable
{
    private readonly GraphicsDevice _graphics;
    private readonly IDCompositionTarget? _target;
    private readonly IDCompositionVisual? _visual;
    private readonly IDCompositionEffectGroup? _effect;
    private readonly IDXGISwapChain1? _swapChain;
    private ID3D11Texture2D? _offscreen;
    private (float Opacity, float Scale, float Shift) _pose = (1f, 1f, 0f);
    private ID2D1Bitmap1? _canvasBitmap;

    /// <param name="window">Окно для вывода; 0 — рисовать только в память.</param>
    public CompositionSurface(GraphicsDevice graphics, nint window, uint width, uint height)
    {
        _graphics = graphics;
        Width = width;
        Height = height;
        if (window == 0)
        {
            Canvas = graphics.Direct2D.CreateDeviceContext(DeviceContextOptions.None);
            CreateTargets();
            return;
        }

        using (var adapter = graphics.Dxgi.GetAdapter())
        using (var factory = adapter.GetParent<IDXGIFactory2>())
        {
            _swapChain = factory.CreateSwapChainForComposition(graphics.Device, new SwapChainDescription1(
                width, height, Format.B8G8R8A8_UNorm,
                bufferUsage: Usage.RenderTargetOutput,
                bufferCount: 2,
                scaling: Scaling.Stretch,
                swapEffect: SwapEffect.FlipSequential,
                alphaMode: Vortice.DXGI.AlphaMode.Premultiplied));
        }

        Canvas = graphics.Direct2D.CreateDeviceContext(DeviceContextOptions.None);
        CreateTargets();

        graphics.Composition.CreateTargetForHwnd(window, true, out _target).CheckError();
        _visual = graphics.Composition.CreateVisual();
        _visual.SetContent(_swapChain).CheckError();
        _effect = graphics.Composition.CreateEffectGroup();
        _effect.SetOpacity(1f).CheckError();
        _visual.SetEffect(_effect).CheckError();
        _target.SetRoot(_visual).CheckError();
        graphics.Composition.Commit().CheckError();
    }

    public uint Width { get; private set; }

    public uint Height { get; private set; }

    /// <summary>Цель для шейдеров.</summary>
    public ID3D11RenderTargetView Target { get; private set; } = null!;

    /// <summary>Текстура с изображением, если окна нет.</summary>
    public ID3D11Texture2D? Offscreen => _offscreen;

    /// <summary>Холст Direct2D поверх той же поверхности.</summary>
    public ID2D1DeviceContext Canvas { get; }

    public void Resize(uint width, uint height)
    {
        if (width == Width && height == Height)
        {
            return;
        }

        ReleaseTargets();
        _swapChain?.ResizeBuffers(2, width, height, Format.B8G8R8A8_UNorm, SwapChainFlags.None).CheckError();
        Width = width;
        Height = height;
        CreateTargets();
    }

    /// <summary>Отправляет кадр на экран не дожидаясь: частоту задаёт цикл отрисовки.</summary>
    public void Present() => _swapChain?.Present(0, PresentFlags.None).CheckError();

    /// <summary>
    /// То же, но никогда не ждёт: если Windows ещё не забрала прошлые кадры, этот пропускается.
    /// </summary>
    /// <returns>false, если кадр не принят.</returns>
    public bool TryPresent()
    {
        if (_swapChain is null)
        {
            return true;
        }

        var result = _swapChain.Present(0, PresentFlags.DoNotWait);
        if (result == Vortice.DXGI.ResultCode.WasStillDrawing)
        {
            return false;
        }

        result.CheckError();
        return true;
    }

    /// <summary>Прозрачность, масштаб и сдвиг всей панели. Меняются без перерисовки.</summary>
    /// <param name="origin">Точка, относительно которой меняется масштаб, px.</param>
    /// <param name="shift">Сдвиг по вертикали, px. Всё, что вышло за окно, не видно.</param>
    public void SetPose(float opacity, float scale, Vector2 origin, float shift = 0f)
    {
        if (_visual is null || _pose == (opacity, scale, shift))
        {
            return;
        }

        _pose = (opacity, scale, shift);
        _effect!.SetOpacity(opacity).CheckError();
        _visual.SetTransform(Matrix3x2.CreateScale(scale, origin) * Matrix3x2.CreateTranslation(0f, shift)).CheckError();
        _graphics.Composition.Commit().CheckError();
    }

    private void CreateTargets()
    {
        if (_swapChain is null)
        {
            _offscreen = _graphics.Device.CreateTexture2D(new Texture2DDescription(
                Format.B8G8R8A8_UNorm, Width, Height, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource));
        }

        using var buffer = _swapChain?.GetBuffer<ID3D11Texture2D>(0) ?? _offscreen!.QueryInterface<ID3D11Texture2D>();
        Target = _graphics.Device.CreateRenderTargetView(buffer);

        using var surface = buffer.QueryInterface<IDXGISurface>();
        _canvasBitmap = Canvas.CreateBitmapFromDxgiSurface(surface, new BitmapProperties1(
            new PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied),
            96, 96, BitmapOptions.Target | BitmapOptions.CannotDraw));
        Canvas.Target = _canvasBitmap;

        // ClearType на прозрачной поверхности даёт цветную кайму
        Canvas.TextAntialiasMode = Vortice.Direct2D1.TextAntialiasMode.Grayscale;
        Canvas.Transform = Matrix3x2.Identity;
    }

    private void ReleaseTargets()
    {
        Canvas.Target = null;
        _canvasBitmap?.Dispose();
        _canvasBitmap = null;
        _graphics.Context.OMSetRenderTargets((ID3D11RenderTargetView?)null!);
        Target.Dispose();
        _offscreen?.Dispose();
        _offscreen = null;
        _graphics.Context.Flush();
    }

    public void Dispose()
    {
        ReleaseTargets();
        Canvas.Dispose();
        _effect?.Dispose();
        _visual?.Dispose();
        _target?.Dispose();
        _swapChain?.Dispose();
        if (!_graphics.IsLost)
        {
            _graphics.Composition.Commit();
        }
    }
}
