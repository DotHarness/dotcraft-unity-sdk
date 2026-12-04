Shader "DotCraft/Tower Defense/Battle Effects"
{
    Properties
    {
        [HDR] _Tint("Tint", Color) = (1, 1, 1, 1)
        [HideInInspector] _Shape("Profile / radius / age", Vector) = (0, 1, 0, 0)
        [HideInInspector] _BoardHalfExtents("Board half extents (XZ)", Vector) = (5.5, 3.5, 0, 0)
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }

        Pass
        {
            Name "Battle Effects"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Blend One OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Tint;
                float4 _Shape;
                float4 _BoardHalfExtents;
            CBUFFER_END

            struct Attributes
            {
                float3 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float2 boardXZ : TEXCOORD1;
                half4 color : COLOR;
            };

            Varyings Vert(Attributes input)
            {
                VertexPositionInputs pos = GetVertexPositionInputs(input.positionOS);
                Varyings output;
                output.positionCS = pos.positionCS;
                output.uv = input.uv;
                output.boardXZ = pos.positionWS.xz;
                output.color = input.color;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float2 uv = input.uv;
                float profile = _Shape.x;
                half4 tint = _Tint;
                half coverage;
                if (profile < 0.5)
                {
                    float2 margin = _BoardHalfExtents.xy - abs(input.boardXZ);
                    float edge = smoothstep(0.0, 0.10, min(margin.x, margin.y));
                    float radial = uv.y * _Shape.y;
                    float aa = fwidth(radial);
                    float rim = 1.0 - smoothstep(0.009, 0.020 + aa, abs(radial));
                    float halo = 1.0 - smoothstep(0.015, 0.065 + aa, abs(radial));
                    float echo = 1.0 - smoothstep(0.004, 0.014 + aa, abs(radial + 0.062));
                    float ticks = smoothstep(0.78, 0.98, cos(uv.x * 75.398224));
                    coverage = edge * (rim * 0.77 + halo * 0.17 + echo * ticks * (1.0 - _Shape.z) * 0.28);
                    tint.rgb *= 1.12;
                }
                else if (profile < 1.5)
                {
                    float2 p = abs(uv * 2.0 - 1.0);
                    coverage = 1.0 - smoothstep(0.05, 1.0, p.x + p.y * 0.92);
                    tint.rgb *= 1.25;
                }
                else if (profile < 2.5)
                {
                    float x = abs(uv.x * 2.0 - 1.0);
                    float column = 1.0 - smoothstep(0.04, 0.99, x);
                    float filament = 1.0 - smoothstep(0.025, 0.24, x);
                    float flow = 0.76 + 0.24 * cos(uv.y * 41.0 + _Shape.z * 29.0);
                    float heightFade = (0.60 + 0.40 * smoothstep(0.0, 0.044, uv.y))
                        * (1.0 - smoothstep(0.69, 1.0, uv.y));
                    coverage = (column * flow * 0.29 + filament * 0.63) * heightFade;
                    tint.rgb *= 1.22;
                }
                else
                {
                    float x = abs(uv.y * 2.0 - 1.0);
                    float core = 1.0 - smoothstep(0.12, 0.53, x);
                    float skirt = 1.0 - smoothstep(0.19, 0.98, x);
                    coverage = core * 0.64 + skirt * 0.34;
                    tint *= input.color;
                    tint.rgb *= 1.18;
                }

                half alpha = saturate(tint.a * coverage);
                return half4(tint.rgb * alpha, alpha);
            }
            ENDHLSL
        }
    }
}
