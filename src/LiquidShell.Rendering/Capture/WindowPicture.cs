using LiquidShell.Rendering.Composition;
using Vortice.Direct3D11;

namespace LiquidShell.Rendering.Capture;

/// <summary>Картинка окна в видеопамяти. Остаётся и после того, как само окно закрылось.</summary>
public sealed class WindowPicture : IDisposable
{
    private readonly RenderTexture _texture;

    internal WindowPicture(RenderTexture texture) => _texture = texture;

    internal ID3D11ShaderResourceView View => _texture.View;

    public void Dispose() => _texture.Dispose();
}