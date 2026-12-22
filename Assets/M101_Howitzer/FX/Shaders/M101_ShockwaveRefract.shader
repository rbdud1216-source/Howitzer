Shader "M101Howitzer/ShockwaveRefract"
{
    Properties
    {
        _DistortStrength("Refraction Strength", Range(0.0, 0.08)) = 0.032
        _RimTint("Condensation Rim Tint", Color) = (0.96, 0.94, 0.88, 0.32)
        _Intensity("Live Intensity (0..1)", Range(0.0, 1.0)) = 1.0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent+20"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "ShockwaveRefractForward"
            Tags { "LightMode" = "UniversalForward" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _DistortStrength;
                half4 _RimTint;
                float _Intensity;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS   : TEXCOORD0;
                float3 posWS      : TEXCOORD1;
            };

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                OUT.posWS      = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.positionCS = TransformWorldToHClip(OUT.posWS);
                OUT.normalWS   = normalize(TransformObjectToWorldNormal(IN.normalOS));
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                if (_Intensity <= 0.002) return half4(0, 0, 0, 0);

                float3 N = normalize(IN.normalWS);
                float3 V = normalize(GetWorldSpaceViewDir(IN.posWS));

                // Physical Schlieren air-compression shell: strongest bending right at the grazing shock perimeter!
                float ndv  = saturate(dot(N, V));
                float rim  = pow(1.0 - ndv, 2.2) * smoothstep(0.0, 0.14, ndv);
                float wave = rim * _Intensity;

                // Refract screen-space background using view-space normal offset
                float3 nrmVS = normalize(TransformWorldToViewDir(N));
                float2 screenUV = GetNormalizedScreenSpaceUV(IN.positionCS);
                float2 refrUV   = clamp(screenUV + nrmVS.xy * (_DistortStrength * wave), 0.002, 0.998);
                half3  bgCol    = SampleSceneColor(refrUV);

                // Subtle Wilson condensation shimmer along compressed shock front
                half3 finalCol = lerp(bgCol, _RimTint.rgb * 1.15h, (half)(wave * _RimTint.a));
                float alpha    = saturate(wave * 1.45);
                return half4(finalCol, (half)alpha);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
