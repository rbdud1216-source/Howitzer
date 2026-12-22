Shader "M101Howitzer/Volumetric3DSmoke"
{
    Properties
    {
        _NoiseScale("3D Billow Noise Scale", Range(0.2, 4.0)) = 1.45
        _DispStrength("3D Vertex Displacement", Range(0.0, 0.45)) = 0.26
        _ScrollSpeed("Billow Morph Speed", Range(0.0, 4.0)) = 1.35
        _FresnelPower("Soft Edge Fresnel Power", Range(0.6, 3.5)) = 1.55
        _SoftFade("Ground Depth Soft Fade (m)", Range(0.0, 3.5)) = 1.05
        _ShadowTint("Interior Self-Shadow Floor", Range(0.25, 0.80)) = 0.52
        _FlashPosRadius("Internal Flash WorldPos & Radius", Vector) = (0, 0, 0, 1)
        _FlashGlow("Internal Flash Scatter Color & Intensity", Color) = (1.0, 0.42, 0.10, 0.0)
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "Volumetric3DSmokeForward"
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
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            // ParticleSystem Custom Vertex Streams (enableGPUInstancing = false):
            // Position | Normal | Color | Center (TEXCOORD0.xyz) | AgePercent (TEXCOORD0.w) | SizeXYZ (TEXCOORD1.xyz)
            struct Attributes
            {
                float4 positionOS   : POSITION;
                float3 normalOS     : NORMAL;
                half4  color        : COLOR;
                float4 centerAndAge : TEXCOORD0;
                float3 sizeXYZ      : TEXCOORD1;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 posWS      : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
                half4  color      : TEXCOORD2;
                float3 noiseCoord : TEXCOORD3;
                float  cavity     : TEXCOORD4;
                float  eyeZ       : TEXCOORD5;
            };

            CBUFFER_START(UnityPerMaterial)
                float  _NoiseScale;
                float  _DispStrength;
                float  _ScrollSpeed;
                float  _FresnelPower;
                float  _SoftFade;
                float  _ShadowTint;
                float4 _FlashPosRadius;
                half4  _FlashGlow;
            CBUFFER_END

            // Fast compact 3D value noise + 3-octave FBM for organic living cauliflower clouds
            float Hash31(float3 p)
            {
                p = frac(p * 0.1031);
                p += dot(p, p.yzx + 33.33);
                return frac((p.x + p.y) * p.z);
            }

            float Noise3D(float3 p)
            {
                float3 i = floor(p);
                float3 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);

                float n000 = Hash31(i + float3(0, 0, 0));
                float n100 = Hash31(i + float3(1, 0, 0));
                float n010 = Hash31(i + float3(0, 1, 0));
                float n110 = Hash31(i + float3(1, 1, 0));
                float n001 = Hash31(i + float3(0, 0, 1));
                float n101 = Hash31(i + float3(1, 0, 1));
                float n011 = Hash31(i + float3(0, 1, 1));
                float n111 = Hash31(i + float3(1, 1, 1));

                float nx00 = lerp(n000, n100, f.x);
                float nx10 = lerp(n010, n110, f.x);
                float nx01 = lerp(n001, n101, f.x);
                float nx11 = lerp(n011, n111, f.x);
                float nxy0 = lerp(nx00, nx10, f.y);
                float nxy1 = lerp(nx01, nx11, f.y);
                return lerp(nxy0, nxy1, f.z);
            }

            float Fbm3D(float3 p)
            {
                float v = 0.0;
                float a = 0.52;
                v += a * Noise3D(p); p = p * 2.07 + float3(13.1, 7.7, 5.3); a *= 0.5;
                v += a * Noise3D(p); p = p * 2.03 + float3(4.9, 19.3, 11.2); a *= 0.5;
                v += a * Noise3D(p);
                return v;
            }

            Varyings vert(Attributes IN)
            {
                Varyings OUT;

                float3 baseWS   = TransformObjectToWorld(IN.positionOS.xyz);
                float3 nrmWS    = normalize(TransformObjectToWorldNormal(IN.normalOS));
                float3 centerWS = IN.centerAndAge.xyz;
                float  age01    = IN.centerAndAge.w;

                // Scale-invariant puff radius: works identically for 0.11m bore smoke AND 5.5m HE blast clouds!
                float avgSize    = (IN.sizeXYZ.x + IN.sizeXYZ.y + IN.sizeXYZ.z) * 0.333333;
                float puffRadius = avgSize > 0.001 ? max(0.025, avgSize * 0.5) : 0.5;
                float3 relPos    = (baseWS - centerWS) / puffRadius;

                // Per-puff unique world seed + vigorous upward thermal boiling
                float3 puffSeed  = frac(centerWS * 0.073) * 19.7;
                float3 samplePos = relPos * _NoiseScale + puffSeed - float3(0.0, _Time.y * _ScrollSpeed + age01 * 1.85, 0.0);

                // Billowy cauliflower displacement scaled proportionally to puffRadius!
                float n      = Fbm3D(samplePos);
                float billow = smoothstep(0.18, 0.85, n);
                float disp   = (billow - 0.34) * _DispStrength;
                float3 posWS = baseWS + nrmWS * (disp * puffRadius);
                float3 posVS = TransformWorldToView(posWS);

                // Perturb world normal using finite-difference 3D noise gradient -> crisp sunlit cloud lobes & creases!
                float eps = 0.18;
                float nx  = Fbm3D(samplePos + float3(eps, 0, 0)) - n;
                float ny  = Fbm3D(samplePos + float3(0, eps, 0)) - n;
                float nz  = Fbm3D(samplePos + float3(0, 0, eps)) - n;
                float3 grad = float3(nx, ny, nz) * 2.6;
                OUT.normalWS = normalize(nrmWS - grad);

                OUT.positionCS = TransformWorldToHClip(posWS);
                OUT.posWS      = posWS;
                OUT.color      = IN.color;
                OUT.noiseCoord = samplePos * 2.15;
                OUT.cavity     = billow;
                OUT.eyeZ       = -posVS.z;
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                float3 N = normalize(IN.normalWS);
                float3 V = normalize(GetWorldSpaceViewDir(IN.posWS));

                // Scale-invariant fine 3D wispy surface detail in fragment shader -> crisp fast-churning clouds at ANY size!
                float3 fragP = IN.noiseCoord - float3(0.0, _Time.y * (_ScrollSpeed * 0.95), 0.0);
                float micro  = Noise3D(fragP) * 0.65 + Noise3D(fragP * 2.15 + 7.3) * 0.35;

                // 1. Real-time URP directional sunlight + soft wrap scattering + cool slate self-shadow (NEVER pure black!)
                Light mainLight = GetMainLight();
                float3 L = normalize(mainLight.direction);
                float ndl = dot(N, L) * 0.5 + 0.5;
                float upMask = saturate(N.y * 0.5 + 0.5);
                float cavityLight = lerp(0.76, 1.15, saturate(IN.cavity * 0.72 + micro * 0.38));

                // Warm sunlit crown vs cool slate-grey underside/crevices (matches real K105A1 photo #3!)
                float sunFactor = saturate(ndl * 0.72 + upMask * 0.28);
                half3 shadowCol = IN.color.rgb * half3(0.84h, 0.87h, 0.94h) * (half)_ShadowTint;
                half3 litCol    = IN.color.rgb * half3(1.12h, 1.10h, 1.05h);
                half3 finalRGB  = lerp(shadowCol, litCol, (half)smoothstep(0.18, 0.88, sunFactor)) * (half)cavityLight;

                // 1b. Brief internal fireball/muzzle-flash back-scattering through thin smoke crevices (0..0.28s)
                if (_FlashGlow.a > 0.002h)
                {
                    float dFlash = length(IN.posWS - _FlashPosRadius.xyz);
                    float fAtten = saturate(1.0 - dFlash / max(0.25, _FlashPosRadius.w));
                    fAtten *= fAtten;
                    float creviceGlow = lerp(0.42, 1.45, saturate((1.0 - IN.cavity) * 0.72 + micro * 0.45));
                    finalRGB += _FlashGlow.rgb * (half)(fAtten * creviceGlow * _FlashGlow.a);
                }

                // 2. Volumetric Fresnel soft silhouette + wispy noise dissipation as particle alpha fades out!
                float ndv = saturate(dot(N, V));
                float softEdge = pow(ndv, _FresnelPower);
                float wispMask = smoothstep(0.09, 0.76, softEdge * (0.72 + 0.56 * micro));

                // Organic dissolve erosion as IN.color.a drops toward 0 (wisps evaporate instead of ghostly sphere!)
                float lifeAlpha = IN.color.a;
                float dissolve  = smoothstep(1.0 - lifeAlpha * 1.35, 1.12 - lifeAlpha * 0.85, micro * 0.55 + softEdge * 0.75);
                float alpha     = saturate(lifeAlpha * wispMask * lerp(0.55, 1.0, dissolve));

                // 3. URP Scene Depth soft fade -> glues ground-hugging mounds into dirt with ZERO sharp line!
                if (_SoftFade > 0.001)
                {
                    float2 screenUV = GetNormalizedScreenSpaceUV(IN.positionCS);
                    float rawDepth  = SampleSceneDepth(screenUV);
                    float sceneEyeZ = LinearEyeDepth(rawDepth, _ZBufferParams);
                    float depthFade = saturate((sceneEyeZ - IN.eyeZ) / _SoftFade);
                    alpha *= depthFade;
                }

                return half4(finalRGB, (half)alpha);
            }
            ENDHLSL
        }
    }
    FallBack "Universal Render Pipeline/Particles/Unlit"
}
