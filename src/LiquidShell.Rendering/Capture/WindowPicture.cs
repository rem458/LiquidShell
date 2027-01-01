using LiquidShell.Rendering.Composition;
using Vortice.Direct3D11;

namespace LiquidShell.Rendering.Capture;

/// <summary>Картинка окна в видеопамяти. Остаётся и после того, как само окно закрылось.</summary>
public sealed class WindowPicture : IDisposable
{
    private readonly RenderTexture _texture;

    internal WindowPicture(RenderTexture texture) => _texture = texture;

    /// <param name="pixels">BGRA с умноженной прозрачностью, сверху вниз.</param>
    public static WindowPicture FromPixels(GraphicsDevice graphics, int width, int height, byte[] pixels)
    {
        var texture = new RenderTexture(graphics.Device, (uint)width, (uint)height);
        graphics.Context.UpdateSubresource(pixels, texture.Texture, 0, (uint)width * 4);
        return new WindowPicture(texture);
    }

    internal ID3D11ShaderResourceView View => _texture.View;

    /// <summary>Копирует точки в обычную память: BGRA с умноженной прозрачностью. Занимает несколько миллисекунд.</summary>
    public (int Width, int Height, byte[] Data) Read(GraphicsDevice graphics) =>
        ((int)_texture.Width, (int)_texture.Height, TexturePixels.Read(graphics, _texture.Texture));

    public void Dispose() => _texture.Dispose();
}