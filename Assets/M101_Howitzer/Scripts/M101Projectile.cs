using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace M101Howitzer
{
    /// <summary>
    /// Real-Time Zero-Tunneling 105mm M1 HE Artillery Projectile:
    /// - RK4 exterior ballistics (G1 Mach drag + altitude air density + 3D wind)
    /// - Swept Physics.SphereCast(prevPos -> nextPos) prevents tunneling even at 472 m/s (Mach 1.38)
    /// - Supports PD (Super-Quick), DELAY (0.05s penetration), and VT (12m Proximity Airburst) fuzes
    /// - Dual Damage: Cover-occluded Overpressure Blast (18m) + 96-Ray Steel Fragmentation (80m)
    /// - Multi-Stage 105mm Blast FX (Flash, Expanding Shockwave Ring, 28m Dirt Plume, Permanent Crater) + Speed-of-Sound (343 m/s) Delayed Thunder!
    /// </summary>
    public struct DetonationReport
    {
        public Vector3 impactPos;
        public float horizDist;
        public float flightTime;
        public ArtilleryFuzeType fuze;
        public bool isAirburst;
        public bool isDelayInternal;
        public int hitTargets;
        public int destroyedTargets;
    }

    public class M101Projectile : MonoBehaviour
    {
        public static M101Projectile ActiveTrackedShell { get; private set; }
        public static Vector3 LastImpactPoint { get; private set; }
        public static float LastImpactTime { get; private set; } = -999f;
        public static string LastImpactSummary { get; private set; } = "아직 착탄 기록 없음";
        public static System.Action<DetonationReport> OnShellDetonated;

        public float blastRadius = 22f;
        public float shrapnelRadius = 80f;
        public float maxOverpressureDamage = 520f;
        public float blastForce = 1800f;
        public float vtBurstHeight = 12f;

        // Live flight telemetry
        public Vector3 Velocity { get; private set; }
        public float ElapsedFlightTime { get; private set; }
        public float MaxAltitude { get; private set; }
        public Vector3 LaunchOrigin { get; private set; }
        public bool HasDetonated { get; private set; }

        private Vector3 _wind;
        private BallisticScaleMode _scaleMode = BallisticScaleMode.CompactRange;
        private ArtilleryFuzeType _fuze = ArtilleryFuzeType.PointDetonating_PD;
        private bool _launched;
        private bool _delayArmed;
        private float _delayTimer;
        private Collider _directHitCollider;
        private bool _isDelayInternal;
        private int _shellLayerMask;

        // Sub-frame physics-to-render interpolation state (eliminates 50Hz vs 144Hz stutter!)
        private Vector3 _prevPhysicsPos;
        private Vector3 _currPhysicsPos;
        private Quaternion _prevPhysicsRot;
        private Quaternion _currPhysicsRot;

        private static AudioClip _sharedImpactClip;

        public void Launch(
            Vector3 initialVelocity,
            Vector3 wind,
            BallisticScaleMode scaleMode,
            ArtilleryFuzeType fuze)
        {
            LaunchOrigin = transform.position;
            Velocity = initialVelocity;
            _wind = wind;
            _scaleMode = scaleMode;
            _fuze = fuze;
            ElapsedFlightTime = 0f;
            MaxAltitude = transform.position.y;
            _launched = true;
            _shellLayerMask = ~LayerMask.GetMask("Ignore Raycast");

            // Disable any physics collider on the shell itself — swept SphereCast handles zero-tunneling detection!
            foreach (Collider c in GetComponentsInChildren<Collider>())
            {
                c.enabled = false;
            }

            if (Velocity.sqrMagnitude > 0.1f)
            {
                transform.rotation = Quaternion.LookRotation(Velocity.normalized, Vector3.up);
            }

            _prevPhysicsPos = transform.position;
            _currPhysicsPos = transform.position;
            _prevPhysicsRot = transform.rotation;
            _currPhysicsRot = transform.rotation;

            ActiveTrackedShell = this;
            Destroy(gameObject, 105f);
        }

        private void Update()
        {
            if (!_launched || HasDetonated) return;

            // Silky-smooth sub-frame render interpolation between FixedUpdate physics ticks (60/120/144Hz!)
            float alpha = Mathf.Clamp01((Time.time - Time.fixedTime) / Mathf.Max(0.0001f, Time.fixedDeltaTime));
            transform.position = Vector3.Lerp(_prevPhysicsPos, _currPhysicsPos, alpha);
            transform.rotation = Quaternion.Slerp(_prevPhysicsRot, _currPhysicsRot, alpha);
        }

        private void FixedUpdate()
        {
            if (!_launched || HasDetonated) return;

            float dt = Time.fixedDeltaTime;
            ElapsedFlightTime += dt;

            // Handle Delay Fuze (0.05s penetration through roof/wall/soil before internal detonation!)
            if (_delayArmed)
            {
                _delayTimer -= dt;
                _prevPhysicsPos = _currPhysicsPos;
                _currPhysicsPos += Velocity * dt;
                if (_delayTimer <= 0f)
                {
                    transform.position = _currPhysicsPos;
                    Detonate(_currPhysicsPos, Vector3.up, false, true);
                }
                return;
            }

            Vector3 prevPos = _currPhysicsPos;
            Vector3 nextPos = prevPos;
            Vector3 nextVel = Velocity;

            // Exact RK4 exterior ballistics step (identical to Firing Table solver!)
            M101Ballistics.StepRK4(ref nextPos, ref nextVel, dt, _wind, _scaleMode);

            if (nextPos.y > MaxAltitude) MaxAltitude = nextPos.y;

            Vector3 seg = nextPos - prevPos;
            float segDist = seg.magnitude;

            // 1. Proximity VT Fuze check while descending (triggers clean 12m airburst above ground or targets!)
            if (_fuze == ArtilleryFuzeType.Proximity_VT && ElapsedFlightTime > 0.45f && nextVel.y < -1.0f)
            {
                if (Physics.Raycast(nextPos, Vector3.down, out RaycastHit vtHit, vtBurstHeight, _shellLayerMask, QueryTriggerInteraction.Ignore))
                {
                    if (!IsSelfHowitzer(vtHit.collider))
                    {
                        _prevPhysicsPos = _currPhysicsPos = nextPos;
                        transform.position = nextPos;
                        Velocity = nextVel;
                        Detonate(nextPos, Vector3.up, true, false);
                        return;
                    }
                }
                else if (nextPos.y <= vtBurstHeight)
                {
                    _prevPhysicsPos = _currPhysicsPos = nextPos;
                    transform.position = nextPos;
                    Velocity = nextVel;
                    Detonate(nextPos, Vector3.up, true, false);
                    return;
                }
            }

            // 2. Zero-Tunneling Swept SphereCast along prevPos -> nextPos (handles up to 472 m/s = 9.44m/step!)
            if (segDist > 0.0001f && ElapsedFlightTime > 0.04f)
            {
                RaycastHit[] hits = Physics.SphereCastAll(prevPos, 0.065f, seg / segDist, segDist, _shellLayerMask, QueryTriggerInteraction.Ignore);
                if (hits != null && hits.Length > 0)
                {
                    System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
                    foreach (RaycastHit hit in hits)
                    {
                        if (hit.collider == null || IsSelfHowitzer(hit.collider)) continue;

                        _prevPhysicsPos = _currPhysicsPos = hit.point;
                        transform.position = hit.point;
                        _directHitCollider = hit.collider;

                        if (_fuze == ArtilleryFuzeType.Delay_005s)
                        {
                            // Penetrate 0.05s deeper into structure/ground at reduced speed before internal blast!
                            _delayArmed = true;
                            _delayTimer = 0.05f;
                            _isDelayInternal = true;
                            Velocity = nextVel * 0.28f;
                            return;
                        }

                        Velocity = nextVel;
                        Detonate(hit.point, hit.normal, false, false);
                        return;
                    }
                }
            }

            // Safety floor catch (in case shell flies beyond terrain mesh edge at 12km)
            if (nextPos.y <= 0.02f && ElapsedFlightTime > 0.25f)
            {
                float frac = Mathf.Clamp01((prevPos.y - 0.02f) / Mathf.Max(0.0001f, prevPos.y - nextPos.y));
                Vector3 gHit = Vector3.Lerp(prevPos, nextPos, frac);
                _prevPhysicsPos = _currPhysicsPos = gHit;
                transform.position = gHit;
                Velocity = nextVel;
                Detonate(gHit, Vector3.up, false, _fuze == ArtilleryFuzeType.Delay_005s);
                return;
            }

            _prevPhysicsPos = prevPos;
            _currPhysicsPos = nextPos;
            _prevPhysicsRot = _currPhysicsRot;
            Velocity = nextVel;
            if (Velocity.sqrMagnitude > 0.1f)
            {
                _currPhysicsRot = Quaternion.LookRotation(Velocity.normalized, Vector3.up);
            }
        }

        private static bool IsSelfHowitzer(Collider c)
        {
            return c.GetComponentInParent<M101HowitzerController>() != null;
        }

        private void Detonate(Vector3 pos, Vector3 surfaceNormal, bool isAirburst, bool isDelayInternal)
        {
            if (HasDetonated) return;
            HasDetonated = true;

            float horizDist = Vector2.Distance(new Vector2(LaunchOrigin.x, LaunchOrigin.z), new Vector2(pos.x, pos.z));
            float impactSpeed = Velocity.magnitude;
            float kineticKj = 0.5f * M101Ballistics.ShellMassKg * impactSpeed * impactSpeed / 1000f;

            // Scale visual & physics blast slightly larger in Real 11km mode so 2.1kg TNT looks truly devastating!
            float scaleMul = _scaleMode == BallisticScaleMode.RealWorld11km ? 1.25f : 0.85f;
            float effBlastR = blastRadius * scaleMul;
            float effShrapnelR = shrapnelRadius * scaleMul;
            float effForce = blastForce * scaleMul;

            int destroyedNow = 0;
            int hitTargets = 0;
            HashSet<M101Destructible> damagedSet = new HashSet<M101Destructible>();

            // 1. Direct kinetic impact damage (670+ kJ steel shell penetrating bunker/vehicle!)
            if (_directHitCollider != null)
            {
                M101Destructible directDest = _directHitCollider.GetComponentInParent<M101Destructible>();
                if (directDest != null)
                {
                    bool wasAlive = !directDest.IsDestroyed;
                    float keDamage = Mathf.Clamp(kineticKj * 0.45f, 120f, 650f);
                    directDest.ApplyArtilleryDamage(keDamage, pos, pos, effForce, true, isDelayInternal);
                    damagedSet.Add(directDest);
                    hitTargets++;
                    if (wasAlive && directDest.IsDestroyed) destroyedNow++;
                }
            }

            // 2. Overpressure Shockwave Damage (0 .. effBlastR, inverse-square falloff + cover occlusion check!)
            Collider[] nearby = Physics.OverlapSphere(pos, effBlastR, _shellLayerMask, QueryTriggerInteraction.Ignore);
            foreach (Collider col in nearby)
            {
                if (col == null || IsSelfHowitzer(col)) continue;

                Vector3 targetPt = col.ClosestPointOnBounds(pos);
                float dist = Vector3.Distance(pos, targetPt);
                float normDist = Mathf.Clamp01(dist / effBlastR);
                float falloff = 1f / (1f + 6.5f * normDist * normDist);

                // Cover occlusion raycast: walls/terrain block part of blast overpressure
                bool occluded = false;
                if (dist > 1.2f && Physics.Linecast(pos + Vector3.up * 0.35f, targetPt + Vector3.up * 0.25f, out RaycastHit occHit, _shellLayerMask, QueryTriggerInteraction.Ignore))
                {
                    if (occHit.collider != col && occHit.collider.transform.root != col.transform.root)
                    {
                        occluded = true;
                    }
                }
                float occMul = occluded ? 0.32f : 1.0f;

                M101Destructible dest = col.GetComponentInParent<M101Destructible>();
                if (dest != null && !dest.IsDestroyed)
                {
                    bool wasAlive = !dest.IsDestroyed;
                    float dmg = maxOverpressureDamage * falloff * occMul * (isAirburst ? 0.85f : 1.0f);
                    dest.ApplyArtilleryDamage(dmg, targetPt, pos, effForce * falloff, dist < 2.5f, isDelayInternal);
                    if (damagedSet.Add(dest)) hitTargets++;
                    if (wasAlive && dest.IsDestroyed) destroyedNow++;
                }

                Rigidbody rb = col.attachedRigidbody;
                if (rb != null)
                {
                    rb.AddExplosionForce(effForce * occMul, pos, effBlastR, 1.8f, ForceMode.Impulse);
                }
            }

            // 3. 96-Ray High-Velocity Steel Fragmentation Pattern (15 .. 80m shrapnel lethality!)
            int rayCount = isAirburst ? 110 : 88;
            for (int i = 0; i < rayCount; i++)
            {
                Vector3 dir;
                if (isAirburst)
                {
                    // VT Airburst: dense downward fragmentation cone shredding trenches & roofs!
                    float az = Random.Range(0f, Mathf.PI * 2f);
                    float downAngle = Random.Range(12f, 82f) * Mathf.Deg2Rad;
                    dir = new Vector3(Mathf.Cos(az) * Mathf.Cos(downAngle), -Mathf.Sin(downAngle), Mathf.Sin(az) * Mathf.Cos(downAngle));
                }
                else
                {
                    // Surface impact: butterfly side-spray concentrated 2..38 deg above ground plane!
                    float az = (2f * Mathf.PI * i / rayCount) + Random.Range(-0.04f, 0.04f);
                    float elev = Random.Range(1.5f, 38f) * Mathf.Deg2Rad;
                    dir = new Vector3(Mathf.Cos(az) * Mathf.Cos(elev), Mathf.Sin(elev), Mathf.Sin(az) * Mathf.Cos(elev));
                }

                if (Physics.Raycast(pos + Vector3.up * 0.25f, dir, out RaycastHit fragHit, effShrapnelR, _shellLayerMask, QueryTriggerInteraction.Ignore))
                {
                    if (IsSelfHowitzer(fragHit.collider)) continue;

                    float fragFalloff = Mathf.Clamp01(1f - (fragHit.distance / effShrapnelR));
                    M101Destructible fDest = fragHit.collider.GetComponentInParent<M101Destructible>();
                    if (fDest != null && !fDest.IsDestroyed)
                    {
                        bool wasAlive = !fDest.IsDestroyed;
                        fDest.ApplyArtilleryDamage(42f * fragFalloff, fragHit.point, pos, 280f * fragFalloff, false, false);
                        if (damagedSet.Add(fDest)) hitTargets++;
                        if (wasAlive && fDest.IsDestroyed) destroyedNow++;
                    }
                    else if (fragHit.rigidbody != null)
                    {
                        fragHit.rigidbody.AddForceAtPosition(dir * (180f * fragFalloff), fragHit.point, ForceMode.Impulse);
                    }
                }
            }

            // Record telemetry summary for HUD
            LastImpactPoint = pos;
            LastImpactTime = Time.time;
            string burstTag = isAirburst ? "VT 공중폭발" : (isDelayInternal ? "DELAY 관통폭발" : "PD 지상폭발");
            LastImpactSummary = $"{burstTag} | 거리 {horizDist:0}m | 비행 {ElapsedFlightTime:F1}초 | 탄속 {impactSpeed:0}m/s ({kineticKj:0}kJ) | 타격 {hitTargets} / 파괴 {destroyedNow}";

            OnShellDetonated?.Invoke(new DetonationReport
            {
                impactPos = pos,
                horizDist = horizDist,
                flightTime = ElapsedFlightTime,
                fuze = _fuze,
                isAirburst = isAirburst,
                isDelayInternal = isDelayInternal,
                hitTargets = hitTargets,
                destroyedTargets = destroyedNow
            });

            // 4. Multi-stage 105mm Explosion FX + Crater + Speed-of-Sound Delayed Thunder!
            SpawnMultiStage105mmBlast(pos, surfaceNormal, scaleMul, isAirburst, isDelayInternal);

            if (ActiveTrackedShell == this) ActiveTrackedShell = null;
            Destroy(gameObject);
        }

        private static void SpawnMultiStage105mmBlast(Vector3 pos, Vector3 normal, float scaleMul, bool isAirburst, bool isDelayInternal)
        {
            GameObject fxRoot = new GameObject("M101_105mm_DetonationFX");
            fxRoot.transform.position = pos;

            // A. Blinding Flash Light
            Light flash = fxRoot.AddComponent<Light>();
            flash.type = LightType.Point;
            flash.color = new Color(1f, 0.72f, 0.30f);
            flash.intensity = 140f * scaleMul;
            flash.range = 65f * scaleMul;
            fxRoot.AddComponent<FadeAndDestroyLight>();

            // B. Stage 1 Fireball Burst (stopped before setting duration -> 100% Unity 6 clean!)
            ParticleSystem firePs = fxRoot.AddComponent<ParticleSystem>();
            firePs.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var fMain = firePs.main;
            fMain.playOnAwake = false;
            fMain.duration = 0.5f;
            fMain.loop = false;
            fMain.startLifetime = new ParticleSystem.MinMaxCurve(0.45f, 1.35f);
            fMain.startSpeed = new ParticleSystem.MinMaxCurve(6f * scaleMul, 24f * scaleMul);
            fMain.startSize = new ParticleSystem.MinMaxCurve(1.8f * scaleMul, 5.2f * scaleMul);
            fMain.gravityModifier = 0.15f;
            fMain.startColor = new ParticleSystem.MinMaxGradient(
                new Color(1f, 0.82f, 0.32f, 0.96f),
                new Color(0.95f, 0.34f, 0.08f, 0.90f));
            var fEm = firePs.emission;
            fEm.rateOverTime = 0f;
            fEm.SetBursts(new[] { new ParticleSystem.Burst(0f, 55) });
            var fSh = firePs.shape;
            fSh.shapeType = isAirburst ? ParticleSystemShapeType.Sphere : ParticleSystemShapeType.Hemisphere;
            fSh.radius = 0.9f * scaleMul;
            ApplyParticleMaterial(firePs, new Color(1f, 0.62f, 0.22f, 0.92f));
            firePs.Play();

            // C. Stage 2 Towering 25-35m Dark Dirt & Smoke Plume
            GameObject plumeObj = new GameObject("Dirt_Smoke_Plume");
            plumeObj.transform.SetParent(fxRoot.transform, false);
            plumeObj.transform.localPosition = Vector3.up * 0.2f;
            ParticleSystem plumePs = plumeObj.AddComponent<ParticleSystem>();
            plumePs.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var pMain = plumePs.main;
            pMain.playOnAwake = false;
            pMain.duration = 0.8f;
            pMain.loop = false;
            pMain.startLifetime = new ParticleSystem.MinMaxCurve(2.4f, 5.2f);
            pMain.startSpeed = new ParticleSystem.MinMaxCurve(10f * scaleMul, (isDelayInternal ? 34f : 26f) * scaleMul);
            pMain.startSize = new ParticleSystem.MinMaxCurve(2.2f * scaleMul, 6.8f * scaleMul);
            pMain.gravityModifier = isAirburst ? 0.12f : 0.75f;
            pMain.startColor = new ParticleSystem.MinMaxGradient(
                new Color(0.24f, 0.20f, 0.16f, 0.88f),
                new Color(0.38f, 0.34f, 0.28f, 0.72f));
            var pEm = plumePs.emission;
            pEm.rateOverTime = 0f;
            pEm.SetBursts(new[] { new ParticleSystem.Burst(0.03f, 70) });
            var pSh = plumePs.shape;
            pSh.shapeType = isAirburst ? ParticleSystemShapeType.Sphere : ParticleSystemShapeType.Cone;
            pSh.angle = isDelayInternal ? 18f : 32f;
            pSh.radius = 1.2f * scaleMul;
            ApplyParticleMaterial(plumePs, new Color(0.26f, 0.23f, 0.19f, 0.82f));
            plumePs.Play();

            // D. Stage 3 Expanding Ground/Air Shockwave Ring (reuses static shared URP material + MaterialPropertyBlock -> ZERO leak!)
            GameObject ringObj = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            ringObj.name = "Blast_Shockwave_Ring";
            ringObj.transform.position = pos + Vector3.up * 0.25f;
            ringObj.transform.localScale = new Vector3(1f, 0.08f, 1f);
            Destroy(ringObj.GetComponent<Collider>());
            Material shockMat = GetSharedShockRingMaterial();
            if (shockMat != null)
            {
                ringObj.GetComponent<Renderer>().sharedMaterial = shockMat;
            }
            M101ShockwaveRing ringAnim = ringObj.AddComponent<M101ShockwaveRing>();
            ringAnim.maxRadius = 26f * scaleMul;
            ringAnim.duration = 0.42f;

            // E. Permanent Scorched Blast Crater on Ground (for PD & Delay impacts)
            if (!isAirburst && pos.y < 1.5f)
            {
                SpawnBlastCrater(pos, scaleMul * (isDelayInternal ? 1.35f : 1.0f));
            }

            // F. Speed-of-Sound (343 m/s) Delayed 105mm Impact Thunder + Camera Shake!
            M101DelayedThunder thunder = fxRoot.AddComponent<M101DelayedThunder>();
            thunder.Trigger(pos, scaleMul);

            Destroy(fxRoot, 9.5f);
        }

        private static Material _sharedShockRingMat;
        private static Material _sharedCraterRimMat;
        private static Material _sharedCraterPitMat;
        private static readonly System.Collections.Generic.Dictionary<int, Material> _sharedParticleMats
            = new System.Collections.Generic.Dictionary<int, Material>();

        private static Material GetSharedShockRingMaterial()
        {
            if (_sharedShockRingMat != null) return _sharedShockRingMat;
            Shader unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");
            if (unlit == null) return null;
            _sharedShockRingMat = new Material(unlit);
            _sharedShockRingMat.SetColor("_BaseColor", new Color(0.95f, 0.92f, 0.85f, 0.45f));
            _sharedShockRingMat.color = new Color(0.95f, 0.92f, 0.85f, 0.45f);
            _sharedShockRingMat.SetFloat("_Surface", 1f);
            _sharedShockRingMat.SetFloat("_Blend", 0f);
            _sharedShockRingMat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            _sharedShockRingMat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            _sharedShockRingMat.SetInt("_ZWrite", 0);
            _sharedShockRingMat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            _sharedShockRingMat.renderQueue = 3000;
            return _sharedShockRingMat;
        }

        private static void SpawnBlastCrater(Vector3 pos, float sizeMul)
        {
            GameObject crater = new GameObject("Artillery_Crater");
            crater.transform.position = new Vector3(pos.x, 0.015f, pos.z);

            if (_sharedCraterRimMat == null || _sharedCraterPitMat == null)
            {
                Shader urpLit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
                if (urpLit != null)
                {
                    if (_sharedCraterRimMat == null)
                    {
                        _sharedCraterRimMat = new Material(urpLit);
                        _sharedCraterRimMat.SetColor("_BaseColor", new Color(0.32f, 0.27f, 0.21f));
                        _sharedCraterRimMat.SetFloat("_Smoothness", 0.08f);
                    }
                    if (_sharedCraterPitMat == null)
                    {
                        _sharedCraterPitMat = new Material(urpLit);
                        _sharedCraterPitMat.SetColor("_BaseColor", new Color(0.11f, 0.10f, 0.09f));
                        _sharedCraterPitMat.SetFloat("_Smoothness", 0.05f);
                    }
                }
            }

            // Outer dirt rim mound
            GameObject rim = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            rim.name = "Crater_Rim";
            rim.transform.SetParent(crater.transform, false);
            rim.transform.localPosition = new Vector3(0f, 0.01f, 0f);
            rim.transform.localScale = new Vector3(4.2f * sizeMul, 0.05f, 4.2f * sizeMul);
            Destroy(rim.GetComponent<Collider>());
            if (_sharedCraterRimMat != null) rim.GetComponent<Renderer>().sharedMaterial = _sharedCraterRimMat;

            // Inner charred dark pit
            GameObject pit = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            pit.name = "Crater_Scorch";
            pit.transform.SetParent(crater.transform, false);
            pit.transform.localPosition = new Vector3(0f, 0.028f, 0f);
            pit.transform.localScale = new Vector3(2.8f * sizeMul, 0.055f, 2.8f * sizeMul);
            Destroy(pit.GetComponent<Collider>());
            if (_sharedCraterPitMat != null) pit.GetComponent<Renderer>().sharedMaterial = _sharedCraterPitMat;

            Destroy(crater, 180f);
        }

        private static Texture2D _sharedPuffTex;

        public static Texture2D GetSoftPuffTexture()
        {
            if (_sharedPuffTex != null) return _sharedPuffTex;
            const int sz = 64;
            _sharedPuffTex = new Texture2D(sz, sz, TextureFormat.RGBA32, false);
            _sharedPuffTex.wrapMode = TextureWrapMode.Clamp;
            Color[] px = new Color[sz * sz];
            float half = sz * 0.5f;
            for (int y = 0; y < sz; y++)
            {
                float dy = (y + 0.5f - half) / half;
                for (int x = 0; x < sz; x++)
                {
                    float dx = (x + 0.5f - half) / half;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float a = Mathf.Clamp01(1f - r);
                    a = a * a * (3f - 2f * a);
                    px[y * sz + x] = new Color(1f, 1f, 1f, a);
                }
            }
            _sharedPuffTex.SetPixels(px);
            _sharedPuffTex.Apply();
            return _sharedPuffTex;
        }

        private static void ApplyParticleMaterial(ParticleSystem ps, Color col)
        {
            var r = ps.GetComponent<ParticleSystemRenderer>();
            if (r == null) return;
            Color32 c32 = col;
            int key = (c32.r << 24) | (c32.g << 16) | (c32.b << 8) | c32.a;
            if (!_sharedParticleMats.TryGetValue(key, out Material m) || m == null)
            {
                Shader s = Shader.Find("Universal Render Pipeline/Particles/Unlit")
                           ?? Shader.Find("Universal Render Pipeline/Unlit")
                           ?? Shader.Find("Sprites/Default");
                if (s == null) return;
                m = new Material(s);
                Texture2D puff = GetSoftPuffTexture();
                m.SetTexture("_BaseMap", puff);
                m.mainTexture = puff;
                m.SetColor("_BaseColor", col);
                m.color = col;
                m.SetFloat("_Surface", 1f);
                m.SetFloat("_Blend", 0f);
                m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                m.SetInt("_ZWrite", 0);
                m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                m.renderQueue = 3000;
                _sharedParticleMats[key] = m;
            }
            r.sharedMaterial = m;
        }

        public static AudioClip GetOrCreateImpactThunderClip()
        {
            if (_sharedImpactClip != null) return _sharedImpactClip;
            const int sr = 44100;
            int len = (int)(sr * 2.2f);
            float[] data = new float[len];
            System.Random rng = new System.Random(105105);
            float lp = 0f;
            for (int i = 0; i < len; i++)
            {
                float t = (float)i / sr;
                float env = Mathf.Exp(-t * 2.2f);
                float crack = Mathf.Exp(-t * 18f) * (float)(rng.NextDouble() * 2.0 - 1.0) * 0.7f;
                float sub = Mathf.Sin(2f * Mathf.PI * Mathf.Lerp(76f, 24f, Mathf.Clamp01(t * 0.8f)) * t) * 0.75f;
                float rawN = (float)(rng.NextDouble() * 2.0 - 1.0);
                lp = lp * 0.88f + rawN * 0.12f;
                data[i] = Mathf.Clamp((sub + lp * 0.9f + crack) * env, -1f, 1f);
            }
            _sharedImpactClip = AudioClip.Create("M101_105mm_ImpactThunder", len, 1, sr, false);
            _sharedImpactClip.SetData(data, 0);
            return _sharedImpactClip;
        }
    }

    public class M101ShockwaveRing : MonoBehaviour
    {
        public float maxRadius = 26f;
        public float duration = 0.42f;
        private float _t;
        private Renderer _rend;
        private static MaterialPropertyBlock _mpb;
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorId = Shader.PropertyToID("_Color");

        private void Start()
        {
            _rend = GetComponent<Renderer>();
            if (_mpb == null) _mpb = new MaterialPropertyBlock();
        }

        private void Update()
        {
            _t += Time.deltaTime;
            float u = Mathf.Clamp01(_t / duration);
            float ease = 1f - (1f - u) * (1f - u);
            float diam = Mathf.Lerp(1.2f, maxRadius * 2f, ease);
            transform.localScale = new Vector3(diam, Mathf.Lerp(0.18f, 0.02f, u), diam);
            if (_rend != null)
            {
                Color c = new Color(0.95f, 0.92f, 0.85f, (1f - u) * 0.45f);
                _rend.GetPropertyBlock(_mpb);
                _mpb.SetColor(BaseColorId, c);
                _mpb.SetColor(ColorId, c);
                _rend.SetPropertyBlock(_mpb);
            }
            if (u >= 1f) Destroy(gameObject);
        }
    }

    public class M101DelayedThunder : MonoBehaviour
    {
        public void Trigger(Vector3 blastPos, float scaleMul)
        {
            StartCoroutine(ThunderRoutine(blastPos, scaleMul));
        }

        private IEnumerator ThunderRoutine(Vector3 blastPos, float scaleMul)
        {
            M101OrbitCamera orb = M101OrbitCamera.Instance;
            Camera cam = (orb != null && orb.CachedCamera != null) ? orb.CachedCamera : Camera.main;
            float dist = cam != null ? Vector3.Distance(cam.transform.position, blastPos) : 50f;
            // Realistic speed of sound delay (343 m/s, capped at 8s for playability at 11km)
            float delay = Mathf.Clamp(dist / M101Ballistics.SpeedOfSoundMps, 0f, 8.0f);
            if (delay > 0.03f)
            {
                yield return new WaitForSeconds(delay);
            }

            AudioSource src = gameObject.AddComponent<AudioSource>();
            src.spatialBlend = 0f;
            float vol = Mathf.Clamp(1.0f / (1f + dist * 0.0025f), 0.18f, 0.95f);
            src.PlayOneShot(M101Projectile.GetOrCreateImpactThunderClip(), vol);

            // Trigger camera shake proportional to blast proximity!
            if (orb == null && cam != null) orb = cam.GetComponent<M101OrbitCamera>();
            if (orb != null)
            {
                float shakeMag = Mathf.Clamp((22f * scaleMul) / Mathf.Max(8f, dist), 0.04f, 0.85f);
                orb.AddCameraShake(shakeMag, 0.45f);
            }
        }
    }

    public class FadeAndDestroyLight : MonoBehaviour
    {
        private Light _light;
        private float _initIntensity;
        private float _elapsed;

        private void Start()
        {
            _light = GetComponent<Light>();
            if (_light != null) _initIntensity = _light.intensity;
        }

        private void Update()
        {
            if (_light == null) { enabled = false; return; }
            _elapsed += Time.deltaTime;
            _light.intensity = Mathf.Lerp(_initIntensity, 0f, _elapsed / 0.32f);
            if (_elapsed > 0.35f)
            {
                // In Unity 6 URP, disable Light instead of Destroy(_light) because UniversalAdditionalLightData depends on it!
                _light.intensity = 0f;
                _light.enabled = false;
                enabled = false;
            }
        }
    }
}
