// Общие определения всех шейдеров.
// Координаты текстур и экрана: начало в левом верхнем углу, ось Y направлена вниз.

SamplerState LinearClamp : register(s0);

struct FullscreenInput
{
    float4 Position : SV_Position; // центр пикселя в целевой текстуре
    float2 Uv : TEXCOORD0;
};
