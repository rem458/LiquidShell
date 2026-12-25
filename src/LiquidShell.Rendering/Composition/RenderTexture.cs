using Vortice.Direct3D11;
using Vortice.DXGI;

namespace LiquidShell.Rendering.Composition;

/// <summary>Текстура, в которую можно рисовать и из которой можно читать.</summary>
internal sealed class RenderTexture : IDisposable
{
    public RenderTexture(ID3D11Device device, uint width, uint height)
    {
        Width = width;
        Height = height;
        Texture = device.CreateTexture2D(new Texture2DDescription(
            Format.B8G8R8A8_UNorm, width, height, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource));
        Target = device.CreateRenderTargetView(Texture);
        View = device.CreateShaderResourceView(Texture);
    }

    public uint Width { get; }

    public uint Height { get; }

    public ID3D11Texture2D Texture { get; }

    public ID3D11RenderTargetView Target { get; }

    public ID3D11ShaderResourceView View { get; }

    /// <summary>Пересоздаёт текстуру, только если изменился размер.</summary>
    public static void Ensure(ref RenderTexture? texture, ID3D11Device device, uint width, uint height)
    {
        if (texture is not null && texture.Width == width && texture.Height == height)
        {
            return;
        }

        texture?.Dispose();
        texture = null;
        texture = new RenderTexture(device, width, height);
    }

    public void Dispose()
    {
        View.Dispose();
        Target.Dispose();
        Texture.Dispose();
    }
}
