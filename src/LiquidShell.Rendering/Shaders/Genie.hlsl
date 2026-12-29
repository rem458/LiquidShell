// Окно, которое втягивается в Dock. Для каждого пикселя экрана обратным пересчётом находится точка
// окна, поэтому края гладкие при любом изгибе, а сетка вершин не нужна.

#include "Common.hlsli"

Texture2D Source : register(t0);

cbuffer GenieConstants : register(b0)
{
    float4 Frame;   // окно в покое: левый, верхний, правый, нижний край
    float4 Spot;    // значок: левый, правый край, высота; сторона: 0 — снизу, 1 — справа, 2 — слева
    float4 Motion;  // изгиб, низ окна, сдвиг, непрозрачность
};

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

    float top = Frame.y + Motion.z;
    float bottom = max(Motion.y + Motion.z, top + 1.0);
    float curve = smoothstep(0.0, 1.0, saturate((place.y - Frame.y) / max(Spot.z - Frame.y, 1.0))) * Motion.x;
    float left = lerp(Frame.x, Spot.x, curve);
    float right = lerp(Frame.z, Spot.y, curve);

    // Нижний край: сначала сам низ окна, а когда оно соскальзывает — высота значка
    float edge = lerp(bottom, min(bottom, Spot.z), saturate(Motion.x * 1000.0));
    float cover = saturate(place.x - left + 0.5) * saturate(right - place.x + 0.5)
        * saturate(place.y - top + 0.5) * saturate(edge - place.y + 0.5);
    clip(cover - 0.001);

    float width = max(right - left, 1.0);
    float2 uv = float2((place.x - left) / width, (place.y - top) / (bottom - top));

    // Сужаясь, строка собирает в один пиксель много точек окна: берём несколько, иначе картинка рябит
    float span = 1.0 / width;
    float4 color = 0.0;
    [unroll]
    for (int i = 0; i < 8; i++)
    {
        float2 at = float2(uv.x + ((i + 0.5) / 8.0 - 0.5) * span, uv.y);
        color += Source.SampleLevel(LinearClamp, side ? float2(mirrored ? 1.0 - at.y : at.y, at.x) : at, 0);
    }

    return color / 8.0 * cover * Motion.w;
}