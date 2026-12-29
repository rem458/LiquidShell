using LiquidShell.Rendering.Composition;
using Vortice.Direct3D11;

namespace LiquidShell.Rendering.Capture;

/// <summary>Копирует текстуру из видеопамяти.</summary>
public static class TexturePixels
{
    public static unsafe byte[] Read(GraphicsDevice graphics, ID3D11Texture2D texture)
    {
        var description = texture.Description;
        description.BindFlags = BindFlags.None;
        description.MiscFlags = ResourceOptionFlags.None;
        description.Usage = ResourceUsage.Staging;
        description.CPUAccessFlags = CpuAccessFlags.Read;
        using var staging = graphics.Device.CreateTexture2D(description);
        graphics.Context.CopyResource(staging, texture);

        var rowBytes = (int)description.Width * 4;
        var result = new byte[rowBytes * (int)description.Height];
        var mapped = graphics.Context.Map(staging, 0, MapMode.Read);
        for (var y = 0; y < (int)description.Height; y++)
        {
            new ReadOnlySpan<byte>((byte*)mapped.DataPointer + (y * (long)mapped.RowPitch), rowBytes)
                .CopyTo(result.AsSpan(y * rowBytes));
        }

        graphics.Context.Unmap(staging, 0);
        return result;
    }
}
