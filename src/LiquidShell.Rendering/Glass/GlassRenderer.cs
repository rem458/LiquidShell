using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Rendering.Composition;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.Mathematics;

namespace LiquidShell.Rendering.Glass;

/// <summary>Что и где рисовать.</summary>
/// <param name="Preset">Параметры стекла.</param>
/// <param name="WindowX">Левый край окна на рабочем столе, физические пиксели.</param>
/// <param name="WindowY">Верхний край окна на рабочем столе, физические пиксели.</param>
/// <param name="PanelWidth">Ширина панели, физические пиксели.</param>
/// <param name="PanelHeight">Высота панели, физические пиксели.</param>
/// <param name="Scale">Масштаб экрана: 1 при 100 %.</param>
/// <param name="Light">Направление света от центра панели, длина до 1.</param>
/// <param name="Overlay">Цвет темы (RGB) и его плотность от 0 до 1.</param>
/// <param name="OffsetY">Насколько центр панели ниже центра окна, физические пиксели.</param>
/// <param name="Ceiling">Предельная светлота панели от 0 до 1; 0 — без ограничения.</param>
/// <param name="Parts">Отдельные плитки вместо сплошной панели: места относительно её левого верхнего угла, физические пиксели.</param>
public readonly record struct GlassFrame(
    GlassPreset Preset, int WindowX, int WindowY, int PanelWidth, int PanelHeight, float Scale, Vector2 Light,
    Vector4 Overlay = default, float Ceiling = 0f, int OffsetY = 0, IReadOnlyList<Rect>? Parts = null);

/// <summary>Изображение, которое находится под стеклом.</summary>
/// <param name="View">Текстура.</param>
/// <param name="Width">Ширина текстуры.</param>
/// <param name="Height">Высота текстуры.</param>
/// <param name="Left">Левый край изображения на рабочем столе.</param>
/// <param name="Top">Верхний край изображения на рабочем столе.</param>
public readonly record struct Backdrop(ID3D11ShaderResourceView View, uint Width, uint Height, int Left, int Top);

/// <summary>
/// Рисует стеклянную панель: вырезает фон из захваченного кадра, размывает его
/// и применяет шейдер стекла.
/// </summary>
public sealed class GlassRenderer : IDisposable
{
    private readonly GraphicsDevice _graphics;
    private readonly ID3D11VertexShader _fullscreen;
    private readonly ID3D11PixelShader _crop;
    private readonly ID3D11PixelShader _changed;
    private readonly ID3D11Query _changedQuery;
    private readonly ID3D11PixelShader _downsample;
    private readonly ID3D11PixelShader _gaussian;
    private readonly ID3D11PixelShader _glass;
    private readonly ID3D11SamplerState _sampler;
    private readonly ID3D11BlendState _brightest;
    private readonly ID3D11Buffer _blurBuffer;
    private readonly ID3D11Buffer _glassBuffer;
    private readonly RenderTexture?[] _levels = new RenderTexture?[GlassGeometry.MaxDownsamples + 1];
    private readonly RenderTexture?[] _swap = new RenderTexture?[GlassGeometry.MaxDownsamples + 1];
    private RenderTexture? _scene;
    private RenderTexture? _previousScene;
    private RenderTexture? _comparison;
    private RenderTexture? _blurredScene;
    private (float Blur, float Scale) _planKey = (-1f, 0f);
    private BlurPlan _plan = GlassGeometry.PlanBlur(0f, 1f);

    public GlassRenderer(GraphicsDevice graphics)
    {
        _graphics = graphics;
        var device = graphics.Device;
        _fullscreen = device.CreateVertexShader(GraphicsDevice.LoadShader("FullscreenVS"));
        _crop = device.CreatePixelShader(GraphicsDevice.LoadShader("CropPS"));
        _changed = device.CreatePixelShader(GraphicsDevice.LoadShader("ChangedPS"));
        _changedQuery = device.CreateQuery(new QueryDescription(QueryType.OcclusionPredicate, QueryFlags.None));
        _downsample = device.CreatePixelShader(GraphicsDevice.LoadShader("DownsamplePS"));
        _gaussian = device.CreatePixelShader(GraphicsDevice.LoadShader("GaussianPS"));
        _glass = device.CreatePixelShader(GraphicsDevice.LoadShader("GlassPS"));
        _sampler = device.CreateSamplerState(new SamplerDescription(
            Filter.MinMagMipLinear, TextureAddressMode.Clamp, TextureAddressMode.Clamp, TextureAddressMode.Clamp));

        // Соседние плитки не складывают тени и не затемняют друг друга: в каждой точке остаётся большее значение
        var blend = new BlendDescription(Blend.One, Blend.One);
        blend.RenderTarget[0].BlendOperation = BlendOperation.Max;
        blend.RenderTarget[0].BlendOperationAlpha = BlendOperation.Max;
        _brightest = device.CreateBlendState(blend);
        _blurBuffer = CreateBuffer<BlurConstants>(device);
        _glassBuffer = CreateBuffer<GlassConstants>(device);
    }

    /// <summary>
    /// Область рабочего стола, от которой зависит вид панели: сама панель и запас вокруг,
    /// чтобы размытие у края учитывало соседние пиксели.
    /// </summary>
    public NativeRect SceneArea(in GlassFrame frame, uint width, uint height)
    {
        if (_planKey != (frame.Preset.Blur, frame.Scale))
        {
            _planKey = (frame.Preset.Blur, frame.Scale);
            _plan = GlassGeometry.PlanBlur(frame.Preset.Blur, frame.Scale);
        }

        // Размер кратен наибольшему уменьшению: иначе размытый фон сдвигается
        const int multiple = 1 << GlassGeometry.MaxDownsamples;
        var margin = (int)MathF.Ceiling(_plan.Sigma * 2f) + (int)MathF.Ceiling(8f * frame.Scale);
        var sceneWidth = RoundUp(frame.PanelWidth + (2 * margin), multiple);
        var sceneHeight = RoundUp(frame.PanelHeight + (2 * margin), multiple);
        var left = frame.WindowX + (((int)width - sceneWidth) / 2);
        var top = frame.WindowY + (((int)height - sceneHeight) / 2) + frame.OffsetY;
        return new NativeRect { Left = left, Top = top, Right = left + sceneWidth, Bottom = top + sceneHeight };
    }

    /// <summary>Рисует панель по центру цели. Прежнее содержимое стирается.</summary>
    /// <param name="force">
    /// Рисовать в любом случае. Если false, а фон под панелью прежний, цель не меняется.
    /// Без этой проверки панель перерисовывала бы саму себя: вывод на экран сам
    /// порождает новый кадр захвата.
    /// </param>
    /// <returns>true, если панель нарисована и её нужно вывести на экран.</returns>
    public bool Render(
        ID3D11RenderTargetView target, uint width, uint height, in Backdrop backdrop, in GlassFrame frame, bool force)
    {
        var context = _graphics.Context;

        var area = SceneArea(frame, width, height);

        context.IASetInputLayout(null);
        context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        context.VSSetShader(_fullscreen);
        context.PSSetSampler(0, _sampler);

        var scene = CropScene(
            backdrop, area.Left - backdrop.Left, area.Top - backdrop.Top, (uint)area.Width, (uint)area.Height);
        if (!force && !HasSceneChanged())
        {
            return false;
        }

        context.ClearRenderTargetView(target, new Color4(0f, 0f, 0f, 0f));
        var blurred = _plan.IsEmpty ? scene : BlurScene(scene);

        var preset = frame.Preset;
        var center = new Vector2(width / 2f, (height / 2f) + frame.OffsetY);
        var constants = new GlassConstants
        {
            SceneSize = new Vector2(area.Width, area.Height),
            SceneOffset = new Vector2(frame.WindowX - area.Left, frame.WindowY - area.Top),
            BevelDepth = preset.BevelDepth * frame.Scale,
            Scale = frame.Scale,
            Refraction = preset.Refraction,
            Chroma = preset.ChromaticAberration,
            EdgeHighlight = preset.EdgeHighlight,
            Specular = preset.Specular,
            Fresnel = preset.Fresnel,
            Distortion = preset.Distortion,
            Opacity = preset.Opacity,
            Saturation = preset.Saturation,
            Tint = preset.Tint,
            Brightness = preset.Brightness,
            ShadowOpacity = preset.ShadowOpacity,
            ShadowSpread = preset.ShadowSpread * frame.Scale,
            ShadowOffsetY = preset.ShadowOffsetY * frame.Scale,
            Dome = (float)preset.Bevel,
            LightDirection = frame.Light,
            Overlay = frame.Overlay,
            Ceiling = frame.Ceiling,
        };
        context.PSSetConstantBuffer(0, _glassBuffer);
        context.PSSetShader(_glass);
        context.PSSetShaderResource(1, blurred.View);
        if (frame.Parts is null)
        {
            SetPanel(new Vector2(frame.PanelWidth, frame.PanelHeight), center, frame);
            Draw(scene.View, target, width, height);
        }
        else
        {
            var corner = center - (new Vector2(frame.PanelWidth, frame.PanelHeight) / 2f);
            var padding = MathF.Ceiling(GlassGeometry.ShadowPadding(preset) * frame.Scale);
            context.OMSetBlendState(_brightest);
            foreach (var part in frame.Parts)
            {
                SetPanel(new Vector2(part.Width, part.Height), corner + new Vector2(part.X + (part.Width / 2f), part.Y + (part.Height / 2f)), frame);

                // Плитка рисуется только на своём месте вместе с тенью, а не на всей панели
                var (left, top) = (MathF.Max(0f, MathF.Floor(corner.X + part.X - padding)), MathF.Max(0f, MathF.Floor(corner.Y + part.Y - padding)));
                var right = MathF.Min(width, MathF.Ceiling(corner.X + part.X + part.Width + padding));
                var bottom = MathF.Min(height, MathF.Ceiling(corner.Y + part.Y + part.Height + padding));
                if (right > left && bottom > top)
                {
                    Draw(scene.View, target, right - left, bottom - top, left, top);
                }
            }

            context.OMSetBlendState(null);
        }

        context.PSSetShaderResource(1, null!);
        return true;

        void SetPanel(Vector2 size, Vector2 middle, in GlassFrame frame)
        {
            var (radius, exponent) = GlassGeometry.Corner(
                frame.Preset.CornerRadius * frame.Scale, Math.Min(size.X, size.Y) / 2f, frame.Preset.CornerSmoothing);
            constants.PanelSize = size;
            constants.PanelCenter = middle;
            constants.CornerRadius = radius;
            constants.CornerExponent = exponent;
            context.UpdateSubresource(constants, _glassBuffer);
        }
    }

    /// <summary>Сравнивает вырезанный фон с прошлым на видеокарте.</summary>
    private bool HasSceneChanged()
    {
        if (_previousScene is null || _previousScene.Width != _scene!.Width || _previousScene.Height != _scene.Height)
        {
            return true;
        }

        var context = _graphics.Context;
        RenderTexture.Ensure(ref _comparison, _graphics.Device, _scene.Width, _scene.Height);
        context.PSSetShader(_changed);
        context.PSSetShaderResource(1, _previousScene.View);
        context.Begin(_changedQuery);
        Draw(_scene.View, _comparison!.Target, _scene.Width, _scene.Height);
        context.End(_changedQuery);
        context.PSSetShaderResource(1, null!);

        // Нет ответа — рисуем: о потере устройства сообщит вывод кадра
        return !_graphics.WaitForCompletion() || !context.GetData(_changedQuery, out int changed) || changed != 0;
    }

    private RenderTexture CropScene(in Backdrop backdrop, int x, int y, uint width, uint height)
    {
        (_scene, _previousScene) = (_previousScene, _scene);
        RenderTexture.Ensure(ref _scene, _graphics.Device, width, height);
        var scene = _scene!;
        var size = new Vector2(backdrop.Width, backdrop.Height);
        SetBlurConstants(new BlurConstants
        {
            UvScale = new Vector2(width, height) / size,
            UvOffset = new Vector2(x, y) / size,
        });
        _graphics.Context.PSSetShader(_crop);
        Draw(backdrop.View, scene.Target, width, height);
        return scene;
    }

    private RenderTexture BlurScene(RenderTexture scene)
    {
        var device = _graphics.Device;
        var context = _graphics.Context;
        var current = scene;

        context.PSSetShader(_downsample);
        for (var level = 1; level <= _plan.Downsamples; level++)
        {
            RenderTexture.Ensure(ref _levels[level], device, current.Width / 2, current.Height / 2);
            var next = _levels[level]!;
            Draw(current.View, next.Target, next.Width, next.Height);
            current = next;
        }

        RenderTexture.Ensure(ref _swap[_plan.Downsamples], device, current.Width, current.Height);
        var swap = _swap[_plan.Downsamples]!;

        // Без уменьшения резкая сцена ещё нужна шейдеру, поэтому результат кладём отдельно
        var output = current;
        if (_plan.Downsamples == 0)
        {
            RenderTexture.Ensure(ref _blurredScene, device, current.Width, current.Height);
            output = _blurredScene!;
        }

        context.PSSetShader(_gaussian);
        BlurPass(current, swap, new Vector2(1f / current.Width, 0f));
        BlurPass(swap, output, new Vector2(0f, 1f / current.Height));
        return output;
    }

    private void BlurPass(RenderTexture source, RenderTexture target, Vector2 step)
    {
        var constants = new BlurConstants
        {
            TexelStep = step,
            CenterWeight = _plan.CenterWeight,
            TapCount = (uint)_plan.Taps.Length,
        };
        for (var i = 0; i < _plan.Taps.Length; i++)
        {
            constants.Taps[i] = new Vector4(_plan.Taps[i].Offset, _plan.Taps[i].Weight, 0f, 0f);
        }

        SetBlurConstants(constants);
        Draw(source.View, target.Target, target.Width, target.Height);
    }

    private void SetBlurConstants(in BlurConstants constants)
    {
        _graphics.Context.UpdateSubresource(constants, _blurBuffer);
        _graphics.Context.PSSetConstantBuffer(0, _blurBuffer);
    }

    private void Draw(ID3D11ShaderResourceView source, ID3D11RenderTargetView target, float width, float height, float left = 0f, float top = 0f)
    {
        var context = _graphics.Context;
        context.OMSetRenderTargets(target);
        context.RSSetViewport(left, top, width, height);
        context.PSSetShaderResource(0, source);
        context.Draw(3, 0);

        // Direct3D не даёт читать текстуру, пока она числится целью, и наоборот:
        // отвязываем обе стороны, чтобы следующий проход мог поменять их местами
        context.PSSetShaderResource(0, null!);
        context.UnsetRenderTargets();
    }

    private static int RoundUp(int value, int multiple) => (value + multiple - 1) / multiple * multiple;

    private static ID3D11Buffer CreateBuffer<T>(ID3D11Device device)
        where T : unmanaged =>
        device.CreateBuffer(new BufferDescription((uint)Unsafe.SizeOf<T>(), BindFlags.ConstantBuffer));

    public void Dispose()
    {
        foreach (var texture in _levels.Concat(_swap).Concat([_scene, _previousScene, _comparison, _blurredScene]))
        {
            texture?.Dispose();
        }

        _glassBuffer.Dispose();
        _blurBuffer.Dispose();
        _brightest.Dispose();
        _sampler.Dispose();
        _glass.Dispose();
        _gaussian.Dispose();
        _downsample.Dispose();
        _changedQuery.Dispose();
        _changed.Dispose();
        _crop.Dispose();
        _fullscreen.Dispose();
    }

    [InlineArray(8)]
    private struct TapArray
    {
        private Vector4 _first;
    }

    /// <summary>Порядок полей совпадает с BlurConstants в Blur.hlsl.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct BlurConstants
    {
        public Vector2 UvScale;
        public Vector2 UvOffset;
        public Vector2 TexelStep;
        public float CenterWeight;
        public uint TapCount;
        public TapArray Taps;
    }

    /// <summary>Порядок полей совпадает с GlassConstants в Glass.hlsl.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct GlassConstants
    {
        public Vector2 PanelSize;
        public Vector2 SceneSize;
        public Vector2 PanelCenter;
        public Vector2 SceneOffset;
        public float CornerRadius;
        public float CornerExponent;
        public float BevelDepth;
        public float Scale;
        public float Refraction;
        public float Chroma;
        public float EdgeHighlight;
        public float Specular;
        public float Fresnel;
        public float Distortion;
        public float Opacity;
        public float Saturation;
        public float Tint;
        public float Brightness;
        public float ShadowOpacity;
        public float ShadowSpread;
        public float ShadowOffsetY;
        public float Dome;
        public Vector2 LightDirection;
        public Vector4 Overlay;
        public float Ceiling;
        private readonly Vector3 _padding;
    }
}
