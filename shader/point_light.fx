#if OPENGL
    #define SV_POSITION POSITION
    #define VS_PROFILE vs_3_0
    #define PS_PROFILE ps_3_0
#else
    #define VS_PROFILE vs_4_0_level_9_3
    #define PS_PROFILE ps_4_0_level_9_3
#endif

float4x4 World;
float4x4 WorldInverseTranspose;
float4x4 View;
float4x4 WorldViewProjection;
float4 MaterialColor;
float3 AmbientColor;
float3 DirectionalDirection;
float3 DirectionalColor;
float4 FogRangeAndEnabled;
float3 FogColor;
// C# RenderSettings3D.MaxPointLights と一致させる。
float4 PointPositionRange[4];
float4 PointRgbIntensity[4];

Texture2D AlbedoTexture;
sampler2D AlbedoSampler = sampler_state { Texture = <AlbedoTexture>; };

struct VertexOutput
{
    float4 Position : SV_POSITION;
    float3 WorldPosition : TEXCOORD0;
    float3 WorldNormal : TEXCOORD1;
    float2 UV : TEXCOORD2;
    float Fog : TEXCOORD3;
};

VertexOutput VertexCommon(float4 position, float3 normal, float2 uv)
{
    VertexOutput result;
    result.Position = mul(position, WorldViewProjection);
    result.WorldPosition = mul(position, World).xyz;
    result.WorldNormal = mul(normal, (float3x3)WorldInverseTranspose);
    result.UV = uv;
    float depth = -mul(float4(result.WorldPosition, 1), View).z;
    result.Fog = saturate((depth - FogRangeAndEnabled.x) * FogRangeAndEnabled.y) * FogRangeAndEnabled.z;
    return result;
}

VertexOutput PlainVS(float4 position : POSITION0, float3 normal : NORMAL0)
{
    return VertexCommon(position, normal, float2(0, 0));
}

VertexOutput TexturedVS(float4 position : POSITION0, float3 normal : NORMAL0, float2 uv : TEXCOORD0)
{
    return VertexCommon(position, normal, uv);
}

float4 Shade(VertexOutput input, float4 albedo)
{
    float3 normal = input.WorldNormal * rsqrt(max(dot(input.WorldNormal, input.WorldNormal), 1e-12));
    float3 light = AmbientColor + DirectionalColor * saturate(dot(normal, -DirectionalDirection));
    for (int i = 0; i < 4; i++)
    {
        float3 delta = PointPositionRange[i].xyz - input.WorldPosition;
        float squaredDistance = max(dot(delta, delta), 1e-12);
        float inverseDistance = rsqrt(squaredDistance);
        float range = PointPositionRange[i].w;
        float falloff = saturate(1 - (1 / inverseDistance) / range);
        float diffuse = saturate(dot(normal, delta * inverseDistance));
        light += PointRgbIntensity[i].rgb * (PointRgbIntensity[i].a * falloff * falloff * diffuse);
    }
    // MonoGame の既定コンテンツはテクスチャのアルファを乗算済み。
    float4 color = albedo * float4(MaterialColor.rgb * MaterialColor.a * light, MaterialColor.a);
    color.rgb = lerp(color.rgb, FogColor * color.a, input.Fog);
    return color;
}

float4 PlainPS(VertexOutput input) : COLOR0 { return Shade(input, float4(1, 1, 1, 1)); }
float4 TexturedPS(VertexOutput input) : COLOR0 { return Shade(input, tex2D(AlbedoSampler, input.UV)); }

technique Plain
{
    pass P0 { VertexShader = compile VS_PROFILE PlainVS(); PixelShader = compile PS_PROFILE PlainPS(); }
}
technique Textured
{
    pass P0 { VertexShader = compile VS_PROFILE TexturedVS(); PixelShader = compile PS_PROFILE TexturedPS(); }
}
