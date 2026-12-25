using LiquidShell.Native;
using LiquidShell.Rendering.Composition;
using LiquidShell.Rendering.Glass;

namespace LiquidShell.Rendering.Capture;

/// <summary>
/// Неподвижный фон вместо живого, обычно обои.
/// </summary>
public sealed class StillBackdrop : IDisposable
{
    private readonly RenderTexture _texture;
    private readonly NativeRect _screen;

    /// <param name="pixels">BGRA сверху вниз, размер совпадает с монитором.</param>
    public StillBackdrop(GraphicsDevice graphics, byte[] pixels, NativeRect screen)
    {
        _screen = screen;
        _texture = new RenderTexture(graphics.Device, (uint)screen.Width, (uint)screen.Height);
        graphics.Context.UpdateSubresource(pixels, _texture.Texture, 0, (uint)screen.Width * 4);
    }

    public Backdrop Backdrop => new(_texture.View, _texture.Width, _texture.Height, _screen.Left, _screen.Top);

    public void Dispose() => _texture.Dispose();
}
