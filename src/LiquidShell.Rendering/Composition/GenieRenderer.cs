using System.Numerics;
using LiquidShell.Core.Animation;
using LiquidShell.Rendering.Capture;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.Mathematics;

namespace LiquidShell.Rendering.Composition;

/// <summary>Рисует окно, изогнутое по <see cref="Genie"/>. Координаты — пиксели поверхности.</summary>
public sealed class GenieRenderer : IDisposable
{
    private readonly GraphicsDevice _graphics;
    private readonly ID3D11VertexShader _fullscreen;
    private readonly ID3D11PixelShader _genie;
    private readonly ID3D11SamplerState _sampler;
    private readonly ID3D11Buffer _constants;

    public GenieRenderer(GraphicsDevice graphics)
    {
        _graphics = graphics;
        _fullscreen = graphics.Device.CreateVertexShader(GraphicsDevice.LoadShader("FullscreenVS"));
        _genie = graphics.Device.CreatePixelShader(GraphicsDevice.LoadShader("GeniePS"));
        _sampler = graphics.Device.CreateSamplerState(new SamplerDescription(
            Filter.MinMagMipLinear, TextureAddressMode.Clamp, TextureAddressMode.Clamp, TextureAddressMode.Clamp));
        _constants = graphics.Device.CreateBuffer(new BufferDescription(80, BindFlags.ConstantBuffer));
    }

    /// <param name="frame">Окно в покое: левый, верхний, правый, нижний край.</param>
    /// <param name="spot">Значок: начало и конец вдоль края экрана и расстояние поперёк.</param>
    /// <param name="side">Где значок: 0 — снизу, 1 — справа, 2 — слева.</param>
    /// <param name="progress">0 — окно на месте, 1 — целиком в значке.</param>
    public void Draw(CompositionSurface surface, WindowPicture picture, Vector4 frame, Vector3 spot, double progress, int side = 0)
    {
        if (side == 1)
        {
            frame = new Vector4(frame.Y, frame.X, frame.W, frame.Z);
        }
        else if (side == 2)
        {
            (frame, spot.Z) = (new Vector4(frame.Y, -frame.Z, frame.W, -frame.X), -spot.Z);
        }

        var shape = Genie.At(progress);
        var (sink, slide) = Genie.Timing(progress);
        var context = _graphics.Context;
        context.UpdateSubresource(
            new Constants(frame, new Vector4(spot, side), new Vector4((float)progress, shape.Squeeze, shape.Neck, shape.Opacity), sink, slide), _constants);
        context.ClearRenderTargetView(surface.Target, new Color4(0f, 0f, 0f, 0f));
        context.IASetInputLayout(null);
        context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        context.VSSetShader(_fullscreen);
        context.PSSetShader(_genie);
        context.PSSetSampler(0, _sampler);
        context.PSSetConstantBuffer(0, _constants);
        context.PSSetShaderResource(0, picture.View);
        context.OMSetBlendState(null);
        context.RSSetState(null);
        context.RSSetViewport(0, 0, surface.Width, surface.Height);
        context.OMSetRenderTargets(surface.Target);
        context.Draw(3, 0);
        context.PSSetShaderResource(0, null!);
        context.UnsetRenderTargets();
    }

    public void Dispose()
    {
        _constants.Dispose();
        _sampler.Dispose();
        _genie.Dispose();
        _fullscreen.Dispose();
    }

    private readonly record struct Constants(Vector4 Frame, Vector4 Spot, Vector4 Motion, Vector4 Sink, Vector4 Slide);
}