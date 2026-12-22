Shader "M101Howitzer/RaymarchedPlume3D"
{
    Properties
    {
        _VolumeNoise("Perlin-Worley 3D Noise", 3D) = "" {}
        _Age("Elapsed Age (s)", Float) = 0.0
        _Duration("Total Duration (s)", Float) = 8.5
        _DensityMul("Density Multiplier", Float) = 5.5
        _ShadowStrength("Sun Self-Shadow Strength", Float) = 2.4
        _WindScale("Wind XYZ + Scale W", Vector) = (1.75, 0.0, 0.55, 1.0)
        _Params("X=Mode(0:HE,1:VT,2:Muzzle,3:Dust) Y=Delay Z=Seed W=BoreZ", Vector) = (0, 0, 0, -0.45)
        _ColorCore("Core Gas / Dirt Color", Color) = (0.35, 0.37, 0.41, 1.0)
        _ColorCrown("Sunlit Crown Cloud Color", Color) = (0.90, 0.89, 0.85, 1.0)
        _ColorDust("Ground Dirt Skirt Color", Color) = (0.68, 0.61, 0.51, 1.0)
        _FlashColor("Internal Fireball HDR Color", Color) = (5.2, 2.2, 0.55, 1.0)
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
            Name "RaymarchedPlume3DForward"
            Tags { "LightMode" = "UniversalForward" }

            // Premultiplied volumetric radiative transfer: C_out = accumLight + C_bg * transmittance
            // Cull Front + ZTest Always ensures the volume NEVER vanishes when the camera enters the box,
            // while URP Scene Depth clips rays accurately against ground, bunkers, and the 105mm steel barrel!
            Blend One OneMinusSrcAlpha
            ZWrite Off
            ZTest Always
            Cull Front

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            TEXTURE3D(_VolumeNoise);
            SAMPLER(sampler_VolumeNoise);

            CBUFFER_START(UnityPerMaterial)
                float  _Age;
                float  _Duration;
                float  _DensityMul;
                float  _ShadowStrength;
                float4 _WindScale;
                float4 _Params;
                half4  _ColorCore;
                half4  _ColorCrown;
                half4  _ColorDust;
                half4  _FlashColor;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 posOS      : TEXCOORD0;
                float3 posWS      : TEXCOORD1;
                float3 camPosOS   : TEXCOORD2;
            };

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                OUT.posOS      = IN.positionOS.xyz;
                OUT.posWS      = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.positionCS = TransformWorldToHClip(OUT.posWS);
                OUT.camPosOS   = TransformWorldToObject(_WorldSpaceCameraPos);
                return OUT;
            }

            // Smooth polynomial minimum (Metaball blending — fuses dirt skirt, stem & mushroom cap into ONE unbroken volume!)
            float smin(float a, float b, float k)
            {
                float h = saturate(0.5 + 0.5 * (b - a) / max(0.0001, k));
                return lerp(b, a, h) - k * h * (1.0 - h);
            }

            float sdCapsuleY(float3 p, float y0, float y1, float r0, float r1)
            {
                float t = saturate((p.y - y0) / max(0.001, y1 - y0));
                float r = lerp(r0, r1, t);
                float3 q = p - float3(0.0, lerp(y0, y1, t), 0.0);
                return length(q) - r;
            }

            float sdCapsuleZ(float3 p, float z0, float z1, float r0, float r1)
            {
                float t = saturate((p.z - z0) / max(0.001, z1 - z0));
                float r = lerp(r0, r1, t);
                float3 q = p - float3(0.0, 0.0, lerp(z0, z1, t));
                return length(q) - r;
            }

            float sdTorusY(float3 p, float majorR, float minorR)
            {
                float2 q = float2(length(p.xz) - majorR, p.y);
                return length(q) - minorR;
            }

            float sdTorusZ(float3 p, float majorR, float minorR)
            {
                float2 q = float2(length(p.xy) - majorR, p.z);
                return length(q) - minorR;
            }

            float sdSegmentTapered(float3 p, float3 a, float3 b, float ra, float rb, out float segT)
            {
                float3 pa = p - a;
                float3 ba = b - a;
                segT = saturate(dot(pa, ba) / max(1e-5, dot(ba, ba)));
                return length(pa - ba * segT) - lerp(ra, rb, segT);
            }

            // Interleaved Gradient Noise (eliminates 100% of raymarch slice banding!)
            float IGN(float2 pixelPos)
            {
                return frac(52.9829189 * frac(dot(pixelPos, float2(0.06711056, 0.00583715))));
            }

            // Hardware-accelerated 3-octave Perlin-Worley 3D billow sampling (smooth plump billows, zero Swiss-cheese holes!)
            float SampleBillowNoise(float3 uvw, out float fineWisp)
            {
                half4 n0 = SAMPLE_TEXTURE3D_LOD(_VolumeNoise, sampler_VolumeNoise, uvw, 0);
                half4 n1 = SAMPLE_TEXTURE3D_LOD(_VolumeNoise, sampler_VolumeNoise, uvw * 2.13 + float3(0.37, 0.61, 0.19), 0);
                half4 n2 = SAMPLE_TEXTURE3D_LOD(_VolumeNoise, sampler_VolumeNoise, uvw * 4.15 + float3(0.71, 0.13, 0.53), 0);
                fineWisp = n1.g * 0.55 + n2.g * 0.25 + n0.b * 0.20;
                return n0.r * 0.62 + n1.r * 0.28 + n2.r * 0.10;
            }

            // Ultra-fast 1-octave shadow-only sampling (cuts shadow-march texture fetches by 3x!)
            float SampleBillowShadow(float3 uvw)
            {
                return SAMPLE_TEXTURE3D_LOD(_VolumeNoise, sampler_VolumeNoise, uvw, 0).r;
            }

            // Evaluates unified continuous 3D smoke density + local color + internal flash glow at object-space point p in [-0.5, 0.5]^3
            void EvaluateVolume(
                float3 p,
                float3 windOS,
                float3 upOS,
                bool isShadowPass,
                out float density,
                out half3 albedo,
                out half3 emission)
            {
                density  = 0.0;
                albedo   = _ColorCrown.rgb;
                emission = half3(0, 0, 0);

                float mode    = _Params.x;
                float isDelay = _Params.y;
                float seed    = _Params.z;
                float age     = max(0.001, _Age);
                float u       = saturate(age / max(0.2, _Duration));
                float3 seedOff = float3(seed * 0.173, seed * 0.291, seed * 0.417);

                // Smooth fade-out at box outer boundaries so volume NEVER clips visibly against box walls
                float3 edgeDist = 0.5 - abs(p);
                float boxFade = smoothstep(0.0, 0.075, min(min(edgeDist.x, edgeDist.y), edgeDist.z));
                if (boxFade <= 0.001) return;

                // =========================================================================
                // MODE 0 & 1: MASSIVE CONTINUOUSLY-EXPANDING ASYMMETRIC 105mm HE CLOUD
                // (Smooth-Min fused multi-lobe K105A1 cloud bank — grows 10x+ from impact!)
                // =========================================================================
                if (mode < 1.5)
                {
                    bool isAirburst = (mode > 0.5);
                    float h = p.y + 0.5; // 0 (ground) -> 1 (top of 44..50m box)

                    // VIOLENT EXPLOSIVE SNAP-OUT curve (War Thunder instant detonation punch!):
                    // 0.00 -> 0.12s: instant violent blast snap (60%+ full size!)
                    // 0.12 -> 0.55s: rapid surging expansion -> 0.55 -> 9.5s: progressively slower lazy drift!
                    float snapBlast  = 1.0 - exp(-age * 18.0);
                    float surgeFast  = 1.0 - exp(-age * 4.5);
                    float driftSlow  = 1.0 - exp(-age * 0.45);
                    float growFactor = 0.56 * snapBlast + 0.28 * surgeFast + 0.16 * driftSlow;

                    // Atmospheric Altitude Wind Shear: low ground skirt anchors to crater while upper billowing bank leans downwind!
                    float shearAmt = isAirburst ? (0.35 + h * 0.55) : pow(saturate(h), 1.25);
                    float3 q = p;
                    q.xz -= windOS.xz * (shearAmt * age * 0.34);

                    // Per-shot asymmetric lobe orientation from seed (breaks fake nuclear-lollipop symmetry!)
                    float a0 = seed * 2.39996;
                    float2 d1 = float2(cos(a0),        sin(a0));
                    float2 d2 = float2(cos(a0 + 2.15), sin(a0 + 2.15));
                    float2 d3 = float2(cos(a0 + 4.25), sin(a0 + 4.25));
                    float2 d4 = float2(cos(a0 + 1.10), sin(a0 + 1.10));

                    float dShape;
                    float capY;
                    float capR;
                    float dirtWeight = 0.0;

                    if (!isAirburst)
                    {
                        // 1) Ground-Hugging Shock Dust Skirt (explodes outward VIOLENTLY in 0.15s, then settles & clears first!)
                        float skirtSettle = 1.0 - smoothstep(0.18, 0.68, u) * 0.72;
                        float skirtR = 0.085 + 0.235 * snapBlast + 0.105 * surgeFast + 0.045 * driftSlow;
                        float skirtH = (0.045 + 0.065 * surgeFast + 0.020 * driftSlow) * skirtSettle;
                        float3 pSkirt = float3(q.x, (h - skirtH * 0.45) * 2.40, q.z);
                        float dSkirt = length(pSkirt) - skirtR + (1.0 - skirtSettle) * 0.10;

                        // 2) War Thunder Signature "Soil Geyser" Fountain:
                        //    Rockets VIOLENTLY STRAIGHT UP in 0.15s, then collapses heavily back down under gravity!
                        float geyserPeak = isDelay > 0.5 ? 0.68 : 0.48;
                        float geyserUp   = 1.0 - exp(-age * 16.0);
                        float geyserFall = 1.0 - smoothstep(0.24, 1.85, age);
                        float geyserH    = geyserPeak * geyserUp * (0.25 + 0.75 * geyserFall);
                        float geyserVis  = 1.0 - smoothstep(1.15, 2.05, age);
                        float dGeyser = 9.0;
                        if (geyserH > 0.02 && geyserVis > 0.01)
                        {
                            float gRadBot = (isDelay > 0.5 ? 0.072 : 0.095) * (0.75 + 0.45 * snapBlast);
                            float gRadTop = (isDelay > 0.5 ? 0.036 : 0.052) * geyserVis;
                            float3 pg = float3(q.x - d1.x * h * 0.04, h, q.z - d1.y * h * 0.04);
                            dGeyser = sdCapsuleY(pg, 0.015, geyserH, gRadBot, gRadTop);
                        }

                        // 3) Rising Asymmetric Multi-Lobe Main Smoke Cloud Mass (explosive pop -> lifts off crater as bottom clears!)
                        float maxH = isDelay > 0.5 ? 0.66 : 0.52;
                        float baseLift = 0.22 * smoothstep(0.20, 0.94, u);
                        capY = 0.09 + maxH * (0.52 * snapBlast + 0.30 * surgeFast + 0.18 * driftSlow) + baseLift * 0.35;
                        capR = (isDelay > 0.5 ? 0.080 : 0.095) + (isDelay > 0.5 ? 0.145 : 0.195) * growFactor;

                        float baseR = (isDelay > 0.5 ? 0.068 : 0.088) + 0.105 * growFactor;
                        float dCore = sdCapsuleY(float3(q.x, h, q.z), 0.018 + baseLift, capY, baseR, capR * 0.88);

                        // 4 Asymmetric Billowing Surge Lobes blasting outward & upward immediately!
                        float spread = (isDelay > 0.5 ? 0.120 : 0.190) * growFactor;
                        float rLobe1 = 0.058 + 0.132 * growFactor;
                        float rLobe2 = 0.054 + 0.122 * growFactor;
                        float rLobe3 = 0.050 + 0.115 * growFactor;
                        float rLobe4 = 0.048 + 0.105 * growFactor;

                        float dL1 = length(float3(q.x - d1.x * spread * 0.92, (h - capY * 0.96) * 1.08, q.z - d1.y * spread * 0.92)) - rLobe1;
                        float dL2 = length(float3(q.x - d2.x * spread * 1.08, (h - capY * 0.74) * 1.14, q.z - d2.y * spread * 1.08)) - rLobe2;
                        float dL3 = length(float3(q.x - d3.x * spread * 0.85, (h - capY * 0.58) * 1.20, q.z - d3.y * spread * 0.85)) - rLobe3;
                        float dL4 = length(float3(q.x - d4.x * spread * 0.55, (h - capY * 1.14) * 1.05, q.z - d4.y * spread * 0.55)) - rLobe4;

                        // Fuse smoke lobes + dirt skirt + collapsing soil geyser seamlessly via Smooth-Min!
                        float dLobes = smin(smin(dL1, dL2, 0.12), smin(dL3, dL4, 0.12), 0.12);
                        dShape = smin(smin(dCore, dLobes, 0.13), dSkirt, 0.11);
                        if (dGeyser < 1.0) dShape = smin(dShape, dGeyser, 0.065);

                        // Dark rich War Thunder soil coloring on geyser fountain & ground skirt
                        float skirtFade  = 1.0 - smoothstep(0.05, 0.25 + 0.06 * driftSlow, h);
                        float geyserSoil = smoothstep(0.06, -0.02, dGeyser) * geyserVis;
                        float coreSoil   = (1.0 - smoothstep(0.06, 0.22, length(q.xz))) * (1.0 - smoothstep(capY * 0.50, capY * 1.00, h));
                        dirtWeight = saturate(max(max(skirtFade, geyserSoil), coreSoil * (isDelay > 0.5 ? 0.95 : 0.72)));
                    }
                    else
                    {
                        // VT Proximity Airburst: violent instant burst cloud suspended mid-air
                        capY = 0.42 + 0.18 * driftSlow;
                        capR = 0.09 + 0.23 * growFactor;
                        float spread = 0.16 * growFactor;
                        float dMain = length(float3(q.x, (h - capY) * 1.05, q.z)) - capR;
                        float dA1   = length(float3(q.x - d1.x * spread, h - (capY + 0.04 * growFactor), q.z - d1.y * spread)) - capR * 0.72;
                        float dA2   = length(float3(q.x - d2.x * spread, h - (capY - 0.03 * growFactor), q.z - d2.y * spread)) - capR * 0.68;
                        dShape = smin(dMain, smin(dA1, dA2, 0.11), 0.12);
                        dirtWeight = 0.0;
                    }

                    // Early skip outside outer billow margin
                    if (dShape > 0.22) return;

                    // Exact analytical integral of violent exponentially-decaying blast velocity:
                    // -> Blasts violently upward & radially outward in 0.00..0.25s, braking sharply into slow rolling drift!
                    float radDist   = length(q.xz);
                    float2 radDir   = radDist > 0.001 ? (q.xz / radDist) : float2(1.0, 0.0);
                    float upScroll  = 2.10 * (1.0 - exp(-age * 7.5)) + age * 0.10;
                    float radScroll = 1.45 * (1.0 - exp(-age * 9.5)) + age * 0.03;
                    float lowMask   = 1.0 - smoothstep(0.03, 0.36, h);

                    float dr = radDist - capR * 0.75;
                    float dy = h - capY * 0.85;
                    float invTor = 1.0 / (dr * dr + dy * dy + 0.055);
                    float rollAmt = 1.25 * (1.0 - exp(-age * 4.8)) + age * 0.04;
                    float3 advect = float3(radDir.x * (dy * invTor + 0.32), -dr * invTor, radDir.y * (dy * invTor + 0.32)) * rollAmt;

                    // Eulerian advection: subtracting +radDir & +Y makes lower dust blast outward & smoke rocket upward -> slow down!
                    float noiseScale = lerp(2.45, 1.85, growFactor);
                    float3 flowAdvect = float3(radDir.x * radScroll * lowMask, upScroll, radDir.y * radScroll * lowMask);
                    float3 noiseCoord = (q - advect * 0.28) * noiseScale + seedOff - flowAdvect;
                    float fineWisp = 0.5;
                    float billow = isShadowPass ? SampleBillowShadow(noiseCoord) : SampleBillowNoise(noiseCoord, fineWisp);

                    // Solid plump explosive billows on impact -> softens into wispy entrained cauliflower clouds as it slows!
                    float carveStrength = lerp(0.075, 0.185, growFactor);
                    float signedDens = -dShape - (1.0 - billow) * carveStrength;

                    // Realistic BOTTOM-TO-TOP clearing wave + height-graded air-entrainment thinning
                    float bottomClear = 0.0;
                    if (!isAirburst)
                    {
                        float clearFront = smoothstep(0.14, 0.92, u) * 0.86;
                        bottomClear = (1.0 - smoothstep(clearFront - 0.28, clearFront + 0.14, h)) * smoothstep(0.12, 0.32, u);
                    }
                    float airThin = lerp(1.0, 0.56, smoothstep(0.18, 0.82, h) * smoothstep(0.08, 0.72, u));
                    float localDissolve = saturate(smoothstep(0.28, 1.0, u) * 0.56 + bottomClear * 0.82);
                    float dissolve = localDissolve * (0.13 + (1.0 - fineWisp) * 0.20);
                    // Smooth raymarch-friendly density edge (eliminates stipple holes without TAA!)
                    float edgeSoft = lerp(0.075, 0.145, smoothstep(0.0, 0.22, u));
                    float rawDens = smoothstep(dissolve, dissolve + edgeSoft, signedDens);

                    // ZERO soft fade-in on frame 0! Instant 100% dense violent blast core -> softens & clears bottom-up!
                    float earlyPunchDens = lerp(2.10, 1.0, smoothstep(0.0, 0.48, age));
                    float lifeEnv    = 1.0 - smoothstep(0.78, 1.0, u);
                    float bottomFade = 1.0 - bottomClear * 0.82;
                    density = rawDens * lifeEnv * bottomFade * airThin * earlyPunchDens * boxFade * _DensityMul;
                    if (density <= 0.001 || isShadowPass) return;

                    // Photo-matched K105A1 / War Thunder palette: rich earthy brown-tan skirt -> charcoal-slate core -> warm grey-cream crown!
                    float coreDist = length(float3(q.x, h - (isAirburst ? capY : 0.14), q.z));
                    float coreGasW = (1.0 - smoothstep(0.04, 0.30, coreDist)) * (1.0 - smoothstep(0.15, 0.78, u));
                    half3 smokeCol = lerp(_ColorCrown.rgb, _ColorCore.rgb, (half)saturate(coreGasW * 0.92 + (1.0 - billow) * 0.44));
                    albedo = lerp(smokeCol, _ColorDust.rgb, (half)(dirtWeight * (isDelay > 0.5 ? 0.96 : 0.88)));

                    // War Thunder Photometric Blackbody Fireball Core (0.00 -> 0.42s):
                    // Blinding white-yellow core -> violent orange fire tongues -> crimson embers choked out by soot!
                    float flashDur = isDelay > 0.5 ? 0.20 : 0.42;
                    if (age < flashDur)
                    {
                        float fTime = 1.0 - age / flashDur;
                        float fRad  = 0.06 + 0.14 * (1.0 - exp(-age * 11.0));
                        float fDist = length(float3(q.x, (h - (isAirburst ? capY : 0.085)) * 1.15, q.z));
                        float heat  = saturate(1.0 - fDist / max(0.02, fRad)) * fTime;
                        // Carve fire tongues through turbulent Perlin-Worley crevices so smoke actively swallows the fire!
                        float fireTemp = saturate(heat * (0.55 + billow * 0.85 + fineWisp * 0.35) - (1.0 - fTime) * 0.32);
                        if (fireTemp > 0.02)
                        {
                            // Physical blackbody ramp: deep crimson -> fierce orange -> incandescent white-gold!
                            half3 bbCrimson = half3(1.8h, 0.22h, 0.02h);
                            half3 bbOrange  = half3(5.4h, 1.85h, 0.18h);
                            half3 bbWhite   = half3(10.5h, 8.2h, 4.4h);
                            half3 bbCol = fireTemp < 0.5
                                ? lerp(bbCrimson, bbOrange, (half)(fireTemp * 2.0))
                                : lerp(bbOrange, bbWhite, (half)((fireTemp - 0.5) * 2.0));
                            emission = bbCol * (half)(smoothstep(0.02, 0.45, fireTemp) * fTime);
                        }
                    }
                }
                // =========================================================================
                // MODE 2: SEAMLESS 3D MUZZLE BORE BLAST JET & TOROIDAL SMOKE RING
                // =========================================================================
                else if (mode < 2.5)
                {
                    // Local +Z = barrel firing axis, bore mouth sits at z = boreZ (~ -0.45)
                    float boreZ = _Params.w;
                    float zFromBore = p.z - boreZ; // 0 at steel bore lip, <0 inside hollow bore, >0 forward!
                    if (zFromBore < -0.05) return;

                    float punchFast = 1.0 - exp(-age * 9.5);
                    float punchRing = 1.0 - exp(-age * 5.0);
                    float swell     = sqrt(u);

                    // Pure coaxial bore blast + gentle skyward buoyancy only (NO premature muzzle wind drift!)
                    float3 q = p;
                    q -= upOS * ((0.065 * age + 0.035 * u) * smoothstep(0.08, 0.45, zFromBore));
                    float zq = q.z - boreZ;

                    // 1) Inside-bore high-pressure jet erupting straight out of 105mm mouth
                    float jetLen = 0.08 + 0.66 * punchFast + 0.14 * swell;
                    float rBore  = 0.018; // Exact 105mm steel bore radius inside box scale!
                    float rTip   = 0.055 + 0.165 * punchRing + 0.095 * swell;
                    float dJet   = sdCapsuleZ(float3(q.x, q.y, zq), -0.02, jetLen, rBore, rTip);

                    // 2) Pressurized Muzzle-Exit Toroidal Smoke Ring curling around the barrel axis
                    float ringZ = 0.05 + 0.46 * punchRing + 0.14 * swell;
                    float ringR = 0.03 + 0.175 * punchRing + 0.085 * swell;
                    float dRing = sdTorusZ(float3(q.x, q.y, zq - ringZ), ringR, 0.048 + 0.065 * swell);

                    float dShape = smin(dJet, dRing, 0.12);
                    if (dShape > 0.18) return;

                    // Axial toroidal rollover advection along barrel axis
                    float radD = length(q.xy);
                    float2 rDir = radD > 0.001 ? (q.xy / radD) : float2(1.0, 0.0);
                    float dr = radD - ringR;
                    float dz = zq - ringZ;
                    float invT = 1.0 / (dr * dr + dz * dz + 0.03);
                    float3 adv = float3(rDir.x * dz * invT, rDir.y * dz * invT, -dr * invT) * (min(age, 1.5) * 0.12);

                    float3 noiseCoord = (q - adv * 0.30) * 2.25 + seedOff - float3(0.0, age * 0.28, age * 0.55);
                    float fineWisp = 0.5;
                    float billow = isShadowPass ? SampleBillowShadow(noiseCoord) : SampleBillowNoise(noiseCoord, fineWisp);

                    float carve = lerp(0.09, 0.18, swell);
                    float signedDens = -dShape - (1.0 - billow) * carve;
                    float dissolve = smoothstep(0.22, 1.0, u) * (0.11 + (1.0 - fineWisp) * 0.14);
                    float rawDens = smoothstep(dissolve, dissolve + 0.09, signedDens);

                    float lifeEnv = smoothstep(0.0, 0.015, u) * (1.0 - smoothstep(0.68, 1.0, u));
                    density = rawDens * lifeEnv * boxFade * _DensityMul;
                    if (density <= 0.001 || isShadowPass) return;

                    // Translucent warm grey-brown muzzle propellant smoke (K105A1 Photo #1!)
                    albedo = lerp(_ColorCore.rgb, _ColorCrown.rgb, (half)saturate(billow * 0.72 + u * 0.35));

                    // Brief supersonic muzzle-exit flame glow inside the emerging bore jet (0..0.11s)
                    if (age < 0.11)
                    {
                        float fTime = 1.0 - age / 0.11;
                        fTime *= fTime;
                        float fDist = length(float3(q.x * 2.4, q.y * 2.4, max(0.0, zq - 0.06)));
                        float fAtten = exp(-fDist * 11.5);
                        emission = _FlashColor.rgb * (half)(fTime * fAtten * 1.25);
                    }
                }
                // =========================================================================
                // MODE 3: GROUND-HUGGING MUZZLE BLAST DUST BLANKET (no muzzle wind drift)
                // =========================================================================
                else if (mode < 3.5)
                {
                    float h = p.y + 0.5;
                    float punch = 1.0 - exp(-age * 6.5);
                    float swell = sqrt(u);

                    float3 q = p;
                    float rOuter = 0.08 + 0.34 * punch + 0.08 * swell;
                    float dRing  = sdTorusY(float3(q.x, (h - 0.14) * 2.2, q.z), rOuter * 0.68, 0.11 + 0.04 * swell);
                    float dCore  = length(float3(q.x, (h - 0.10) * 3.0, q.z)) - rOuter * 0.85;
                    float dShape = smin(dRing, dCore, 0.10);
                    if (dShape > 0.16) return;

                    float3 noiseCoord = q * 2.4 + seedOff - float3(0.0, age * 0.25, 0.0);
                    float fineWisp = 0.5;
                    float billow = isShadowPass ? SampleBillowShadow(noiseCoord) : SampleBillowNoise(noiseCoord, fineWisp);

                    float signedDens = -dShape - (1.0 - billow) * 0.15;
                    float dissolve = smoothstep(0.25, 1.0, u) * (0.12 + (1.0 - fineWisp) * 0.15);
                    float rawDens = smoothstep(dissolve, dissolve + 0.10, signedDens);
                    float lifeEnv = smoothstep(0.0, 0.025, u) * (1.0 - smoothstep(0.65, 1.0, u));
                    density = rawDens * lifeEnv * boxFade * _DensityMul;
                    if (density <= 0.001 || isShadowPass) return;
                    albedo = lerp(_ColorDust.rgb, _ColorCrown.rgb, (half)(billow * 0.45));
                }
                // =========================================================================
                // MODE 4: CONTINUOUS 3D VOLUMETRIC "SIGH / EXHALE" BORE & BREECH WISP TUBE
                // (ZERO separate bubbles! Laminar exit from 105mm bore -> silky upward S-curve!)
                // =========================================================================
                else
                {
                    // In Mode 4 (world-aligned cube): _WindScale.xyz = boreStartOS, _FlashColor.xyz = boreExitDirWS
                    float3 boreStart = _WindScale.xyz;
                    float3 boreFwd   = normalize(_FlashColor.xyz + float3(0.0, 0.0, 1e-5));
                    float3 sideDir   = normalize(cross(float3(0.0, 1.0, 0.0), boreFwd + float3(0.001, 0.0, 0.002)));

                    // Breathing exhale growth: smoothly emerges from bore over 0..1.4s, detaches gently at end!
                    float headReach  = smoothstep(0.0, 1.0, saturate(age * 0.72));
                    float tailDetach = smoothstep(0.54, 0.96, u);
                    float fwdSpan    = 0.27 * headReach;
                    float riseSpan   = 0.56 * pow(headReach, 1.12);

                    // 5 smooth control points along the curved laminar->buoyant exhale centerline
                    float3 c0 = boreStart;
                    float3 c1 = boreStart + boreFwd * (fwdSpan * 0.36) + float3(0.0, riseSpan * 0.08, 0.0)
                                + sideDir * (sin(1.25 - age * 2.0 + seed) * 0.006);
                    float3 c2 = boreStart + boreFwd * (fwdSpan * 0.68) + float3(0.0, riseSpan * 0.29, 0.0)
                                + sideDir * (sin(2.50 - age * 2.0 + seed) * 0.015);
                    float3 c3 = boreStart + boreFwd * (fwdSpan * 0.89) + float3(0.0, riseSpan * 0.61, 0.0)
                                + sideDir * (sin(3.75 - age * 2.0 + seed) * 0.025);
                    float3 c4 = boreStart + boreFwd * (fwdSpan * 1.00) + float3(0.0, riseSpan * 1.00, 0.0)
                                + sideDir * (sin(5.00 - age * 2.0 + seed) * 0.036);

                    float t0, t1, t2, t3;
                    float d0 = sdSegmentTapered(p, c0, c1, 0.017, 0.036, t0);
                    float d1 = sdSegmentTapered(p, c1, c2, 0.036, 0.068, t1);
                    float d2 = sdSegmentTapered(p, c2, c3, 0.068, 0.104, t2);
                    float d3 = sdSegmentTapered(p, c3, c4, 0.104, 0.136, t3);

                    float dTube = d0;
                    float sNear = t0 * 0.25;
                    if (d1 < dTube) { dTube = d1; sNear = 0.25 + t1 * 0.25; }
                    if (d2 < dTube) { dTube = d2; sNear = 0.50 + t2 * 0.25; }
                    if (d3 < dTube) { dTube = d3; sNear = 0.75 + t3 * 0.25; }

                    if (dTube > 0.12) return;

                    // Laminar glassy flow right at the steel bore lip -> feathery silk curl noise along rising tail!
                    float3 noiseCoord = (p - boreStart) * 2.95 + seedOff - boreFwd * (age * 0.32) - float3(0.0, age * 0.44, 0.0);
                    float fineWisp = 0.5;
                    float billow = isShadowPass ? SampleBillowShadow(noiseCoord) : SampleBillowNoise(noiseCoord, fineWisp);

                    float carve = lerp(0.012, 0.115, pow(sNear, 0.85));
                    float signedDens = -dTube - (1.0 - billow) * carve;

                    // Smooth wispy transparency along the sigh + gentle detachment from bore mouth at end of breath
                    float baseEnv = smoothstep(tailDetach * 0.72, tailDetach * 0.72 + 0.18, sNear);
                    float tipEnv  = 1.0 - smoothstep(0.58, 1.0, sNear);
                    float lifeEnv = smoothstep(0.0, 0.06, u) * (1.0 - smoothstep(0.66, 1.0, u));
                    float softW   = lerp(0.022, 0.095, sNear);
                    float rawDens = smoothstep(0.0, softW, signedDens);

                    // Translucent airy exhale density (delicate breath, never a heavy solid cylinder!)
                    density = rawDens * baseEnv * tipEnv * lifeEnv * lerp(1.0, 0.45, sNear) * boxFade * _DensityMul;
                    if (density <= 0.001 || isShadowPass) return;
                    albedo = lerp(_ColorCore.rgb, _ColorCrown.rgb, (half)saturate(billow * 0.65 + sNear * 0.45));
                }
            }

            half4 frag(Varyings IN) : SV_Target
            {
                // 1. Exact Object-Space Ray vs Unit Bounding Cube [-0.5, +0.5]^3
                float3 rayVecOS = IN.posOS - IN.camPosOS;
                float  rayLenOS = length(rayVecOS);
                if (rayLenOS < 1e-5) return half4(0, 0, 0, 0);
                float3 rayDirOS = rayVecOS / rayLenOS;

                float3 safeDir = float3(
                    abs(rayDirOS.x) < 1e-5 ? (rayDirOS.x >= 0.0 ? 1e-5 : -1e-5) : rayDirOS.x,
                    abs(rayDirOS.y) < 1e-5 ? (rayDirOS.y >= 0.0 ? 1e-5 : -1e-5) : rayDirOS.y,
                    abs(rayDirOS.z) < 1e-5 ? (rayDirOS.z >= 0.0 ? 1e-5 : -1e-5) : rayDirOS.z);
                float3 invDir = 1.0 / safeDir;
                float3 t0 = (-0.5 - IN.camPosOS) * invDir;
                float3 t1 = ( 0.5 - IN.camPosOS) * invDir;
                float3 tmin = min(t0, t1);
                float3 tmax = max(t0, t1);

                float tNear  = max(max(tmin.x, tmin.y), tmin.z);
                float tFar   = min(min(tmax.x, tmax.y), tmax.z);
                float tStart = max(0.0, tNear);

                // 2. Exact URP Scene Depth Clipping (glues smoke cleanly into terrain, bunkers & 105mm steel barrel!)
                float2 screenUV  = GetNormalizedScreenSpaceUV(IN.positionCS);
                float  rawDepth  = SampleSceneDepth(screenUV);
                float  sceneEyeZ = LinearEyeDepth(rawDepth, _ZBufferParams);

                float  fragDistWS = length(IN.posWS - _WorldSpaceCameraPos);
                float  fragEyeZ   = max(0.001, -TransformWorldToView(IN.posWS).z);
                float  cosTheta   = fragEyeZ / max(0.001, fragDistWS);
                float  sceneDistWS = sceneEyeZ / max(0.001, cosTheta);

                float  worldPerUnitT = length(mul((float3x3)GetObjectToWorldMatrix(), rayDirOS));
                float  tScene = sceneDistWS / max(0.0001, worldPerUnitT);
                float  tEnd   = min(tFar, tScene);

                float marchDist = tEnd - tStart;
                if (marchDist <= 0.001) return half4(0, 0, 0, 0);

                // 3. Real-time URP Sunlight & Wind Vectors transformed into Object Space
                Light mainLight = GetMainLight();
                float3 lightDirWS = normalize(mainLight.direction);
                float3 lightDirOS = normalize(TransformWorldToObjectDir(lightDirWS));
                float3 upOS       = normalize(TransformWorldToObjectDir(float3(0.0, 1.0, 0.0)));
                float3 windOS     = mul((float3x3)GetWorldToObjectMatrix(), _WindScale.xyz);
                float3 rayDirWS   = normalize(IN.posWS - _WorldSpaceCameraPos);

                // Physically balanced sunlight + cool shadow bounce (prevents bleached snow-white overexposure!)
                float cosSun = dot(rayDirWS, lightDirWS);
                float hgPhase = lerp(0.84, 1.14, pow(saturate(cosSun * 0.5 + 0.5), 3.0));
                half3 sunColor = half3(0.92h, 0.88h, 0.81h);
                half3 skyColor = half3(0.22h, 0.25h, 0.30h); // Deep cool shadow floor -> crisp War Thunder / K105A1 volume contrast!

                // 4. Smooth Uniform Volumetric Raymarch (44 close -> 32 far) + Golden-Ratio Temporal Jitter for URP TAA!
                //    URP TAA accumulates ~8 frames of golden-ratio jittered samples -> silky film-grade smoke with zero stipple!
                float camDistWS = length(TransformObjectToWorld(float3(0.0, 0.0, 0.0)) - _WorldSpaceCameraPos);
                int   stepCount = (int)round(lerp(44.0, 32.0, saturate((camDistWS - 30.0) / 140.0)));
                float stepSize  = marchDist / (float)stepCount;
                float tempSeed  = frac(_Time.y * 61.80339887);
                float jitter    = frac(IGN(IN.positionCS.xy) + tempSeed) * 0.85;
                float t         = tStart + jitter * stepSize;

                float3 accumLight    = float3(0.0, 0.0, 0.0);
                float  transmittance = 1.0;

                [loop]
                for (int i = 0; i < 44; i++)
                {
                    if (i >= stepCount || t >= tEnd) break;
                    float3 p = IN.camPosOS + rayDirOS * t;

                    float dens;
                    half3 albedo;
                    half3 emission;
                    EvaluateVolume(p, windOS, upOS, false, dens, albedo, emission);

                    if (dens > 0.004)
                    {
                        // Soft intersection fade right against solid terrain/barrel geometry
                        float depthSoft = saturate((tScene - t) / 0.035);
                        dens *= depthSoft;

                        // Fast 2-Step 1-Octave Directional Sun Optical-Depth Shadow March (rich volumetric self-shadowing!)
                        float shadowDens = 0.0;
                        float3 sp1 = p + lightDirOS * 0.055;
                        if (all(abs(sp1) < 0.495))
                        {
                            float sd; half3 sa; half3 se;
                            EvaluateVolume(sp1, windOS, upOS, true, sd, sa, se);
                            shadowDens += sd * 0.125;
                        }
                        float3 sp2 = p + lightDirOS * 0.145;
                        if (all(abs(sp2) < 0.495))
                        {
                            float sd; half3 sa; half3 se;
                            EvaluateVolume(sp2, windOS, upOS, true, sd, sa, se);
                            shadowDens += sd * 0.175;
                        }

                        // Beer-Lambert attenuation + Powder multi-scattering + Vertical sky-hemisphere bounce!
                        float sunTrans = exp(-shadowDens * _ShadowStrength);
                        float powder   = 1.0 - 0.32 * exp(-dens * 1.4);
                        float upHem    = saturate((p.y + 0.5) * 0.85 + 0.20);

                        half3 directLight  = sunColor * (half)(sunTrans * hgPhase * powder);
                        half3 ambientLight = skyColor * (half)lerp(0.62, 1.08, upHem);
                        half3 litSample    = albedo * (directLight + ambientLight) + emission;

                        // Energy-conserving volumetric step integration
                        float stepExtinction = dens * stepSize * 3.4;
                        float stepTrans      = exp(-stepExtinction);
                        accumLight          += transmittance * (1.0 - stepTrans) * litSample;
                        transmittance       *= stepTrans;

                        // Early ray termination once cloud becomes opaque
                        if (transmittance < 0.02)
                        {
                            transmittance = 0.0;
                            break;
                        }
                    }

                    t += stepSize;
                }

                float finalAlpha = saturate(1.0 - transmittance);
                if (finalAlpha < 0.004) return half4(0, 0, 0, 0);
                return half4((half3)accumLight, (half)finalAlpha);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
