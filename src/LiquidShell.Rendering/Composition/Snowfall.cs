using System.Numerics;
using Vortice.Direct2D1;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace LiquidShell.Rendering.Composition;

/// <summary>
/// Снег на весь экран. Хлопья рисуются один раз на трёх бесшовных плитках, а движет их сама Windows:
/// программа после запуска не тратит на снег ни процессор, ни кадры.
/// </summary>
public sealed class Snowfall : IDisposable
{
    /// <summary>Дальний слой мельче, бледнее и медленнее ближнего.</summary>
    private static readonly Layer[] Layers =
    [
        new(Tile: 620, Flakes: 52, Smallest: 1.3f, Largest: 2.3f, Opacity: 0.7f, Speed: 24f, Sway: 9f, SwayTime: 11f),
        new(Tile: 860, Flakes: 44, Smallest: 2.4f, Largest: 4f, Opacity: 0.85f, Speed: 41f, Sway: 17f, SwayTime: 9f),
        new(Tile: 1130, Flakes: 27, Smallest: 4.2f, Largest: 7f, Opacity: 0.95f, Speed: 63f, Sway: 28f, SwayTime: 7.5f),
    ];

    private readonly GraphicsDevice _graphics;
    private readonly List<IDisposable> _parts = [];

    /// <param name="scale">Физических пикселей в логическом.</param>
    public Snowfall(GraphicsDevice graphics, nint window, int width, int height, float scale)
    {
        _graphics = graphics;
        var device = graphics.Composition;
        device.CreateTargetForHwnd(window, true, out var target).CheckError();
        _parts.Add(target);
        var root = Keep(device.CreateVisual());
        for (var i = 0; i < Layers.Length; i++)
        {
            Add(root, Layers[i], new Random(20 + i), width, height, scale);
        }

        target.SetRoot(root).CheckError();
        device.Commit().CheckError();
    }

    private sealed record Layer(int Tile, int Flakes, float Smallest, float Largest, float Opacity, float Speed, float Sway, float SwayTime);

    private T Keep<T>(T part)
        where T : IDisposable
    {
        _parts.Add(part);
        return part;
    }

    private void Add(IDCompositionVisual root, Layer layer, Random random, int width, int height, float scale)
    {
        var device = _graphics.Composition;
        var side = (int)MathF.Round(layer.Tile * scale);
        device.CreateSurface((uint)side, (uint)side, Format.B8G8R8A8_UNorm, Vortice.DXGI.AlphaMode.Premultiplied, out var surface).CheckError();
        Keep(surface);
        Paint(surface, layer, random, side, scale);

        var group = Keep(device.CreateVisual());
        device.CreateAnimation(out var fall).CheckError();
        Keep(fall);
        var time = layer.Tile / layer.Speed;
        fall.AddCubic(0, 0f, side / time, 0f, 0f).CheckError();
        fall.AddRepeat(time, time).CheckError();
        group.SetOffsetY(fall).CheckError();
        device.CreateAnimation(out var sway).CheckError();
        Keep(sway);
        sway.AddSinusoidal(0, 0f, layer.Sway * scale, 1f / layer.SwayTime, 0f).CheckError();
        group.SetOffsetX(sway).CheckError();

        // Лишний ряд сверху и по столбцу с боков: из них хлопья приходят, когда плитка сдвигается
        for (var y = -1; y * side < height; y++)
        {
            for (var x = -1; (x - 1) * side < width; x++)
            {
                var tile = Keep(device.CreateVisual());
                tile.SetOffsetX((float)(x * side)).CheckError();
                tile.SetOffsetY((float)(y * side)).CheckError();
                tile.SetContent(surface).CheckError();
                group.AddVisual(tile, false, null).CheckError();
            }
        }

        root.AddVisual(group, false, null).CheckError();
    }

    private void Paint(IDCompositionSurface surface, Layer layer, Random random, int side, float scale)
    {
        using var context = _graphics.Direct2D.CreateDeviceContext(DeviceContextOptions.None);
        using var buffer = surface.BeginDraw<IDXGISurface>(null, out var offset);

        using (var bitmap = context.CreateBitmapFromDxgiSurface(buffer, new BitmapProperties1(
            new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied), 96, 96,
            BitmapOptions.Target | BitmapOptions.CannotDraw)))
        {
            context.Target = bitmap;
            context.BeginDraw();
            var origin = Matrix3x2.CreateTranslation(offset.X, offset.Y);
            context.Transform = origin;
            context.PushAxisAlignedClip(new Rect(0, 0, side, side), AntialiasMode.Aliased);
            context.Clear(new Color4(0f, 0f, 0f, 0f));
            // Слабая тень по краю: без неё белое хлопье пропадает на светлых обоях
            using var stops = context.CreateGradientStopCollection(
            [
                new GradientStop(0f, new Color4(1f, 1f, 1f, layer.Opacity)), new GradientStop(0.5f, new Color4(1f, 1f, 1f, layer.Opacity * 0.85f)),
                new GradientStop(0.68f, new Color4(0.35f, 0.42f, 0.55f, layer.Opacity * 0.2f)), new GradientStop(1f, new Color4(0.35f, 0.42f, 0.55f, 0f)),
            ]);
            for (var i = 0; i < layer.Flakes; i++)
            {
                var radius = float.Lerp(layer.Smallest, layer.Largest, random.NextSingle()) * scale;
                var place = new Vector2(random.NextSingle(), random.NextSingle()) * side;
                foreach (var y in (int[])[-side, 0, side])
                {
                    foreach (var x in (int[])[-side, 0, side])
                    {
                        // Хлопье на краю плитки продолжается с другой её стороны
                        var center = place + new Vector2(x, y);
                        if (center.X < -radius || center.Y < -radius || center.X > side + radius || center.Y > side + radius)
                        {
                            continue;
                        }

                        using var brush = context.CreateRadialGradientBrush(
                            new RadialGradientBrushProperties(center, Vector2.Zero, radius, radius), stops);
                        context.FillEllipse(new Ellipse(center, radius, radius), brush);
                    }
                }
            }

            context.PopAxisAlignedClip();
            context.EndDraw().CheckError();
            context.Target = null;
        }

        surface.EndDraw().CheckError();
    }

    public void Dispose()
    {
        for (var i = _parts.Count - 1; i >= 0; i--)
        {
            _parts[i].Dispose();
        }

        _parts.Clear();
        if (!_graphics.IsLost)
        {
            _graphics.Composition.Commit();
        }
    }
}
