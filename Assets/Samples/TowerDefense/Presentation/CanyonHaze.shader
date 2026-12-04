Shader "DotCraft/Tower Defense/Canyon Haze"
{
    Properties
    {
        _DepthColor("Canyon depth", Color) = (0.081, 0.120, 0.206, 1)
        _HorizonColor("Horizon", Color) = (0.168, 0.255, 0.334, 1)
        _MistColor("Mist", Color) = (0.222, 0.360, 0.449, 1)
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" "Queue" = "Geometry" }
        Pass
        {
            Name "Canyon Haze"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _DepthColor;
                half4 _HorizonColor;
                half4 _MistColor;
            CBUFFER_END

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 groundPosition : TEXCOORD0;
            };

            Varyings Vert(float4 positionOS : POSITION)
            {
                Varyings output;
                VertexPositionInputs vertex = GetVertexPositionInputs(positionOS.xyz);
                output.positionCS = vertex.positionCS;
                output.groundPosition = vertex.positionWS.xz;
                return output;
            }

            float Hash(float2 coord)
            {
                coord = frac(coord * float2(0.1031, 0.11369));
                coord += dot(coord, coord.yx + 19.19);
                return frac((coord.x + coord.y) * coord.x);
            }

            float Noise(float2 coord)
            {
                float2 cell = floor(coord);
                float2 offset = frac(coord);
                float2 blend = offset * offset * (3.0 - 2.0 * offset);
                return lerp(lerp(Hash(cell), Hash(cell + float2(1, 0)), blend.x),
                            lerp(Hash(cell + float2(0, 1)), Hash(cell + 1), blend.x), blend.y);
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float2 coord = input.groundPosition;
                float horizon = smoothstep(-12, 22, coord.y + 0.22 * coord.x);
                float2 hazeUV = coord * float2(0.095, 0.25) + _Time.y * float2(0.008, 0.012);
                float haze = Noise(hazeUV) * 0.72 + Noise(hazeUV * 2.05 + 4.1) * 0.28;
                float mist = smoothstep(0.22, 0.85, haze) * (0.15 + 0.47 * horizon);
                half3 color = lerp(_DepthColor.rgb, _HorizonColor.rgb, horizon);
                color = lerp(color, _MistColor.rgb, mist);
                float2 belowBoard = (coord - float2(0.8, -1.6)) / float2(6.6, 4.8);
                color *= 1 - 0.33 * exp2(-dot(belowBoard, belowBoard) * 2.5);
                return half4(color, 1);
            }
            ENDHLSL
        }
    }
}
