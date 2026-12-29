using LiquidShell.Rendering.Composition;
using Vortice.Direct3D11;

namespace LiquidShell.Rendering.Capture;

/// <summary>Картинка окна в видеопамяти. Остаётся и после того, как само окно закрылось.</summary>
public sealed class WindowPicture : IDisposable
{
    private readonly RenderTexture _texture;

    internal WindowPicture(RenderTexture texture) => _texture = texture;

    internal ID3D11ShaderResourceView View => _texture.View;

    /// <summary>Копирует точки в обычную память: BGRA с умноженной прозрачностью. Занимает несколько миллисекунд.</summary>
    public (int Width, int Height, byte[] Data) Read(GraphicsDevice graphics) =>
        ((int)_texture.Width, (int)_texture.Height, TexturePixels.Read(graphics, _texture.Texture));

    public void Dispose() => _texture.Dispose();
}