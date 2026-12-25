// Жидкое стекло. Перенос шейдера FS_GLASS из библиотеки LiquidGlass
// (https://github.com/ybouane/liquidglass, лицензия MIT) с GLSL на HLSL.
//
// Отличия от исходника:
//   * все постоянные размеры умножаются на масштаб экрана;
//   * углы строятся по суперэллипсу (непрерывное скругление);
//   * свет задаётся направлением и может следовать за курсором;
//   * край панели смешивается с тенью, а не обрезается по ней;
//   * у края, где преломление самое сильное, фон усредняется;
//   * цвет выводится умноженным на прозрачность, как требует DirectComposition.

#include "Common.hlsli"

Texture2D Sharp : register(t0);
Texture2D Blurred : register(t1);

cbuffer GlassConstants : register(b0)
{
    float2 PanelSize;       // размер панели, px
    float2 SceneSize;       // размер вырезанного фона, px
    float2 PanelCenter;     // центр панели в окне, px
    float2 SceneOffset;     // сдвиг от координат окна к координатам фона, px

    float CornerRadius;
    float CornerExponent;   // 2 — окружность, больше — плавнее
    float BevelDepth;
    float Scale;            // физических пикселей в логическом

    float Refraction;
    float Chroma;
    float EdgeHighlight;
    float Specular;

    float Fresnel;
    float Distortion;
    float Opacity;
    float Saturation;

    float Tint;
    float Brightness;
    float ShadowOpacity;
    float ShadowSpread;

    float ShadowOffsetY;
    float Dome;             // 0 — пилюля, 1 — купол
    float2 LightDirection;  // куда смещён свет относительно центра, длина до 1

    float4 Overlay;         // цвет темы и его плотность
    float Ceiling;          // светлее этого панель не бывает; 0 — без ограничения
};

// Расстояние до границы прямоугольника со скруглением: внутри отрицательное
float PanelDistance(float2 p)
{
    float2 q = abs(p) - PanelSize * 0.5 + CornerRadius;
    float2 outer = max(q, 0.0);
    float largest = max(outer.x, outer.y);
    float corner = 0.0;
    if (largest > 0.0)
    {
        // Вынесенный множитель не даёт степеням переполниться
        float2 unit = saturate(outer / largest);
        corner = largest * pow(abs(pow(unit.x, CornerExponent) + pow(unit.y, CornerExponent)), 1.0 / CornerExponent);
    }

    return min(max(q.x, q.y), 0.0) + corner - CornerRadius;
}

// Высота фаски: четверть окружности от края до полной глубины
float BevelHeight(float inside)
{
    float d = clamp(inside, 0.0, BevelDepth);
    return sqrt(d * (2.0 * BevelDepth - d));
}

float Hash(float2 p)
{
    return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453);
}

float ShadowAlpha(float2 p)
{
    float d = max(PanelDistance(p - float2(0.0, ShadowOffsetY)) - Scale, 0.0);
    float spread = max(ShadowSpread, Scale);
    float soft = exp(-d * d / (spread * spread)) * 0.65;
    float contact = exp(-2.0 * d / spread) * 0.35;
    return (soft + contact) * ShadowOpacity;
}

float Highlight(float3 normal, float3 light, float power)
{
    float3 halfway = normalize(normalize(light) + float3(0.0, 0.0, 1.0));
    return pow(max(dot(normal, halfway), 0.0), power);
}

struct Surface
{
    float Distance;       // до границы, внутри отрицательное
    float2 DistanceSlope; // направление наружу
    float2 Slope;         // наклон поверхности стекла
    float Depth;          // 0 у края, 1 за пределами фаски
    float2 Bend;          // насколько преломление сдвигает фон, px
};

Surface MeasureSurface(float2 p)
{
    Surface surface;
    surface.Distance = PanelDistance(p);

    // Наклон по четырём соседним точкам
    float e = 2.0 * Scale;
    float right = PanelDistance(p + float2(e, 0.0));
    float left = PanelDistance(p - float2(e, 0.0));
    float below = PanelDistance(p + float2(0.0, e));
    float above = PanelDistance(p - float2(0.0, e));
    surface.DistanceSlope = float2(right - left, below - above) / (2.0 * e);
    surface.Slope = float2(BevelHeight(-right) - BevelHeight(-left),
                           BevelHeight(-below) - BevelHeight(-above)) / (2.0 * e);

    float inside = max(-surface.Distance, 0.0);
    surface.Depth = smoothstep(0.0, BevelDepth, inside);
    if (Dome < 0.5)
    {
        const float power = 1.0 - 1.0 / 1.5; // показатель преломления стекла 1,5
        float thickness = BevelHeight(inside) / BevelDepth;
        surface.Bend = surface.Slope * power * (2.0 + thickness * 0.5) * Refraction * 30.0 * Scale;
        surface.Bend -= p / (PanelSize * 0.5) * Refraction * 4.0 * Scale * surface.Depth;
    }
    else
    {
        surface.Bend = -p * Refraction * surface.Depth * 0.35;
    }

    return surface;
}

float4 GlassPS(FullscreenInput input) : SV_Target
{
    float2 p = input.Position.xy - PanelCenter;

    // Далеко за границей видна только тень
    if (PanelDistance(p) > 2.0)
    {
        return float4(0.0, 0.0, 0.0, ShadowAlpha(p));
    }

    Surface surface = MeasureSurface(p);
    float distance = surface.Distance;
    float2 distanceSlope = surface.DistanceSlope;
    float2 outward = distanceSlope / max(length(distanceSlope), 0.001);
    float3 normal = normalize(float3(-surface.Slope, 1.0));

    // Сглаженная граница шириной в один пиксель
    float steepness = max(length(distanceSlope), 0.25);
    float mask = saturate(0.5 - distance / steepness);

    float2 halfSize = PanelSize * 0.5;
    float inside = max(-distance, 0.0);
    float edge = 1.0 - smoothstep(0.0, min(halfSize.x, halfSize.y) * 0.35, inside);
    float depth = surface.Depth;

    // У самого края один пиксель стекла охватывает длинную полоску фона.
    // Усредняем её, иначе по краю побегут случайные яркие точки.
    float2 streak = 0.0;
    int taps = 1;
    if (inside < 6.0 * Scale)
    {
        streak = MeasureSurface(p + outward * 0.5).Bend - MeasureSurface(p - outward * 0.5).Bend + outward;
        taps = 12;
    }

    // Микронеровности
    float2 seed = floor(p) / Scale * 0.08;
    float2 noise = (float2(Hash(seed), Hash(seed + 37.0)) - 0.5) * Distortion * 4.0 * Scale;

    // Хроматическая аберрация: красный и синий расходятся вдоль нормали
    float2 split = normal.xy * Chroma * 36.0 * Scale * (edge * 0.7 + 0.3);
    float2 scene = input.Position.xy + SceneOffset + surface.Bend + noise;
    float3 sharp = 0.0;
    float3 blurred = 0.0;
    [loop]
    for (int i = 0; i < taps; i++)
    {
        float2 at = scene + streak * ((i + 0.5) / taps - 0.5);
        float2 uvRed = (at + split) / SceneSize;
        float2 uvGreen = at / SceneSize;
        float2 uvBlue = (at - split) / SceneSize;
        sharp += float3(Sharp.SampleLevel(LinearClamp, uvRed, 0).r,
                        Sharp.SampleLevel(LinearClamp, uvGreen, 0).g,
                        Sharp.SampleLevel(LinearClamp, uvBlue, 0).b);
        blurred += float3(Blurred.SampleLevel(LinearClamp, uvRed, 0).r,
                          Blurred.SampleLevel(LinearClamp, uvGreen, 0).g,
                          Blurred.SampleLevel(LinearClamp, uvBlue, 0).b);
    }

    // У плоского стекла нет фаски, поэтому и резкого края быть не должно
    float3 color = lerp(sharp, blurred, 1.0 - edge * 0.15 * saturate(Refraction * 4.0)) / taps;

    // Цветокоррекция
    color *= 1.0 + Brightness;
    float luminance = dot(color, float3(0.299, 0.587, 0.114));
    color = lerp(luminance.xxx, color, 1.0 + Saturation);
    color = lerp(color, color * float3(0.92, 0.95, 1.05), Tint);
    color *= 1.0 + 0.06 * depth;
    color = lerp(color, Overlay.rgb, Overlay.a);

    // Тёмная панель остаётся тёмной и над светлым фоном. Предел мягкий: рисунок фона под стеклом
    // сохраняется, а светлый текст читается. Тёмный фон не меняется
    float lightness = dot(color, float3(0.299, 0.587, 0.114));
    float knee = Ceiling * 0.5;
    if (Ceiling > 0.0 && lightness > knee)
    {
        float room = Ceiling - knee;
        color *= (knee + room * (1.0 - exp((knee - lightness) / room))) / lightness;
    }

    // Блики: основной свет, слабый встречный, рассеянный и скользящий
    float specular = Highlight(normal, float3(LightDirection * 0.8, 1.0), 90.0)
        + Highlight(normal, float3(LightDirection * -0.58, 1.0), 50.0) * 0.3
        + pow(max(dot(normal, normalize(float3(LightDirection * 0.32, 1.0))), 0.0), 6.0) * 0.1
        + Highlight(normal, float3(LightDirection * 0.9, 0.4), 120.0) * 0.6;
    color += specular * Specular;

    // Обводка ярче со стороны света
    float facing = 0.5 + 0.5 * dot(outward, LightDirection);
    float stroke = smoothstep(-2.5 * Scale, -1.5 * Scale, distance) * (1.0 - smoothstep(-Scale, 0.0, distance));
    color += stroke * (0.4 + 0.6 * facing) * EdgeHighlight * 0.55;
    color += edge * EdgeHighlight * 0.22;
    color += (1.0 - smoothstep(0.0, 5.0 * Scale, inside)) * EdgeHighlight * 0.15;

    // Отражение на крутых участках
    float fresnel = pow(saturate(1.0 - normal.z), 4.0) * Fresnel;
    color += facing * fresnel * 0.08;
    color = lerp(color, 1.0, saturate(fresnel * 0.2));

    float panelAlpha = mask * Opacity;
    float shadowAlpha = mask < 1.0 ? ShadowAlpha(p) * (1.0 - mask) : 0.0;
    return float4(saturate(color) * panelAlpha, panelAlpha + shadowAlpha);
}
