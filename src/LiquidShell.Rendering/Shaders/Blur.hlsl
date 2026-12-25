// Подготовка фона: вырезание области под панелью, уменьшение и размытие по Гауссу.

#include "Common.hlsli"

Texture2D Source : register(t0);

cbuffer BlurConstants : register(b0)
{
    float2 UvScale;     // часть исходной текстуры, попадающая в результат
    float2 UvOffset;
    float2 TexelStep;   // шаг в один пиксель источника вдоль направления размытия
    float CenterWeight;
    uint TapCount;
    float4 Taps[8];     // x — смещение в пикселях, y — вес
};

// Один треугольник, накрывающий всю цель: вершинный буфер не нужен
FullscreenInput FullscreenVS(uint id : SV_VertexID)
{
    FullscreenInput output;
    output.Uv = float2((id << 1) & 2, id & 2);
    output.Position = float4(output.Uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
    return output;
}

// Вырезает область; за краем монитора повторяются крайние пиксели
float4 CropPS(FullscreenInput input) : SV_Target
{
    return float4(Source.SampleLevel(LinearClamp, input.Uv * UvScale + UvOffset, 0).rgb, 1.0);
}

cbuffer LayerConstants : register(b1)
{
    float LayerOpacity;
};

// Окно целиком на своём месте; скруглённые углы прозрачны, цвет уже умножен на альфу
float4 LayerPS(FullscreenInput input) : SV_Target
{
    return Source.SampleLevel(LinearClamp, input.Uv, 0) * LayerOpacity;
}

// Сравнение с прошлым фоном: пиксель остаётся, только если он изменился.
// Видеокарта сообщает, остался ли хотя бы один.
Texture2D Previous : register(t1);

float4 ChangedPS(FullscreenInput input) : SV_Target
{
    int3 at = int3(input.Position.xy, 0);
    if (all(Source.Load(at) == Previous.Load(at)))
    {
        discard;
    }

    return 1.0;
}

// Уменьшение вдвое: выборка между четырьмя пикселями усредняет их аппаратно
float4 DownsamplePS(FullscreenInput input) : SV_Target
{
    return Source.SampleLevel(LinearClamp, input.Uv, 0);
}

// Размытие в одном направлении; пары соседних пикселей читаются одной выборкой
float4 GaussianPS(FullscreenInput input) : SV_Target
{
    float4 sum = Source.SampleLevel(LinearClamp, input.Uv, 0) * CenterWeight;

    [loop]
    for (uint i = 0; i < TapCount; i++)
    {
        float2 offset = TexelStep * Taps[i].x;
        sum += Source.SampleLevel(LinearClamp, input.Uv + offset, 0) * Taps[i].y;
        sum += Source.SampleLevel(LinearClamp, input.Uv - offset, 0) * Taps[i].y;
    }

    return sum;
}
