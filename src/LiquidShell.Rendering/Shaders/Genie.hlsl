// Окно, которое засасывает в Dock. Для каждого пикселя экрана обратным пересчётом находится точка
// окна, поэтому края гладкие при любом изгибе, а сетка вершин не нужна.

#include "Common.hlsli"

Texture2D Source : register(t0);

cbuffer GenieConstants : register(b0)
{
    float4 Frame;   // окно в покое: левый, верхний, правый, нижний край
    float4 Spot;    // значок: левый, правый край, высота; сторона: 0 — снизу, 1 — справа, 2 — слева
    float4 Motion;  // ход, схождение боков, начало горлышка, непрозрачность
    float4 Sink;    // нижний край: начало, задержка дальних полос, длительность
    float4 Slide;   // то же для верхнего края
};

float Phase(float4 timing, float far)
{
    return smoothstep(0.0, 1.0, saturate((Motion.x - timing.x - timing.y * far) / timing.z));
}

// Расстояние до края в пикселях экрана: край может идти под любым углом
float Cover(float inside)
{
    return saturate(inside / max(length(float2(ddx(inside), ddy(inside))), 0.001) + 0.5);
}

float4 GeniePS(FullscreenInput input) : SV_Target
{
    // Если Dock сбоку, экран поворачивается так, чтобы значок всегда был «внизу»
    float2 place = input.Position.xy;
    bool side = Spot.w > 0.5;
    bool mirrored = Spot.w > 1.5;
    if (side)
    {
        place = float2(place.y, mirrored ? -place.x : place.x);
    }

    // Бока: сверху окно ещё широкое, у значка — уже горлышко
    float depth = saturate((place.y - Frame.y) / max(Spot.z - Frame.y, 1.0));
    float curve = smoothstep(Motion.z, 1.0, depth) * Motion.y;
    float left = lerp(Frame.x, Spot.x, curve);
    float right = lerp(Frame.z, Spot.y, curve);
    float u = (place.x - left) / max(right - left, 1.0);

    // Чем дальше полоса окна от значка, тем позже она тронется
    float center = (Spot.x + Spot.y) * 0.5;
    float nearest = max(max(Frame.x - center, center - Frame.z), 0.0);
    float farthest = max(center - Frame.x, Frame.z - center);
    float far = saturate((abs(lerp(Frame.x, Frame.z, saturate(u)) - center) - nearest) / max(farthest - nearest, 1.0));
    far = saturate((1.0 - exp(-far * far * 7.0)) * 0.82 + 0.18 * far * far); // колокол: прямо над значком — плавный прогиб, а не излом

    float sink = Phase(Sink, far);
    float shift = (Spot.z - Frame.y) * Phase(Slide, far);
    float top = Frame.y + shift;
    float bottom = max(lerp(Frame.w, Spot.z, sink) + shift, top + 1.0);
    float edge = min(bottom, lerp(max(Frame.w, Spot.z), Spot.z, sink)); // ниже значка ничего не видно
    float v = (place.y - top) / (bottom - top);

    float cover = Cover(place.x - left) * Cover(right - place.x) * Cover(place.y - top) * Cover(edge - place.y);

    // Сужаясь, строка собирает в один пиксель много точек окна: берём несколько, иначе картинка рябит
    float2 uv = float2(u, v);
    float2 span = side ? ddy(uv) : ddx(uv);
    span = clamp(span, -0.25, 0.25);
    float4 color = 0.0;
    [unroll]
    for (int i = 0; i < 8; i++)
    {
        float2 at = uv + ((i + 0.5) / 8.0 - 0.5) * span;
        color += Source.SampleLevel(LinearClamp, side ? float2(mirrored ? 1.0 - at.y : at.y, at.x) : at, 0);
    }

    clip(cover - 0.001);
    return color / 8.0 * cover * Motion.w;
}
