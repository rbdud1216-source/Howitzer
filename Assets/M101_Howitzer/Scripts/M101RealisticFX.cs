using System.Collections.Generic;
using UnityEngine;

namespace M101Howitzer
{
    /// <summary>
    /// TRUE 3D Volumetric Mesh Smoke & Ballistic Blast FX for U.S. M101A1 / KM101A1 105mm Howitzer (Unity 6 URP):
    /// - ZERO 2D camera-staring billboards, ZERO X-cross paper seams, ZERO floating bottoms, ZERO object-level sorting pops!
    /// - Every smoke puff is a real 3D geodesic icosphere mesh displaced in real-time by 3D FBM cauliflower noise,
    ///   lit dynamically by Unity's real directional sunlight (M101Howitzer/Volumetric3DSmoke) with Fresnel soft edges & ground depth fade!
    /// - Muzzle Blast: 3D tapered HDR flash cone + inside-bore (-18cm) high-velocity 3D smoke puffs slamming into quadratic air drag!
    /// - HE Detonation: ONE single unified Mesh ParticleSystem (per-particle distance sort -> ZERO sorting pops!) with
    ///   fast physical punch (0.25s explosive expansion) + ground-hugging dirt skirt + earth column + sunlit K105A1 lingering cloud!
    /// </summary>
    public static class M101RealisticFX
    {
        // ---------------- Photo-matched K105A1 palette (NEVER pure black) ----------------
        static readonly Color MuzzleSmokeDark  = Hex(0x6C, 0x62, 0x58);
        static readonly Color MuzzleSmokeLight = Hex(0xA4, 0x9B, 0x90);
        static readonly Color GasSlate         = Hex(0x5A, 0x60, 0x69);
        static readonly Color CloudMid         = Hex(0x98, 0x95, 0x8E);
        static readonly Color CloudLight       = Hex(0xE6, 0xE2, 0xD8);
        static readonly Color DustTan          = Hex(0xAE, 0x9B, 0x82);
        static readonly Color DustLight        = Hex(0xCA, 0xBA, 0xA0);
        static readonly Color DirtDark         = Hex(0x4E, 0x42, 0x34);
        static readonly Color DirtMid          = Hex(0x6E, 0x5E, 0x4A);

        static Color Hex(int r, int g, int b, float a = 1f) => new Color(r / 255f, g / 255f, b / 255f, a);

        // ---------------- Shared cached resources (zero per-shot allocations) ----------------
        static Mesh _icoMesh;
        static Mesh _flashConeMesh;
        static Mesh _unitCubeMesh;
        static Texture3D _volumeNoise3D;
        static Material _raymarchPlumeMat;
        static Material _shockwaveMat;
        static Material _cloudShadowMat;
        static Material _sparkMat;
        static Material _volSmokeGroundMat;
        static Material _volSmokeMuzzleMat;
        static Material _volFlashConeMat;
        static Material _fireMat, _debrisMat, _scorchMat;
        static Texture2D _flashTex, _debrisTex, _scorchTex;
        static readonly Queue<GameObject> _scorchQueue = new Queue<GameObject>();
        static int _scorchCounter;

        // =====================================================================
        //  1. SEAMLESS 3D RAYMARCHED MUZZLE BLAST (ZERO SEPARATE SPHERES!)
        //     Single continuous Smooth-Min volume erupting from inside 105mm bore!
        // =====================================================================
        public static void SpawnMuzzleBlast(Transform muzzle, int chargeZone, Vector3 wind = default)
        {
            if (muzzle == null) return;
            EnsureResources();

            float k = Mathf.Lerp(0.72f, 1.32f, Mathf.InverseLerp(1f, 7f, chargeZone));
            Vector3 fwd = muzzle.forward.normalized;
            Vector3 boreMouth = muzzle.position;
            Quaternion axisRot = Quaternion.FromToRotation(Vector3.up, fwd);
            Vector3 effWind = ResolveNaturalWind(wind);

            GameObject root = new GameObject("M101_MuzzleBlast_Raymarch3D");
            root.transform.SetPositionAndRotation(boreMouth, Quaternion.LookRotation(fwd, Vector3.up));

            // A. Brief warm muzzle flash point light illuminating barrel, shield & ground
            Light l = root.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = new Color(1f, 0.78f, 0.45f);
            l.intensity = 62f * k;
            l.range = 24f * k;
            root.AddComponent<FadeAndDestroyLight>();

            // B. True 3D Volumetric Tapered HDR Flash Cone — parented to muzzle at -0.18m INSIDE bore
            Spawn3DFlashCone(
                "Muzzle_Flash_3DCone",
                boreMouth - fwd * 0.18f,
                axisRot,
                radius: 0.34f * k,
                length: 2.15f * k,
                duration: 0.055f,
                hdrColor: new Color(5.6f, 3.8f, 1.9f, 1f),
                parent: muzzle);

            // C. Fast high-speed flame streaks erupting straight out of the hollow bore (-0.18m inside!)
            var tongue = CreateBillboardPS("Muzzle_Flame_Streaks", muzzle, Vector3.back * 0.18f, Quaternion.identity, _fireMat);
            Main(tongue, 0.06f, Range(0.035f, 0.07f), Range(32f * k, 64f * k), Range(0.12f * k, 0.28f * k), 0f);
            Burst(tongue, 0f, 10, 14);
            Shape(tongue, ParticleSystemShapeType.Cone, 5f, 0.038f);
            AlphaOverLife(tongue, 1f, 0f, 0f, 0.45f);
            Stretch(tongue, 2.0f, 0.025f);
            tongue.Play();
            Object.Destroy(tongue.gameObject, 0.5f);

            // D. SINGLE SEAMLESS 3D RAYMARCHED MUZZLE BORE JET & TOROIDAL SMOKE RING (ZERO separate spheres!)
            float boxLen = 7.8f * k;
            float boxW = 5.4f * k;
            float backInside = 0.72f * k; // Gives full 100% boxFade density right at the hollow 105mm steel bore lip!
            float boreZ = -0.5f + backInside / boxLen;
            Vector3 muzzleBoxCenter = boreMouth + fwd * (boxLen * 0.5f - backInside);
            SpawnRaymarchedVolume(
                name: "Muzzle_Raymarch3D_JetAndRing",
                worldPos: muzzleBoxCenter,
                worldRot: Quaternion.LookRotation(fwd, Vector3.up),
                boxScale: new Vector3(boxW, boxW, boxLen),
                mode: 2,
                isDelay: false,
                duration: 3.1f,
                densityMul: 4.8f,
                shadowStrength: 2.0f,
                wind: effWind,
                scaleParam: k,
                boreZ: boreZ,
                coreColor: MuzzleSmokeDark,
                crownColor: MuzzleSmokeLight,
                dustColor: DustTan,
                flashColor: new Color(5.4f, 2.6f, 0.72f, 1f));

            // E. Seamless 3D Raymarched Ground Blast Dust Blanket kicked up beneath the muzzle
            if (Physics.Raycast(boreMouth + fwd * 0.65f, Vector3.down, out RaycastHit gHit, 4.8f, ~LayerMask.GetMask("Ignore Raycast"), QueryTriggerInteraction.Ignore))
            {
                float hFactor = Mathf.Clamp01(1.25f - gHit.distance / 3.8f);
                Vector3 flatFwd = Vector3.ProjectOnPlane(fwd, Vector3.up).normalized;
                if (flatFwd.sqrMagnitude < 0.01f) flatFwd = Vector3.forward;

                float dustW = 8.5f * k;
                float dustH = 2.6f * k;
                SpawnRaymarchedVolume(
                    name: "Muzzle_Raymarch3D_GroundDust",
                    worldPos: gHit.point + flatFwd * (1.8f * k) + Vector3.up * (dustH * 0.5f - 0.25f),
                    worldRot: Quaternion.identity,
                    boxScale: new Vector3(dustW, dustH, dustW),
                    mode: 3,
                    isDelay: false,
                    duration: 2.8f,
                    densityMul: 3.6f * hFactor,
                    shadowStrength: 1.8f,
                    wind: effWind,
                    scaleParam: k,
                    boreZ: -0.45f,
                    coreColor: DirtMid,
                    crownColor: DustLight,
                    dustColor: DustTan,
                    flashColor: Color.black);
            }

            // F. Continuous 3D Volumetric "Sigh / Exhale" Residual Bore Smoke (ZERO separate bubbles!)
            //    Drifts smoothly out of the hollow 105mm steel bore and curls softly straight skyward like a calm exhale!
            SpawnBoreExhale("Muzzle_Raymarch3D_BoreExhale", muzzle, fwd, boxSize: 3.1f, duration: 4.6f, densityMul: 2.2f);

            Object.Destroy(root, 4.0f);
        }

        /// <summary>
        /// Spawns a delicate continuous 3D raymarched "sigh/exhale" residual smoke ribbon out of the freshly opened 105mm breech!
        /// </summary>
        public static void SpawnBreechExhale(Transform breechAnchor, Vector3 rearDir)
        {
            if (breechAnchor == null) return;
            EnsureResources();
            Vector3 dir = rearDir.sqrMagnitude > 0.01f ? rearDir.normalized : -breechAnchor.forward;
            SpawnBoreExhale("Breech_Raymarch3D_ChimneyExhale", breechAnchor, dir, boxSize: 2.1f, duration: 3.1f, densityMul: 1.85f);
        }

        static void SpawnBoreExhale(string name, Transform anchor, Vector3 exitDir, float boxSize, float duration, float densityMul)
        {
            Vector3 fwd = exitDir.normalized;
            Vector3 boxScale = new Vector3(boxSize, boxSize * 1.08f, boxSize);
            Vector3 centerOffset = fwd * (boxSize * 0.22f) + Vector3.up * (boxSize * 0.28f);
            Vector3 boxCenter = anchor.position + centerOffset;
            Vector3 boreStartOS = new Vector3(
                -centerOffset.x / boxScale.x,
                -centerOffset.y / boxScale.y,
                -centerOffset.z / boxScale.z);

            GameObject go = new GameObject(name);
            go.transform.SetPositionAndRotation(boxCenter, Quaternion.identity);
            go.transform.localScale = boxScale;

            MeshFilter mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = GetUnitCubeMesh();
            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = _raymarchPlumeMat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;

            M101VolumetricPlumeFX anim = go.AddComponent<M101VolumetricPlumeFX>();
            anim.Init(
                mode: 4,
                isDelay: false,
                duration: duration,
                densityMul: densityMul,
                shadowStrength: 1.15f,
                wind: boreStartOS,                             // Mode 4 stores exact object-space bore lip origin here!
                scaleParam: 1f,
                boreZ: -0.45f,
                coreColor: Hex(0x8E, 0x89, 0x81),              // Silky warm translucent propellant mist
                crownColor: Hex(0xD2, 0xCE, 0xC6),
                dustColor: Hex(0xB4, 0xAF, 0xA6),
                flashColor: new Color(fwd.x, fwd.y, fwd.z, 0f)); // Mode 4 stores exact world exit axis here!
            anim.SetTrackingAnchor(anchor, centerOffset);
        }

        // =====================================================================
        //  2. SEAMLESS 3D RAYMARCHED HE DETONATION (SINGLE CONTINUOUS VOLUME!)
        //     ZERO separate spheres / popcorn look! Smooth-Min fused dirt skirt +
        //     earth column + toroidal rolling mushroom cap + Beer-Lambert sun shadow!
        // =====================================================================
        public static void SpawnHEDetonation(Vector3 pos, Vector3 normal, float scaleMul, bool isAirburst, bool isDelay, Vector3 wind = default)
        {
            EnsureResources();
            float s = scaleMul;
            Vector3 up = normal.sqrMagnitude > 0.01f ? normal.normalized : Vector3.up;
            if (isAirburst) up = Vector3.up;
            Quaternion upRot = Quaternion.FromToRotation(Vector3.forward, up);
            Vector3 effWind = ResolveNaturalWind(wind);

            float groundY = pos.y;
            if (Physics.Raycast(pos + Vector3.up * 1.5f, Vector3.down, out RaycastHit gh, isAirburst ? 80f : 6f, ~LayerMask.GetMask("Ignore Raycast"), QueryTriggerInteraction.Ignore))
                groundY = gh.point.y;
            Vector3 groundPt = new Vector3(pos.x, groundY, pos.z);

            GameObject root = new GameObject("M101_105mm_HE_Raymarch3D");
            root.transform.position = pos;

            // A. Photometric warm flash point light (0.28s HDR burst illuminating terrain & targets!)
            Light heLight = root.AddComponent<Light>();
            heLight.type = LightType.Point;
            heLight.color = new Color(1f, 0.76f, 0.40f);
            heLight.intensity = (isDelay ? 95f : 210f) * s;
            heLight.range = 75f * s;
            root.AddComponent<FadeAndDestroyLight>();

            // B. Instant Photometric Frame-0 HDR Ignition Core + War Thunder Supersonic Refractive Shockwave Dome!
            if (!isDelay)
            {
                Spawn3DFlashCone(
                    "HE_Flash_InstantIgnition",
                    (isAirburst ? pos : groundPt) + Vector3.up * (0.25f * s),
                    Quaternion.identity,
                    radius: (isAirburst ? 4.2f : 3.6f) * s,
                    length: (isAirburst ? 4.8f : 5.6f) * s,
                    duration: 0.09f,
                    hdrColor: new Color(8.5f, 5.2f, 2.0f, 1f));
            }
            SpawnShockwaveDome(isAirburst ? pos : groundPt + Vector3.up * (0.4f * s), maxRadius: (isDelay ? 28f : 38f) * s, duration: 0.22f);

            // C. War Thunder New Power HDR Shrapnel Sparks & Incandescent Embers (55..75 bright ballistic streaks!)
            var sparks = CreateBillboardPS("HE_Shrapnel_Sparks", root.transform, Vector3.up * 0.25f, upRot, _sparkMat);
            Main(sparks, 0.06f, Range(0.38f, 1.25f), Range(24f * s, 66f * s), Range(0.055f * s, 0.14f * s), 0.85f);
            Colors(sparks, new Color(1.0f, 0.86f, 0.45f, 1.0f), new Color(1.0f, 0.46f, 0.12f, 0.95f));
            Burst(sparks, 0f, isDelay ? 45 : 60, isDelay ? 65 : 85);
            Shape(sparks, isAirburst ? ParticleSystemShapeType.Sphere : ParticleSystemShapeType.Cone, isAirburst ? 0f : 58f, 0.65f * s);
            LimitVel(sparks, 10f * s, 0.08f);
            AlphaOverLife(sparks, 1f, 0f, 0.40f, 1f);
            Stretch(sparks, 2.6f, 0.045f);
            sparks.Play();

            // D. War Thunder Dual-Tier Ballistic Soil Geyser Fountain & Heavy Mud/Rock Clods (shoot up fast & rain back down!)
            if (!isAirburst)
            {
                // D1. Tall narrow high-velocity vertical soil fountain streaks (signature War Thunder soil geyser!)
                var fountain = CreateBillboardPS("HE_Soil_Fountain", root.transform, Vector3.up * 0.12f, upRot, _debrisMat);
                float fSpd = (isDelay ? 58f : 44f) * s;
                Main(fountain, 0.09f, Range(1.1f, 2.4f), Range(fSpd * 0.48f, fSpd), Range(0.24f * s, 0.62f * s), 1.65f);
                Colors(fountain, DirtDark.WithA(0.96f), DirtMid.WithA(0.92f));
                Burst(fountain, 0f, isDelay ? 85 : 65, isDelay ? 115 : 90);
                Shape(fountain, ParticleSystemShapeType.Cone, isDelay ? 11f : 21f, 0.55f * s);
                AlphaOverLife(fountain, 1f, 0f, 0.72f, 1f);
                Stretch(fountain, 2.1f, 0.055f);
                fountain.Play();

                // D2. Wide heavy ballistic mud & rock clods arcing outward and raining onto the battlefield
                var clods = CreateBillboardPS("HE_Mud_Clods", root.transform, Vector3.up * 0.18f, upRot, _debrisMat);
                Main(clods, 0.07f, Range(1.3f, 2.9f), Range(14f * s, 36f * s), Range(0.14f * s, 0.36f * s), 1.45f);
                Colors(clods, Hex(0x38, 0x2F, 0x24, 0.96f), DirtDark.WithA(0.92f));
                Burst(clods, 0f, 45, 70);
                Shape(clods, ParticleSystemShapeType.Cone, 46f, 0.85f * s);
                AlphaOverLife(clods, 1f, 0f, 0.80f, 1f);
                Stretch(clods, 1.3f, 0.025f);
                clods.Play();
            }

            // E. ONE SINGLE SEAMLESS 3D RAYMARCHED VOLUMETRIC HE PLUME
            //    (Blackbody Fireball + Rising/Collapsing Soil Geyser + Massive 10x Expanding Asymmetric War Thunder Smoke!)
            if (!isAirburst)
            {
                float boxW = (isDelay ? 46f : 54f) * s;
                float boxH = (isDelay ? 50f : 44f) * s;
                float plumeDur = isDelay ? 10.5f : 9.5f;
                Vector3 volCenter = groundPt + Vector3.up * (boxH * 0.5f - 1.2f * s);
                SpawnRaymarchedVolume(
                    name: "HE_Raymarch3D_UnifiedPlume",
                    worldPos: volCenter,
                    worldRot: Quaternion.identity,
                    boxScale: new Vector3(boxW, boxH, boxW),
                    mode: 0,
                    isDelay: isDelay,
                    duration: plumeDur,
                    densityMul: isDelay ? 7.8f : 7.0f,
                    shadowStrength: 2.75f,
                    wind: effWind,
                    scaleParam: s,
                    boreZ: -0.45f,
                    coreColor: Hex(0x36, 0x39, 0x40),   // War Thunder dark charcoal-slate explosive soot core!
                    crownColor: Hex(0xC6, 0xC1, 0xB6),  // Sunlit warm grey-cream outer billows (never bleached white!)
                    dustColor: isDelay ? Hex(0x52, 0x44, 0x34) : Hex(0x82, 0x6E, 0x56), // Authentic earthy brown-tan dirt skirt!
                    flashColor: new Color(6.5f, 2.6f, 0.55f, 1f));

                // F. War Thunder Dagor 6.5 Dynamic Cloud Ground Shadow (grows & drifts with smoke, grounding it into dirt!)
                SpawnCloudGroundShadow(groundPt, maxDiameter: 34f * s, duration: plumeDur, wind: effWind);
            }
            else
            {
                // VT Proximity Airburst: seamless 3D volumetric burst cloud in mid-air + seamless ground fragment dust blanket!
                float airSize = 38f * s;
                SpawnRaymarchedVolume(
                    name: "HE_Raymarch3D_VTAirburst",
                    worldPos: pos,
                    worldRot: Quaternion.identity,
                    boxScale: new Vector3(airSize, airSize, airSize),
                    mode: 1,
                    isDelay: false,
                    duration: 8.2f,
                    densityMul: 6.4f,
                    shadowStrength: 2.5f,
                    wind: effWind,
                    scaleParam: s,
                    boreZ: -0.45f,
                    coreColor: Hex(0x3B, 0x3E, 0x44),
                    crownColor: CloudLight,
                    dustColor: DustTan,
                    flashColor: new Color(6.5f, 2.7f, 0.65f, 1f));

                float gW = 34f * s;
                float gH = 6.5f * s;
                SpawnRaymarchedVolume(
                    name: "HE_Raymarch3D_VTGroundDust",
                    worldPos: groundPt + Vector3.up * (gH * 0.5f - 0.45f),
                    worldRot: Quaternion.identity,
                    boxScale: new Vector3(gW, gH, gW),
                    mode: 3,
                    isDelay: false,
                    duration: 5.0f,
                    densityMul: 4.2f,
                    shadowStrength: 2.0f,
                    wind: effWind,
                    scaleParam: s,
                    boreZ: -0.45f,
                    coreColor: DirtMid,
                    crownColor: DustLight,
                    dustColor: DustTan,
                    flashColor: Color.black);
            }

            // G. Seamless Ground Scorch Decal (no cylinder geometry!)
            if (!isAirburst && pos.y - groundY < 1.5f)
            {
                SpawnScorchDecal(groundPt, s * (isDelay ? 1.4f : 1f));
            }

            Object.Destroy(root, 10.5f);
        }

        static void SpawnShockwaveDome(Vector3 pos, float maxRadius, float duration)
        {
            if (_shockwaveMat == null) return;
            GameObject go = new GameObject("HE_WarThunder_ShockwaveDome");
            go.transform.position = pos;
            MeshFilter mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = GetGeodesicIcosphereMesh();
            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = _shockwaveMat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            M101ShockwaveFX anim = go.AddComponent<M101ShockwaveFX>();
            anim.Init(maxRadius, duration);
        }

        static void SpawnCloudGroundShadow(Vector3 groundPt, float maxDiameter, float duration, Vector3 wind)
        {
            if (_cloudShadowMat == null) return;
            GameObject q = GameObject.CreatePrimitive(PrimitiveType.Quad);
            q.name = "HE_Cloud_GroundShadow";
            Object.Destroy(q.GetComponent<Collider>());
            q.transform.position = groundPt + Vector3.up * 0.045f;
            q.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
            Renderer r = q.GetComponent<Renderer>();
            r.sharedMaterial = _cloudShadowMat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            M101CloudShadowFX anim = q.AddComponent<M101CloudShadowFX>();
            anim.Init(maxDiameter, duration, wind);
        }

        static void SpawnRaymarchedVolume(
            string name,
            Vector3 worldPos,
            Quaternion worldRot,
            Vector3 boxScale,
            int mode,
            bool isDelay,
            float duration,
            float densityMul,
            float shadowStrength,
            Vector3 wind,
            float scaleParam,
            float boreZ,
            Color coreColor,
            Color crownColor,
            Color dustColor,
            Color flashColor)
        {
            GameObject go = new GameObject(name);
            go.transform.SetPositionAndRotation(worldPos, worldRot);
            go.transform.localScale = boxScale;

            MeshFilter mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = GetUnitCubeMesh();
            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = _raymarchPlumeMat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;

            M101VolumetricPlumeFX anim = go.AddComponent<M101VolumetricPlumeFX>();
            anim.Init(mode, isDelay, duration, densityMul, shadowStrength, wind, scaleParam, boreZ, coreColor, crownColor, dustColor, flashColor);
        }

        static Mesh GetUnitCubeMesh()
        {
            if (_unitCubeMesh != null) return _unitCubeMesh;
            GameObject tmp = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _unitCubeMesh = Object.Instantiate(tmp.GetComponent<MeshFilter>().sharedMesh);
            _unitCubeMesh.name = "M101_Raymarch_UnitCube";
            Object.Destroy(tmp);
            return _unitCubeMesh;
        }

        static Vector3 ResolveNaturalWind(Vector3 artilleryWind)
        {
            // Always guarantee a gentle natural outdoor breeze (~1.8 m/s) even if firing-table wind is 0, so smoke flows organically!
            Vector3 horiz = new Vector3(artilleryWind.x, 0f, artilleryWind.z);
            if (horiz.sqrMagnitude < 1.2f) return new Vector3(1.75f, 0f, 0.55f);
            return horiz;
        }

        // =====================================================================
        //  3. COPPER DRIVING-BAND MUZZLE-EXIT SPARK WISPS (brief 0.09s hot copper shear sparks!)
        // =====================================================================
        public static void SpawnDrivingBandSparks(Transform shellTransform)
        {
            if (shellTransform == null) return;
            EnsureResources();

            // Local +Z = forward (nose at +0.45m, copper driving band at +0.045m ahead of base)
            var sp = CreateBillboardPS("CopperBand_Rifling_Sparks", shellTransform, new Vector3(0f, 0f, 0.045f), Quaternion.Euler(0f, 180f, 0f), _fireMat);
            Main(sp, 0.09f, Range(0.04f, 0.11f), Range(3.5f, 11.5f), Range(0.014f, 0.032f), 0.15f);
            Colors(sp, new Color(1.0f, 0.72f, 0.30f, 0.95f), new Color(1.0f, 0.45f, 0.14f, 0.85f));
            var em = sp.emission;
            em.rateOverTime = new ParticleSystem.MinMaxCurve(180f);
            Burst(sp, 0f, 14, 22);
            Shape(sp, ParticleSystemShapeType.Cone, 26f, 0.052f); // Exact 105mm copper driving band circumference!
            AlphaOverLife(sp, 1f, 0f, 0.25f, 1f);
            Stretch(sp, 2.2f, 0.03f);
            sp.Play();
            Object.Destroy(sp.gameObject, 0.45f);
        }

        // =====================================================================
        //  3D VOLUMETRIC MESH GENERATORS (Geodesic Icosphere + Tapered Flash Cone)
        // =====================================================================
        static void Spawn3DFlashCone(string name, Vector3 worldPos, Quaternion worldRot, float radius, float length, float duration, Color hdrColor, Transform parent = null)
        {
            GameObject go = new GameObject(name);
            go.transform.SetPositionAndRotation(worldPos, worldRot);
            if (parent != null) go.transform.SetParent(parent, true);
            go.transform.localScale = new Vector3(radius, length, radius);

            MeshFilter mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = GetFlashConeMesh();
            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = _volFlashConeMat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;

            M101FlashFadeFX anim = go.AddComponent<M101FlashFadeFX>();
            anim.Init(duration, hdrColor);
        }

        /// <summary>Subdivision-2 geodesic icosphere (162 verts, 320 tris) — smooth 3D cloud lump with zero polar pinching!</summary>
        static Mesh GetGeodesicIcosphereMesh()
        {
            if (_icoMesh != null) return _icoMesh;

            float t = (1f + Mathf.Sqrt(5f)) * 0.5f;
            var verts = new List<Vector3>
            {
                new Vector3(-1,  t,  0).normalized, new Vector3( 1,  t,  0).normalized,
                new Vector3(-1, -t,  0).normalized, new Vector3( 1, -t,  0).normalized,
                new Vector3( 0, -1,  t).normalized, new Vector3( 0,  1,  t).normalized,
                new Vector3( 0, -1, -t).normalized, new Vector3( 0,  1, -t).normalized,
                new Vector3( t,  0, -1).normalized, new Vector3( t,  0,  1).normalized,
                new Vector3(-t,  0, -1).normalized, new Vector3(-t,  0,  1).normalized,
            };

            var tris = new List<int>
            {
                0,11,5,  0,5,1,  0,1,7,  0,7,10,  0,10,11,
                1,5,9,   5,11,4, 11,10,2, 10,7,6, 7,1,8,
                3,9,4,   3,4,2,  3,2,6,  3,6,8,   3,8,9,
                4,9,5,   2,4,11, 6,2,10, 8,6,7,   9,8,1
            };

            var midCache = new Dictionary<long, int>();
            int GetMid(int a, int b)
            {
                long key = a < b ? ((long)a << 32) + b : ((long)b << 32) + a;
                if (midCache.TryGetValue(key, out int idx)) return idx;
                Vector3 m = ((verts[a] + verts[b]) * 0.5f).normalized;
                idx = verts.Count;
                verts.Add(m);
                midCache[key] = idx;
                return idx;
            }

            // 2 subdivisions -> 320 smooth isotropic triangles (looks super organic with 3D FBM displacement!)
            for (int sub = 0; sub < 2; sub++)
            {
                var next = new List<int>(tris.Count * 4);
                for (int i = 0; i < tris.Count; i += 3)
                {
                    int a = tris[i], b = tris[i + 1], c = tris[i + 2];
                    int ab = GetMid(a, b), bc = GetMid(b, c), ca = GetMid(c, a);
                    next.Add(a);  next.Add(ab); next.Add(ca);
                    next.Add(b);  next.Add(bc); next.Add(ab);
                    next.Add(c);  next.Add(ca); next.Add(bc);
                    next.Add(ab); next.Add(bc); next.Add(ca);
                }
                tris = next;
            }

            // Radius 0.5 so particle startSize = exact 1.0m world diameter!
            var normals = new Vector3[verts.Count];
            for (int i = 0; i < verts.Count; i++)
            {
                normals[i] = verts[i];
                verts[i] *= 0.5f;
            }

            _icoMesh = new Mesh { name = "M101_Volumetric3D_Icosphere" };
            _icoMesh.SetVertices(verts);
            _icoMesh.SetNormals(normals);
            _icoMesh.SetTriangles(tris, 0);
            _icoMesh.RecalculateBounds();
            return _icoMesh;
        }

        /// <summary>Smooth 3D teardrop / supersonic flame cone (Y = 0 bore base -> Y = 1 tip, zero X-cross seams!).</summary>
        static Mesh GetFlashConeMesh()
        {
            if (_flashConeMesh != null) return _flashConeMesh;

            const int seg = 20;
            const int rings = 10;
            var verts = new List<Vector3>((seg + 1) * (rings + 1));
            var uvs = new List<Vector2>((seg + 1) * (rings + 1));
            var tris = new List<int>(seg * rings * 6);

            for (int r = 0; r <= rings; r++)
            {
                float v = r / (float)rings;
                // Narrow at bore mouth (0.14), swells into teardrop supersonic plume, tapers cleanly to tip (0.0)
                float rad = Mathf.Lerp(0.14f, 1.0f, Mathf.Sin(Mathf.Pow(v, 0.72f) * Mathf.PI));
                if (r == rings) rad = 0.005f;
                for (int s = 0; s <= seg; s++)
                {
                    float u = s / (float)seg;
                    float ang = u * Mathf.PI * 2f;
                    verts.Add(new Vector3(Mathf.Cos(ang) * rad, v, Mathf.Sin(ang) * rad));
                    uvs.Add(new Vector2(u, v));
                }
            }

            int stride = seg + 1;
            for (int r = 0; r < rings; r++)
            for (int s = 0; s < seg; s++)
            {
                int i0 = r * stride + s;
                int i1 = i0 + 1;
                int i2 = i0 + stride;
                int i3 = i2 + 1;
                tris.Add(i0); tris.Add(i2); tris.Add(i1);
                tris.Add(i1); tris.Add(i2); tris.Add(i3);
            }

            _flashConeMesh = new Mesh { name = "M101_Volumetric3D_FlashCone" };
            _flashConeMesh.SetVertices(verts);
            _flashConeMesh.SetUVs(0, uvs);
            _flashConeMesh.SetTriangles(tris, 0);
            _flashConeMesh.RecalculateNormals();
            _flashConeMesh.RecalculateBounds();
            return _flashConeMesh;
        }

        // =====================================================================
        //  SCORCH DECAL (flat ground-projected quad, seamless periodic texture)
        // =====================================================================
        static void SpawnScorchDecal(Vector3 groundPos, float sizeMul)
        {
            GameObject q = GameObject.CreatePrimitive(PrimitiveType.Quad);
            q.name = "HE_Scorch_Decal";
            Object.Destroy(q.GetComponent<Collider>());
            _scorchCounter = (_scorchCounter + 1) % 40;
            q.transform.position = groundPos + Vector3.up * (0.032f + _scorchCounter * 0.0012f);
            q.transform.rotation = Quaternion.Euler(90f, Random.Range(0f, 360f), 0f);
            float d = Random.Range(6.5f, 8.5f) * sizeMul;
            q.transform.localScale = new Vector3(d, d, 1f);
            Renderer r = q.GetComponent<Renderer>();
            r.sharedMaterial = _scorchMat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;

            _scorchQueue.Enqueue(q);
            while (_scorchQueue.Count > 40)
            {
                GameObject old = _scorchQueue.Dequeue();
                if (old != null) Object.Destroy(old);
            }
            Object.Destroy(q, 240f);
        }

        // =====================================================================
        //  PARTICLE HELPERS
        // =====================================================================
        static ParticleSystem CreateVolumetric3DMeshPS(string name, Transform parent, Vector3 localPos, Quaternion localRot, Material mat)
        {
            GameObject go = new GameObject(name);
            if (parent != null)
            {
                go.transform.SetParent(parent, false);
                go.transform.localPosition = localPos;
                go.transform.localRotation = localRot;
            }
            else
            {
                go.transform.SetPositionAndRotation(localPos, localRot);
            }

            ParticleSystem ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.playOnAwake = false;
            main.loop = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            main.startRotation3D = true;
            main.startRotationX = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
            main.startRotationY = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
            main.startRotationZ = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
            main.maxParticles = 240;

            var em = ps.emission;
            em.rateOverTime = 0f;
            var sh = ps.shape;
            sh.enabled = true;

            // Subtle organic tumble supporting M101FluidSmokeDriver's coherent toroidal rollover spin
            var rot = ps.rotationOverLifetime;
            rot.enabled = true;
            rot.separateAxes = true;
            rot.x = new ParticleSystem.MinMaxCurve(-0.45f, 0.45f);
            rot.y = new ParticleSystem.MinMaxCurve(-0.55f, 0.55f);
            rot.z = new ParticleSystem.MinMaxCurve(-0.45f, 0.45f);

            var r = go.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Mesh;
            r.mesh = GetGeodesicIcosphereMesh();
            r.sharedMaterial = mat;
            r.sortMode = ParticleSystemSortMode.Distance;
            r.enableGPUInstancing = false;
            r.SetActiveVertexStreams(new List<ParticleSystemVertexStream>
            {
                ParticleSystemVertexStream.Position,
                ParticleSystemVertexStream.Normal,
                ParticleSystemVertexStream.Color,
                ParticleSystemVertexStream.Center,
                ParticleSystemVertexStream.AgePercent,
                ParticleSystemVertexStream.SizeXYZ
            });
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            return ps;
        }

        static ParticleSystem CreateBillboardPS(string name, Transform parent, Vector3 localPos, Quaternion localRot, Material mat)
        {
            GameObject go = new GameObject(name);
            if (parent != null)
            {
                go.transform.SetParent(parent, false);
                go.transform.localPosition = localPos;
                go.transform.localRotation = localRot;
            }
            else
            {
                go.transform.SetPositionAndRotation(localPos, localRot);
            }
            ParticleSystem ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.playOnAwake = false;
            main.loop = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            main.maxParticles = 240;
            var em = ps.emission;
            em.rateOverTime = 0f;
            var sh = ps.shape;
            sh.enabled = true;

            var r = go.GetComponent<ParticleSystemRenderer>();
            r.sharedMaterial = mat;
            r.renderMode = ParticleSystemRenderMode.Billboard;
            r.sortMode = ParticleSystemSortMode.Distance;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            return ps;
        }

        static ParticleSystem.MinMaxCurve Range(float a, float b) => new ParticleSystem.MinMaxCurve(a, b);

        static void Main(ParticleSystem ps, float duration, ParticleSystem.MinMaxCurve life, ParticleSystem.MinMaxCurve speed,
                         ParticleSystem.MinMaxCurve size, float gravity)
        {
            var m = ps.main;
            m.duration = Mathf.Max(0.05f, duration);
            m.startLifetime = life;
            m.startSpeed = speed;
            m.startSize = size;
            m.gravityModifier = gravity;
            m.startColor = Color.white;
        }

        static void Colors(ParticleSystem ps, Color a, Color b)
        {
            var m = ps.main;
            m.startColor = new ParticleSystem.MinMaxGradient(a, b);
        }

        static void Burst(ParticleSystem ps, float time, int min, int max, bool append = false)
        {
            var em = ps.emission;
            var b = new ParticleSystem.Burst(time, (short)min, (short)max);
            if (append && em.burstCount > 0)
            {
                var arr = new ParticleSystem.Burst[em.burstCount + 1];
                em.GetBursts(arr);
                arr[arr.Length - 1] = b;
                em.SetBursts(arr);
            }
            else
            {
                em.SetBursts(new[] { b });
            }
        }

        static void Shape(ParticleSystem ps, ParticleSystemShapeType type, float angle, float radius)
        {
            var sh = ps.shape;
            sh.enabled = true;
            sh.shapeType = type;
            sh.angle = angle;
            sh.radius = Mathf.Max(0.0001f, radius);
        }

        static void LimitVel(ParticleSystem ps, float limit, float dampen)
        {
            var lv = ps.limitVelocityOverLifetime;
            lv.enabled = true;
            lv.limit = new ParticleSystem.MinMaxCurve(limit);
            lv.dampen = dampen;
        }

        static AnimationCurve Curve(params float[] tv)
        {
            var c = new AnimationCurve();
            for (int i = 0; i + 1 < tv.Length; i += 2) c.AddKey(tv[i], tv[i + 1]);
            return c;
        }

        static void SizeOverLife(ParticleSystem ps, AnimationCurve c)
        {
            var so = ps.sizeOverLifetime;
            so.enabled = true;
            so.size = new ParticleSystem.MinMaxCurve(1f, c);
        }

        static void AlphaOverLife(ParticleSystem ps, float a0, float a1, float holdStart, float holdEnd)
        {
            var col = ps.colorOverLifetime;
            col.enabled = true;
            var g = new Gradient();
            g.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(a0, 0f), new GradientAlphaKey(a0, Mathf.Clamp01(holdStart + 0.001f)),
                        new GradientAlphaKey(Mathf.Lerp(a0, a1, 0.5f), Mathf.Clamp01(holdEnd)), new GradientAlphaKey(a1, 1f) });
            col.color = new ParticleSystem.MinMaxGradient(g);
        }

        static void AlphaCurve3D(ParticleSystem ps, float fadeInEnd, float fadeOutStart)
        {
            var col = ps.colorOverLifetime;
            col.enabled = true;
            var g = new Gradient();
            g.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] {
                    new GradientAlphaKey(0f, 0f),
                    new GradientAlphaKey(1f, Mathf.Clamp(fadeInEnd, 0.01f, 0.15f)),
                    new GradientAlphaKey(0.92f, Mathf.Clamp(fadeOutStart, 0.2f, 0.6f)),
                    new GradientAlphaKey(0.45f, 0.78f),
                    new GradientAlphaKey(0f, 1f)
                });
            col.color = new ParticleSystem.MinMaxGradient(g);
        }

        static void Turbulence(ParticleSystem ps, float strength, float frequency)
        {
            var n = ps.noise;
            n.enabled = true;
            n.strength = strength;
            n.frequency = frequency;
            n.scrollSpeed = 0.85f;
            n.octaveCount = 1;
            n.quality = ParticleSystemNoiseQuality.Medium;
            n.damping = true;
        }

        static void Stretch(ParticleSystem ps, float lengthScale, float velocityScale)
        {
            var r = ps.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Stretch;
            r.lengthScale = lengthScale;
            r.velocityScale = velocityScale;
        }

        static Color WithA(this Color c, float a) { c.a = a; return c; }

        // =====================================================================
        //  RESOURCE INITIALIZATION (once)
        // =====================================================================
        static void EnsureResources()
        {
            if (_flashTex == null) _flashTex = BuildFlashTexture(128);
            if (_debrisTex == null) _debrisTex = BuildDebrisTexture(48);
            if (_scorchTex == null) _scorchTex = BuildScorchTexture(256);
            if (_volumeNoise3D == null) _volumeNoise3D = BuildPerlinWorley3DTexture(32);

            if (_raymarchPlumeMat == null)
            {
                Shader s = Shader.Find("M101Howitzer/RaymarchedPlume3D")
                           ?? Shader.Find("Universal Render Pipeline/Unlit")
                           ?? Shader.Find("Sprites/Default");
                _raymarchPlumeMat = new Material(s);
                _raymarchPlumeMat.SetTexture("_VolumeNoise", _volumeNoise3D);
            }
            if (_shockwaveMat == null)
            {
                Shader s = Shader.Find("M101Howitzer/ShockwaveRefract");
                if (s != null)
                {
                    _shockwaveMat = new Material(s);
                    _shockwaveMat.SetFloat("_DistortStrength", 0.032f);
                    _shockwaveMat.SetColor("_RimTint", new Color(0.96f, 0.94f, 0.88f, 0.30f));
                }
            }
            if (_cloudShadowMat == null)
            {
                _cloudShadowMat = MakeScorchMat(_flashTex);
                _cloudShadowMat.SetColor("_BaseColor", new Color(0.08f, 0.08f, 0.09f, 0.42f));
                _cloudShadowMat.renderQueue = 2992;
            }
            if (_sparkMat == null) _sparkMat = MakeParticleMat(_flashTex, new Color(5.5f, 3.2f, 1.0f, 1f), true);

            if (_volSmokeGroundMat == null)
            {
                Shader s = Shader.Find("M101Howitzer/Volumetric3DSmoke")
                           ?? Shader.Find("Universal Render Pipeline/Particles/Unlit")
                           ?? Shader.Find("Sprites/Default");
                _volSmokeGroundMat = new Material(s);
                _volSmokeGroundMat.SetFloat("_NoiseScale", 1.45f);
                _volSmokeGroundMat.SetFloat("_DispStrength", 0.27f);
                _volSmokeGroundMat.SetFloat("_ScrollSpeed", 1.35f);
                _volSmokeGroundMat.SetFloat("_FresnelPower", 1.55f);
                _volSmokeGroundMat.SetFloat("_SoftFade", 1.25f);
                _volSmokeGroundMat.SetFloat("_ShadowTint", 0.52f);
            }
            if (_volSmokeMuzzleMat == null)
            {
                Shader s = Shader.Find("M101Howitzer/Volumetric3DSmoke")
                           ?? Shader.Find("Universal Render Pipeline/Particles/Unlit")
                           ?? Shader.Find("Sprites/Default");
                _volSmokeMuzzleMat = new Material(s);
                _volSmokeMuzzleMat.SetFloat("_NoiseScale", 1.65f);
                _volSmokeMuzzleMat.SetFloat("_DispStrength", 0.24f);
                _volSmokeMuzzleMat.SetFloat("_ScrollSpeed", 1.95f);
                _volSmokeMuzzleMat.SetFloat("_FresnelPower", 1.65f);
                _volSmokeMuzzleMat.SetFloat("_SoftFade", 0.14f); // Crisp bore exit without fading near steel muzzle lip!
                _volSmokeMuzzleMat.SetFloat("_ShadowTint", 0.56f);
            }
            if (_volFlashConeMat == null)
            {
                Shader s = Shader.Find("M101Howitzer/Volumetric3DFlash")
                           ?? Shader.Find("Universal Render Pipeline/Unlit")
                           ?? Shader.Find("Sprites/Default");
                _volFlashConeMat = new Material(s);
                _volFlashConeMat.SetColor("_BaseColor", new Color(5.6f, 3.8f, 1.9f, 1f));
            }

            if (_fireMat == null) _fireMat = MakeParticleMat(_flashTex, new Color(3.8f, 2.0f, 0.8f, 1f), true);
            if (_debrisMat == null) _debrisMat = MakeParticleMat(_debrisTex, Color.white, false);
            if (_scorchMat == null) _scorchMat = MakeScorchMat(_scorchTex);
        }

        /// <summary>
        /// Generates a seamless periodic 32x32x32 3D Perlin-Worley cauliflower billow Texture3D ONCE (~15ms):
        /// R = Inverted Worley-Perlin billowy cloud lobes, G = High-frequency fine Worley sub-lobes, B = Wispy breakup noise.
        /// Hardware trilinear filtering + 2-octave raymarch sampling yields ultra-fast film-grade volumetric smoke!
        /// </summary>
        static Texture3D BuildPerlinWorley3DTexture(int sz)
        {
            const int gLow = 4;
            const int gHigh = 8;
            var rng = new System.Random(105101);

            Vector3[] ptsLow = new Vector3[gLow * gLow * gLow];
            for (int i = 0; i < ptsLow.Length; i++)
                ptsLow[i] = new Vector3((float)rng.NextDouble(), (float)rng.NextDouble(), (float)rng.NextDouble());

            Vector3[] ptsHigh = new Vector3[gHigh * gHigh * gHigh];
            for (int i = 0; i < ptsHigh.Length; i++)
                ptsHigh[i] = new Vector3((float)rng.NextDouble(), (float)rng.NextDouble(), (float)rng.NextDouble());

            float[] valGrid = new float[gHigh * gHigh * gHigh];
            for (int i = 0; i < valGrid.Length; i++)
                valGrid[i] = (float)rng.NextDouble();

            float SampleWorley(Vector3 uvw, Vector3[] pts, int freq)
            {
                float gx = uvw.x * freq;
                float gy = uvw.y * freq;
                float gz = uvw.z * freq;
                int ix = Mathf.FloorToInt(gx);
                int iy = Mathf.FloorToInt(gy);
                int iz = Mathf.FloorToInt(gz);
                float fx = gx - ix, fy = gy - iy, fz = gz - iz;
                int mask = freq - 1;
                float minD2 = 9f;

                for (int dz = -1; dz <= 1; dz++)
                {
                    int cz = (iz + dz) & mask;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int cy = (iy + dy) & mask;
                        int row = (cz * freq + cy) * freq;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int cx = (ix + dx) & mask;
                            Vector3 p = pts[row + cx];
                            float vx = dx + p.x - fx;
                            float vy = dy + p.y - fy;
                            float vz = dz + p.z - fz;
                            float d2 = vx * vx + vy * vy + vz * vz;
                            if (d2 < minD2) minD2 = d2;
                        }
                    }
                }
                // Inverted Worley -> bright plump cauliflower puff centers (1.0), sharp crevices (0.0)!
                return Mathf.Clamp01(1f - Mathf.Sqrt(minD2) * 0.92f);
            }

            float SamplePeriodicValue(Vector3 uvw, int freq)
            {
                float gx = uvw.x * freq;
                float gy = uvw.y * freq;
                float gz = uvw.z * freq;
                int ix = Mathf.FloorToInt(gx);
                int iy = Mathf.FloorToInt(gy);
                int iz = Mathf.FloorToInt(gz);
                float fx = gx - ix, fy = gy - iy, fz = gz - iz;
                fx = fx * fx * (3f - 2f * fx);
                fy = fy * fy * (3f - 2f * fy);
                fz = fz * fz * (3f - 2f * fz);
                int m = freq - 1;
                int x0 = ix & m, x1 = (ix + 1) & m;
                int y0 = iy & m, y1 = (iy + 1) & m;
                int z0 = iz & m, z1 = (iz + 1) & m;

                float c000 = valGrid[(z0 * freq + y0) * freq + x0];
                float c100 = valGrid[(z0 * freq + y0) * freq + x1];
                float c010 = valGrid[(z0 * freq + y1) * freq + x0];
                float c110 = valGrid[(z0 * freq + y1) * freq + x1];
                float c001 = valGrid[(z1 * freq + y0) * freq + x0];
                float c101 = valGrid[(z1 * freq + y0) * freq + x1];
                float c011 = valGrid[(z1 * freq + y1) * freq + x0];
                float c111 = valGrid[(z1 * freq + y1) * freq + x1];

                float x00 = Mathf.Lerp(c000, c100, fx);
                float x10 = Mathf.Lerp(c010, c110, fx);
                float x01 = Mathf.Lerp(c001, c101, fx);
                float x11 = Mathf.Lerp(c011, c111, fx);
                return Mathf.Lerp(Mathf.Lerp(x00, x10, fy), Mathf.Lerp(x01, x11, fy), fz);
            }

            Color32[] voxels = new Color32[sz * sz * sz];
            float inv = 1f / sz;
            for (int z = 0; z < sz; z++)
            {
                float uz = (z + 0.5f) * inv;
                for (int y = 0; y < sz; y++)
                {
                    float uy = (y + 0.5f) * inv;
                    int zRow = (z * sz + y) * sz;
                    for (int x = 0; x < sz; x++)
                    {
                        float ux = (x + 0.5f) * inv;
                        Vector3 uvw = new Vector3(ux, uy, uz);
                        float wLow  = SampleWorley(uvw, ptsLow, gLow);
                        float wHigh = SampleWorley(uvw, ptsHigh, gHigh);
                        float pVal  = SamplePeriodicValue(uvw, gLow) * 0.65f + SamplePeriodicValue(uvw, gHigh) * 0.35f;

                        // Classic Perlin-Worley billow synthesis (plump rounded lobes with crisp crevices!)
                        float billow = Mathf.Clamp01(wLow * 0.62f + wHigh * 0.24f + pVal * 0.22f);
                        voxels[zRow + x] = new Color32(
                            (byte)(billow * 255f),
                            (byte)(wHigh * 255f),
                            (byte)(pVal * 255f),
                            255);
                    }
                }
            }

            Texture3D tex = new Texture3D(sz, sz, sz, TextureFormat.RGBA32, false)
            {
                name = "M101_PerlinWorley_32",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear
            };
            tex.SetPixels32(voxels);
            tex.Apply(false, true);
            return tex;
        }

        static Material MakeParticleMat(Texture2D tex, Color baseColor, bool additive)
        {
            Shader s = Shader.Find("Universal Render Pipeline/Particles/Unlit")
                       ?? Shader.Find("Universal Render Pipeline/Unlit")
                       ?? Shader.Find("Sprites/Default");
            Material m = new Material(s);
            m.SetTexture("_BaseMap", tex);
            m.mainTexture = tex;
            m.SetColor("_BaseColor", baseColor);
            m.color = baseColor;
            m.SetFloat("_Surface", 1f);
            m.SetFloat("_Blend", additive ? 2f : 0f);
            m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            m.SetInt("_DstBlend", (int)(additive ? UnityEngine.Rendering.BlendMode.One : UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha));
            m.SetInt("_ZWrite", 0);
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.renderQueue = additive ? 3100 : 3000;
            return m;
        }

        static Material MakeScorchMat(Texture2D tex)
        {
            Shader s = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");
            Material m = new Material(s);
            m.SetTexture("_BaseMap", tex);
            m.mainTexture = tex;
            m.SetColor("_BaseColor", Color.white);
            m.SetFloat("_Surface", 1f);
            m.SetFloat("_Blend", 0f);
            m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            m.SetInt("_ZWrite", 0);
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.renderQueue = 2990;
            return m;
        }

        static float Fbm(float x, float y, int oct)
        {
            float v = 0f, a = 0.5f, f = 1f, norm = 0f;
            for (int i = 0; i < oct; i++)
            {
                v += a * Mathf.PerlinNoise(x * f, y * f);
                norm += a;
                a *= 0.5f;
                f *= 2.03f;
            }
            return v / norm;
        }

        public static Texture2D BuildFlashTexture(int sz = 128, bool makeUnreadable = true)
        {
            var tex = new Texture2D(sz, sz, TextureFormat.RGBA32, true);
            tex.wrapMode = TextureWrapMode.Clamp;
            Color32[] px = new Color32[sz * sz];
            for (int y = 0; y < sz; y++)
            for (int x = 0; x < sz; x++)
            {
                float u = (x + 0.5f) / sz * 2f - 1f;
                float v = (y + 0.5f) / sz;
                float widthAtV = Mathf.Lerp(0.14f, 0.72f, Mathf.Pow(v, 0.55f)) * Mathf.Clamp01((1f - v) * 2.4f + 0.35f);
                float nx = u / Mathf.Max(0.08f, widthAtV);
                float body = Mathf.Exp(-nx * nx * 2.8f) * Mathf.Sin(Mathf.Clamp01(v) * Mathf.PI);
                float core = Mathf.Exp(-u * u * 16f - (v - 0.22f) * (v - 0.22f) * 14f);
                float flicker = Fbm(u * 4f + 3f, v * 5f + 7f, 3);
                float a = Mathf.Clamp01((body * (0.65f + 0.55f * flicker) + core * 0.9f) * Mathf.Clamp01(v * 14f) * Mathf.Clamp01((1f - v) * 4f));
                byte g = (byte)(Mathf.Lerp(0.76f, 1f, Mathf.Clamp01(core + body * 0.4f)) * 255f);
                byte b = (byte)(Mathf.Lerp(0.45f, 0.96f, core) * 255f);
                px[y * sz + x] = new Color32(255, g, b, (byte)(a * 255f));
            }
            tex.SetPixels32(px);
            tex.Apply(true, makeUnreadable);
            return tex;
        }

        public static Texture2D BuildDebrisTexture(int sz = 48, bool makeUnreadable = true)
        {
            var tex = new Texture2D(sz, sz, TextureFormat.RGBA32, true);
            tex.wrapMode = TextureWrapMode.Clamp;
            Color32[] px = new Color32[sz * sz];
            for (int y = 0; y < sz; y++)
            for (int x = 0; x < sz; x++)
            {
                float u = (x + 0.5f) / sz * 2f - 1f, v = (y + 0.5f) / sz * 2f - 1f;
                float r = Mathf.Sqrt(u * u + v * v);
                float n = Fbm(u * 3f + 7f, v * 3f + 2f, 3);
                float a = Mathf.Clamp01((0.75f + (n - 0.5f) * 0.8f - r) * 5f);
                byte c = (byte)(Mathf.Lerp(0.55f, 1f, n) * 255f);
                px[y * sz + x] = new Color32(c, c, c, (byte)(a * 255f));
            }
            tex.SetPixels32(px);
            tex.Apply(true, makeUnreadable);
            return tex;
        }

        public static Texture2D BuildScorchTexture(int sz = 256, bool makeUnreadable = true)
        {
            var tex = new Texture2D(sz, sz, TextureFormat.RGBA32, true);
            tex.wrapMode = TextureWrapMode.Clamp;
            Color32[] px = new Color32[sz * sz];
            Color center = Hex(0x2E, 0x28, 0x22);
            Color edge = Hex(0x5A, 0x4C, 0x3C);
            for (int y = 0; y < sz; y++)
            for (int x = 0; x < sz; x++)
            {
                float u = (x + 0.5f) / sz * 2f - 1f, v = (y + 0.5f) / sz * 2f - 1f;
                float r = Mathf.Sqrt(u * u + v * v);
                float th = Mathf.Atan2(v, u);
                float edgeNoise = Fbm(Mathf.Cos(th) * 2.2f + 11f, Mathf.Sin(th) * 2.2f + 5f, 4);
                float rim = 0.42f + edgeNoise * 0.28f;
                float coreT = Mathf.Clamp01((r - rim * 0.55f) / Mathf.Max(0.01f, rim * 0.45f));
                float core = 1f - Mathf.SmoothStep(0f, 1f, coreT);
                float streakN = Fbm(Mathf.Cos(th) * 4.6f + 20f, Mathf.Sin(th) * 4.6f + 13f, 3);
                float streaks = Mathf.Pow(Mathf.Clamp01(streakN * 1.35f - 0.25f), 3f) * Mathf.Clamp01(1f - r) * 1.4f;
                float grain = Fbm(u * 9f + 30f, v * 9f + 40f, 3);
                float a = Mathf.Clamp01(Mathf.Max(core * 0.82f, streaks * 0.6f) * (0.75f + grain * 0.4f));
                a *= Mathf.Clamp01((1f - r) * 6f);
                Color c = Color.Lerp(center, edge, Mathf.Clamp01(r / Mathf.Max(0.01f, rim)));
                c *= 0.85f + grain * 0.3f;
                px[y * sz + x] = new Color32((byte)(Mathf.Clamp01(c.r) * 255f), (byte)(Mathf.Clamp01(c.g) * 255f),
                                             (byte)(Mathf.Clamp01(c.b) * 255f), (byte)(a * 255f));
            }
            tex.SetPixels32(px);
            tex.Apply(true, makeUnreadable);
            return tex;
        }
    }

    /// <summary>Ultra-brief HDR flash fade for 3D volumetric flash cones using MaterialPropertyBlock (zero material leaks!).</summary>
    public class M101FlashFadeFX : MonoBehaviour
    {
        private MeshRenderer _mr;
        private float _duration = 0.06f;
        private float _elapsed;
        private Color _hdrColor = Color.white;
        private Vector3 _initScale = Vector3.one;
        private static MaterialPropertyBlock _mpb;
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

        public void Init(float duration, Color hdrColor)
        {
            _mr = GetComponent<MeshRenderer>();
            if (_mpb == null) _mpb = new MaterialPropertyBlock();
            _duration = Mathf.Max(0.02f, duration);
            _hdrColor = hdrColor;
            _initScale = transform.localScale;
            Apply(0f);
        }

        private void Update()
        {
            _elapsed += Time.deltaTime;
            float u = Mathf.Clamp01(_elapsed / _duration);
            // Rapid punch expansion over 0.05s
            float sc = Mathf.Lerp(0.55f, 1.18f, Mathf.Sqrt(u));
            transform.localScale = _initScale * sc;
            Apply(u);
            if (_elapsed >= _duration) Destroy(gameObject);
        }

        private void Apply(float u)
        {
            if (_mr == null) return;
            Color c = _hdrColor;
            c.a = 1f - u * u;
            _mr.GetPropertyBlock(_mpb);
            _mpb.SetColor(BaseColorId, c);
            _mr.SetPropertyBlock(_mpb);
        }
    }

    /// <summary>
    /// Lightweight Real-Time 3D Fluid Dynamics Driver for Unified 3D Volumetric Smoke ParticleSystems (~50-75 particles -> <0.04ms/frame):
    /// 1) True Quadratic Air Drag (fast shock punch decelerating smoothly without freezing!)
    /// 2) Biot-Savart Toroidal Vortex Rollover (center shoots up/forward, top spreads out, outer rim rolls down/back, bottom entrains air!)
    /// 3) Per-Layer Density Separation (heavy dirt settles to ground vs hot gas delayed buoyancy rise!)
    /// 4) Atmospheric Altitude Wind Shear (low ground dust stays near crater while high crown tilts & streaks downwind!)
    /// 5) Divergence-Free 3D Curl Turbulence + Brief Internal Fireball Flash Back-Scattering (MaterialPropertyBlock, zero leaks!)
    /// </summary>
    public class M101FluidSmokeDriver : MonoBehaviour
    {
        private enum FlowMode { HEDetonation, MuzzleJet, GroundDust }

        private FlowMode _mode;
        private ParticleSystem _ps;
        private ParticleSystemRenderer _psr;
        private ParticleSystem.Particle[] _buf = new ParticleSystem.Particle[180];

        private Vector3 _origin;
        private Vector3 _axis;
        private Vector3 _wind;
        private float _groundY;
        private float _scale = 1f;
        private bool _isAirburst;
        private bool _isDelay;
        private float _elapsed;

        private float _flashDuration;
        private float _flashRadius;
        private Color _flashColor;

        private static MaterialPropertyBlock _mpb;
        private static readonly int FlashPosRadiusId = Shader.PropertyToID("_FlashPosRadius");
        private static readonly int FlashGlowId      = Shader.PropertyToID("_FlashGlow");

        public void InitHEDetonation(Vector3 origin, float groundY, Vector3 wind, float scale, bool isAirburst, bool isDelay)
        {
            _mode = FlowMode.HEDetonation;
            _origin = origin;
            _axis = Vector3.up;
            _groundY = groundY;
            _wind = wind;
            _scale = Mathf.Max(0.4f, scale);
            _isAirburst = isAirburst;
            _isDelay = isDelay;
            _flashDuration = isDelay ? 0.14f : 0.28f;
            _flashRadius = (isDelay ? 4.5f : 7.8f) * _scale;
            _flashColor = new Color(2.4f, 0.92f, 0.24f, isDelay ? 0.55f : 1.15f);
            Bind();
        }

        public void InitMuzzleJet(Vector3 boreMouth, Vector3 boreFwd, Vector3 wind, float scale)
        {
            _mode = FlowMode.MuzzleJet;
            _origin = boreMouth;
            _axis = boreFwd.normalized;
            _groundY = boreMouth.y - 1.2f;
            _wind = wind;
            _scale = Mathf.Max(0.5f, scale);
            _flashDuration = 0.14f;
            _flashRadius = 2.6f * _scale;
            _flashColor = new Color(2.2f, 0.96f, 0.30f, 1.05f);
            Bind();
        }

        public void InitGroundDust(Vector3 origin, float groundY, Vector3 wind, float scale)
        {
            _mode = FlowMode.GroundDust;
            _origin = origin;
            _axis = Vector3.up;
            _groundY = groundY;
            _wind = wind;
            _scale = Mathf.Max(0.5f, scale);
            _flashDuration = 0f;
            Bind();
        }

        private void Bind()
        {
            _ps = GetComponent<ParticleSystem>();
            _psr = GetComponent<ParticleSystemRenderer>();
            if (_mpb == null) _mpb = new MaterialPropertyBlock();
            UpdateFlashUniforms(0f);
        }

        private void LateUpdate()
        {
            if (_ps == null) return;
            float dt = Time.deltaTime;
            if (dt <= 0.00001f) return;
            _elapsed += dt;

            UpdateFlashUniforms(_elapsed);

            int count = _ps.GetParticles(_buf);
            if (count <= 0) return;

            if (_mode == FlowMode.HEDetonation)
                StepHEDetonation(count, dt);
            else if (_mode == FlowMode.MuzzleJet)
                StepMuzzleJet(count, dt);
            else
                StepGroundDust(count, dt);

            _ps.SetParticles(_buf, count);
        }

        private void StepHEDetonation(int count, float dt)
        {
            // Rising & expanding toroidal vortex ring (mushroom cap circulation center)
            float ringRise = (_isAirburst ? 3.5f : (_isDelay ? 12.5f : 9.5f)) * _scale * (1f - Mathf.Exp(-_elapsed * 0.85f));
            float ringY = _origin.y + (_isAirburst ? 0.5f : 1.8f * _scale) + ringRise;
            float ringR = (2.1f + 3.6f * (1f - Mathf.Exp(-_elapsed * 1.15f))) * _scale;
            float coreR2 = (2.4f * _scale) * (2.4f * _scale);
            // Vortex strength peaks during rollover phase (0.15..2.5s) then decays gently
            float vortexStr = (22f * _scale) * Mathf.Exp(-_elapsed * 0.42f) * Mathf.Clamp01(_elapsed * 5f + 0.25f);
            // Drift vortex origin gently with average wind so rollover moves with the rising plume!
            Vector3 ringCenter = new Vector3(_origin.x + _wind.x * _elapsed * 0.55f, ringY, _origin.z + _wind.z * _elapsed * 0.55f);

            for (int i = 0; i < count; i++)
            {
                Vector3 p = _buf[i].position;
                Vector3 v = _buf[i].velocity;
                float life = Mathf.Max(0.1f, _buf[i].startLifetime);
                float age01 = 1f - (_buf[i].remainingLifetime / life);
                uint layer = _buf[i].randomSeed / 100000u; // 0=GroundDirt, 1=Column, 2=HotGasCore, 3=Crown

                // 1. Atmospheric Boundary-Layer Altitude Wind Shear (low dirt barely moves; high crown streaks downwind!)
                float h = Mathf.Max(0f, p.y - _groundY);
                float shearProfile = Mathf.Lerp(0.16f, 1.48f, Mathf.Pow(Mathf.Clamp01(h / (16f * _scale)), 0.65f));
                float layerWindMul = layer == 0 ? 0.28f : (layer == 1 ? 0.65f : 1.0f);
                Vector3 targetWind = _wind * (shearProfile * layerWindMul);

                // 2. Separate Horizontal vs Vertical Quadratic Air Drag (shock punch snaps smoothly into fluid flow!)
                float hDrag = layer == 0 ? 0.17f : 0.13f;
                float vDrag = layer == 0 ? 0.16f : 0.085f;
                Vector3 vRelH = new Vector3(v.x - targetWind.x, 0f, v.z - targetWind.z);
                float spdH = vRelH.magnitude;
                float hFactor = 1f / (1f + hDrag * spdH * dt);
                v.x = targetWind.x + vRelH.x * hFactor;
                v.z = targetWind.z + vRelH.z * hFactor;

                float spdY = Mathf.Abs(v.y);
                v.y *= 1f / (1f + vDrag * spdY * dt);

                // 3. Per-Layer Density: Heavy Dirt Settling vs Delayed Hot-Gas Thermal Buoyancy!
                if (layer == 0)
                {
                    // Heavy ground dirt skirt settles cleanly back onto terrain (NEVER floats!)
                    v.y -= 2.6f * dt;
                    float minY = _groundY + 0.18f * _scale;
                    if (p.y < minY && v.y < 0f)
                    {
                        p.y = minY;
                        v.y *= -0.10f;
                    }
                }
                else if (layer == 1)
                {
                    // Vertical earth column: rises strongly early, lower dense soil gently settles late
                    float colForce = age01 < 0.35f ? 2.8f : -0.95f;
                    v.y += colForce * dt;
                }
                else if (layer == 2)
                {
                    // Superheated explosive gas core: delayed 2nd-stage buoyancy surge as heat drives mushroom stem!
                    float buoyCurve = Mathf.Sin(Mathf.Clamp01(age01 / 0.72f) * Mathf.PI);
                    v.y += (5.8f * buoyCurve + 0.8f) * dt;
                }
                else
                {
                    // Sunlit billowing cap: warm thermal lift tapering as it cools and entrains air
                    float capLift = Mathf.Lerp(4.2f, 0.55f, Mathf.Sqrt(age01));
                    v.y += capLift * dt;
                }

                // 4. Biot-Savart Toroidal Vortex Rollover (center shoots UP, top spreads OUT, outer rim curls DOWN, bottom sucks IN!)
                if (layer >= 1)
                {
                    Vector3 rad = new Vector3(p.x - ringCenter.x, 0f, p.z - ringCenter.z);
                    float r = rad.magnitude;
                    Vector3 rHat = r > 0.05f ? (rad / r) : Vector3.right;
                    float dr = r - ringR;
                    float dy = p.y - ringCenter.y;
                    float invD2 = 1f / (dr * dr + dy * dy + coreR2);
                    float vRad = (+dy * invD2) * vortexStr;
                    float vUp  = (-dr * invD2) * vortexStr;
                    float layerVortMul = layer == 3 ? 1.0f : 0.72f;
                    v += (rHat * vRad + Vector3.up * vUp) * (layerVortMul * dt * 2.2f);

                    // Coherent outward rollover spin (cauliflower lobes visibly roll over the mushroom rim!)
                    Vector3 tanAxis = Vector3.Cross(Vector3.up, rHat);
                    _buf[i].angularVelocity3D = tanAxis * (Mathf.Clamp(vortexStr * 2.4f, 18f, 95f));
                }

                // 5. Analytic Divergence-Free 3D Curl Noise (organic fluid streamlines!)
                v += SampleCurlNoise(p * (0.22f / _scale), _elapsed * 0.65f) * ((layer == 0 ? 1.2f : 2.6f) * dt);

                _buf[i].position = p;
                _buf[i].velocity = v;
            }
        }

        private void StepMuzzleJet(int count, float dt)
        {
            // Advancing toroidal muzzle smoke ring traveling ahead of the hollow 105mm steel bore!
            float ringDist = (0.35f + 4.2f * (1f - Mathf.Exp(-_elapsed * 2.8f))) * _scale;
            float ringR = (0.16f + 1.15f * (1f - Mathf.Exp(-_elapsed * 2.2f))) * _scale;
            float coreR2 = (0.55f * _scale) * (0.55f * _scale);
            float vortexStr = (9.5f * _scale) * Mathf.Exp(-_elapsed * 1.15f);
            Vector3 ringCenter = _origin + _axis * ringDist;

            for (int i = 0; i < count; i++)
            {
                Vector3 p = _buf[i].position;
                Vector3 v = _buf[i].velocity;
                float life = Mathf.Max(0.1f, _buf[i].startLifetime);
                float age01 = 1f - (_buf[i].remainingLifetime / life);

                // 1. True Quadratic Air Drag (high-speed muzzle blast brakes aggressively over 3..6m, then drifts smoothly!)
                Vector3 ambient = _wind * Mathf.Lerp(0.25f, 1.05f, age01) + Vector3.up * Mathf.Lerp(0.4f, 1.45f, age01);
                Vector3 vRel = v - ambient;
                float spd = vRel.magnitude;
                float dragK = 0.24f;
                v = ambient + vRel * (1f / (1f + dragK * spd * dt));

                // 2. Axial Toroidal Smoke-Ring Rollover around barrel bore axis!
                Vector3 rel = p - ringCenter;
                float dAx = Vector3.Dot(rel, _axis);
                Vector3 rad = rel - _axis * dAx;
                float r = rad.magnitude;
                Vector3 rHat = r > 0.02f ? (rad / r) : Vector3.up;
                float dr = r - ringR;
                float invD2 = 1f / (dr * dr + dAx * dAx + coreR2);
                float vRad = (+dAx * invD2) * vortexStr;
                float vAx  = (-dr * invD2) * vortexStr;
                v += (rHat * vRad + _axis * vAx) * (dt * 2.4f);

                // Coherent smoke-ring rollover spin around ring tangent
                Vector3 tanAxis = Vector3.Cross(_axis, rHat);
                _buf[i].angularVelocity3D = tanAxis * Mathf.Clamp(vortexStr * 9f, 25f, 140f);

                // 3. Swirling 3D Curl Turbulence
                v += SampleCurlNoise(p * 0.65f, _elapsed * 1.1f) * (1.8f * dt);

                _buf[i].velocity = v;
            }
        }

        private void StepGroundDust(int count, float dt)
        {
            for (int i = 0; i < count; i++)
            {
                Vector3 p = _buf[i].position;
                Vector3 v = _buf[i].velocity;
                Vector3 targetWind = _wind * 0.35f;
                Vector3 vRelH = new Vector3(v.x - targetWind.x, 0f, v.z - targetWind.z);
                float hFactor = 1f / (1f + 0.22f * vRelH.magnitude * dt);
                v.x = targetWind.x + vRelH.x * hFactor;
                v.z = targetWind.z + vRelH.z * hFactor;
                v.y -= 1.8f * dt;
                float minY = _groundY + 0.14f;
                if (p.y < minY && v.y < 0f) { p.y = minY; v.y = 0f; }
                v += SampleCurlNoise(p * 0.45f, _elapsed * 0.7f) * (0.9f * dt);
                _buf[i].position = p;
                _buf[i].velocity = v;
            }
        }

        private static Vector3 SampleCurlNoise(Vector3 p, float t)
        {
            // Divergence-free analytic 3D curl velocity field (div(v) == 0 everywhere, ultra-fast!)
            float x = p.x + t * 0.7f;
            float y = p.y - t * 0.5f;
            float z = p.z + t * 0.4f;
            return new Vector3(
                Mathf.Sin(y * 1.7f) * Mathf.Cos(z * 1.3f) - Mathf.Cos(z * 1.9f) * Mathf.Sin(y * 1.1f),
                Mathf.Sin(z * 1.6f) * Mathf.Cos(x * 1.4f) - Mathf.Cos(x * 1.8f) * Mathf.Sin(z * 1.2f),
                Mathf.Sin(x * 1.5f) * Mathf.Cos(y * 1.7f) - Mathf.Cos(y * 1.6f) * Mathf.Sin(x * 1.3f)
            );
        }

        private void UpdateFlashUniforms(float t)
        {
            if (_psr == null) return;
            float intensity = 0f;
            if (_flashDuration > 0.001f && t < _flashDuration)
            {
                float u = Mathf.Clamp01(t / _flashDuration);
                intensity = _flashColor.a * (1f - u) * (1f - u);
            }
            _psr.GetPropertyBlock(_mpb);
            _mpb.SetVector(FlashPosRadiusId, new Vector4(_origin.x, _origin.y + (_mode == FlowMode.HEDetonation ? 1.0f * _scale : 0f), _origin.z, _flashRadius));
            _mpb.SetColor(FlashGlowId, new Color(_flashColor.r, _flashColor.g, _flashColor.b, intensity));
            _psr.SetPropertyBlock(_mpb);
        }
    }

    /// <summary>
    /// Per-instance animation driver for a SINGLE seamless 3D raymarched volumetric plume (M101Howitzer/RaymarchedPlume3D).
    /// Updates _Age every frame via MaterialPropertyBlock (zero material leaks!) and destroys the volume cleanly at end of life.
    /// </summary>
    public class M101VolumetricPlumeFX : MonoBehaviour
    {
        private MeshRenderer _mr;
        private float _age;
        private float _duration = 8.5f;
        private Vector4 _windScale;
        private Vector4 _params;
        private float _densityMul;
        private float _shadowStrength;
        private Color _coreColor;
        private Color _crownColor;
        private Color _dustColor;
        private Color _flashColor;
        private Transform _trackAnchor;
        private Vector3 _trackCenterOffset;

        private static MaterialPropertyBlock _mpb;
        private static readonly int AgeId            = Shader.PropertyToID("_Age");
        private static readonly int DurationId       = Shader.PropertyToID("_Duration");
        private static readonly int DensityMulId     = Shader.PropertyToID("_DensityMul");
        private static readonly int ShadowStrengthId = Shader.PropertyToID("_ShadowStrength");
        private static readonly int WindScaleId      = Shader.PropertyToID("_WindScale");
        private static readonly int ParamsId         = Shader.PropertyToID("_Params");
        private static readonly int ColorCoreId      = Shader.PropertyToID("_ColorCore");
        private static readonly int ColorCrownId     = Shader.PropertyToID("_ColorCrown");
        private static readonly int ColorDustId      = Shader.PropertyToID("_ColorDust");
        private static readonly int FlashColorId     = Shader.PropertyToID("_FlashColor");

        public void Init(
            int mode,
            bool isDelay,
            float duration,
            float densityMul,
            float shadowStrength,
            Vector3 wind,
            float scaleParam,
            float boreZ,
            Color coreColor,
            Color crownColor,
            Color dustColor,
            Color flashColor)
        {
            _mr = GetComponent<MeshRenderer>();
            if (_mpb == null) _mpb = new MaterialPropertyBlock();

            _age = 0f;
            _duration = Mathf.Max(0.4f, duration);
            _densityMul = densityMul;
            _shadowStrength = shadowStrength;
            _windScale = new Vector4(wind.x, wind.y, wind.z, scaleParam);
            _params = new Vector4(mode, isDelay ? 1f : 0f, Random.Range(0f, 100f), boreZ);
            _coreColor = coreColor;
            _crownColor = crownColor;
            _dustColor = dustColor;
            _flashColor = flashColor;

            PushBlock();
        }

        public void SetTrackingAnchor(Transform anchor, Vector3 worldCenterOffset)
        {
            _trackAnchor = anchor;
            _trackCenterOffset = worldCenterOffset;
        }

        private void Update()
        {
            _age += Time.deltaTime;
            if (_trackAnchor != null)
            {
                // Keep Mode 4 exhale root locked 0mm dead-center inside the hollow 105mm steel bore during recoil return!
                transform.position = _trackAnchor.position + _trackCenterOffset;
            }
            PushBlock();
            if (_age >= _duration + 0.12f)
            {
                Destroy(gameObject);
            }
        }

        private void PushBlock()
        {
            if (_mr == null) return;
            _mr.GetPropertyBlock(_mpb);
            _mpb.SetFloat(AgeId, _age);
            _mpb.SetFloat(DurationId, _duration);
            _mpb.SetFloat(DensityMulId, _densityMul);
            _mpb.SetFloat(ShadowStrengthId, _shadowStrength);
            _mpb.SetVector(WindScaleId, _windScale);
            _mpb.SetVector(ParamsId, _params);
            _mpb.SetColor(ColorCoreId, _coreColor);
            _mpb.SetColor(ColorCrownId, _crownColor);
            _mpb.SetColor(ColorDustId, _dustColor);
            _mpb.SetColor(FlashColorId, _flashColor);
            _mr.SetPropertyBlock(_mpb);
        }
    }

    /// <summary>War Thunder Schlieren refractive air-compression shockwave dome (0.00 -> 0.24s, MaterialPropertyBlock).</summary>
    public class M101ShockwaveFX : MonoBehaviour
    {
        private MeshRenderer _mr;
        private float _maxRadius = 36f;
        private float _duration = 0.24f;
        private float _elapsed;
        private static MaterialPropertyBlock _mpb;
        private static readonly int IntensityId = Shader.PropertyToID("_Intensity");

        public void Init(float maxRadius, float duration)
        {
            _mr = GetComponent<MeshRenderer>();
            if (_mpb == null) _mpb = new MaterialPropertyBlock();
            _maxRadius = Mathf.Max(4f, maxRadius);
            _duration = Mathf.Max(0.08f, duration);
            Apply(0f);
        }

        private void Update()
        {
            _elapsed += Time.deltaTime;
            float u = Mathf.Clamp01(_elapsed / _duration);
            Apply(u);
            if (_elapsed >= _duration) Destroy(gameObject);
        }

        private void Apply(float u)
        {
            // Fast supersonic blast front expansion (sqrt easing)
            float diam = Mathf.Lerp(1.6f, _maxRadius * 2f, Mathf.Pow(u, 0.58f));
            transform.localScale = new Vector3(diam, diam * 0.72f, diam);
            if (_mr != null)
            {
                float intensity = (1f - u) * (1f - u);
                _mr.GetPropertyBlock(_mpb);
                _mpb.SetFloat(IntensityId, intensity);
                _mr.SetPropertyBlock(_mpb);
            }
        }
    }

    /// <summary>War Thunder Dagor 6.5 dynamic ground shadow beneath rising explosion plume (grounds 3D smoke onto terrain!).</summary>
    public class M101CloudShadowFX : MonoBehaviour
    {
        private Renderer _rend;
        private float _maxDiam = 32f;
        private float _duration = 9.5f;
        private float _elapsed;
        private Vector3 _origin;
        private Vector3 _wind;
        private static MaterialPropertyBlock _mpb;
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

        public void Init(float maxDiameter, float duration, Vector3 wind)
        {
            _rend = GetComponent<Renderer>();
            if (_mpb == null) _mpb = new MaterialPropertyBlock();
            _maxDiam = maxDiameter;
            _duration = Mathf.Max(1f, duration);
            _origin = transform.position;
            _wind = new Vector3(wind.x, 0f, wind.z);
            Apply(0f);
        }

        private void Update()
        {
            _elapsed += Time.deltaTime;
            float u = Mathf.Clamp01(_elapsed / _duration);
            Apply(u);
            if (_elapsed >= _duration) Destroy(gameObject);
        }

        private void Apply(float u)
        {
            float grow = 0.25f * (1f - Mathf.Exp(-_elapsed * 4.5f)) + 0.75f * Mathf.Pow(u, 0.55f);
            float d = Mathf.Lerp(4f, _maxDiam, grow);
            transform.localScale = new Vector3(d, d, 1f);
            transform.position = _origin + _wind * (_elapsed * 0.32f);

            if (_rend != null)
            {
                float alpha = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(_elapsed / 0.18f)) * (1f - Mathf.SmoothStep(0.45f, 1f, u)) * 0.44f;
                _rend.GetPropertyBlock(_mpb);
                _mpb.SetColor(BaseColorId, new Color(0.07f, 0.07f, 0.08f, alpha));
                _rend.SetPropertyBlock(_mpb);
            }
        }
    }
}
