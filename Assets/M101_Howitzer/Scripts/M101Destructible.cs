using System.Collections.Generic;
using UnityEngine;

namespace M101Howitzer
{
    public enum StructureArmorClass
    {
        WoodCrate = 0,       // 목재 탄약상자 (HP 60, 방호력 0)
        BrickWall = 1,       // 벽돌 엄폐벽 (HP 160, 방호력 15)
        Vehicle = 2,         // 군용 트럭/경장갑 표적 (HP 220, 방호력 25)
        ConcreteBunker = 3   // 철근 콘크리트 벙커 (HP 420, 방호력 55 — 지연신관 직격 시 붕괴!)
    }

    /// <summary>
    /// Realistic destructible artillery target with HP, armor attenuation, direct/blast/shrapnel response,
    /// and physical rubble fracture spawning upon destruction!
    /// </summary>
    public class M101Destructible : MonoBehaviour
    {
        public StructureArmorClass armorClass = StructureArmorClass.WoodCrate;
        public float maxHealth = 120f;
        public float armorThreshold = 10f;
        [Tooltip("체크 시 DELAY(지연 0.05초) 신관으로 관통 폭발시켜야만 파괴됨 (철근 콘크리트 지휘벙커 전용)")]
        public bool requiresDelayFuze = false;
        public int debrisPieceCount = 10;
        public Color debrisColor = new Color(0.55f, 0.50f, 0.42f);

        public float CurrentHealth { get; private set; }
        public bool IsDestroyed { get; private set; }

        public static int TotalDestroyedCount { get; private set; }
        public static string LastArmorBlockedMessage { get; private set; } = "";
        public static float LastArmorBlockedTime { get; private set; } = -999f;
        private static Texture2D _softSmokeTex;
        private static Material _softSmokeMat;

        public static void ResetStats() => TotalDestroyedCount = 0;

        private void Awake()
        {
            CurrentHealth = maxHealth;
        }

        public void ApplyArtilleryDamage(float rawDamage, Vector3 hitPoint, Vector3 blastOrigin, float blastImpulse, bool isDirectHit, bool isDelayInternal)
        {
            if (IsDestroyed) return;

            // Reinforced Concrete Command Bunker rule: ONLY DELAY (0.05s penetration) fuze can collapse it!
            // PD (surface) and VT (airburst) only scorch the outer concrete and bounce off!
            if (requiresDelayFuze && !isDelayInternal)
            {
                float minHp = maxHealth * 0.78f;
                if (CurrentHealth > minHp)
                {
                    CurrentHealth = Mathf.Max(minHp, CurrentHealth - rawDamage * 0.08f);
                }
                if (isDirectHit || rawDamage > 85f)
                {
                    LastArmorBlockedMessage = "🛡️ 철근 콘크리트 벙커 방호! 순발(PD)·VT로는 파괴 불가 — [U] DELAY(지연신관)로 맞춰야 파괴됩니다!";
                    LastArmorBlockedTime = Time.time;
                }
                ApplyScorchFeedback();
                return;
            }

            float effectiveArmor = isDelayInternal ? armorThreshold * 0.10f : (isDirectHit ? armorThreshold * 0.45f : armorThreshold);
            float finalDamage = Mathf.Max(0f, rawDamage - effectiveArmor);
            if (isDelayInternal) finalDamage *= (requiresDelayFuze ? 2.85f : 1.85f); // Internal confinement overpressure collapse!

            if (finalDamage <= 0.1f) return;

            CurrentHealth -= finalDamage;

            if (CurrentHealth > 0f)
            {
                ApplyScorchFeedback();
            }
            else
            {
                ShatterIntoDebris(blastOrigin, blastImpulse);
            }
        }

        private static readonly Dictionary<int, Material> _sharedDebrisMats = new Dictionary<int, Material>();
        private static MaterialPropertyBlock _sharedMpb;

        private void ApplyScorchFeedback()
        {
            Renderer r = GetComponentInChildren<Renderer>();
            if (r == null) return;
            float dmgRatio = 1f - Mathf.Clamp01(CurrentHealth / Mathf.Max(1f, maxHealth));
            if (_sharedMpb == null) _sharedMpb = new MaterialPropertyBlock();
            r.GetPropertyBlock(_sharedMpb);
            Color baseCol = Color.Lerp(debrisColor, new Color(0.18f, 0.16f, 0.15f), dmgRatio * 0.75f);
            _sharedMpb.SetColor("_BaseColor", baseCol);
            r.SetPropertyBlock(_sharedMpb);
        }

        private static Material GetSharedDebrisMaterial(Color col)
        {
            Color32 c32 = col;
            int key = (c32.r << 16) | (c32.g << 8) | c32.b;
            if (_sharedDebrisMats.TryGetValue(key, out Material cached) && cached != null) return cached;
            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            if (urpLit == null) return null;
            Material debMat = new Material(urpLit);
            debMat.SetColor("_BaseColor", col);
            debMat.SetFloat("_Smoothness", 0.15f);
            _sharedDebrisMats[key] = debMat;
            return debMat;
        }

        private void ShatterIntoDebris(Vector3 blastOrigin, float blastImpulse)
        {
            IsDestroyed = true;
            TotalDestroyedCount++;

            Renderer rend = GetComponentInChildren<Renderer>();
            Bounds b = rend != null ? rend.bounds : new Bounds(transform.position, Vector3.one * 2f);

            Color charredCol = Color.Lerp(debrisColor, new Color(0.16f, 0.15f, 0.14f), 0.55f);
            Material debMat = GetSharedDebrisMaterial(charredCol);

            int count = Mathf.Clamp(debrisPieceCount, 5, 18);
            for (int i = 0; i < count; i++)
            {
                GameObject chunk = GameObject.CreatePrimitive(PrimitiveType.Cube);
                chunk.name = $"{name}_Debris_{i}";
                Vector3 rndOffset = new Vector3(
                    Random.Range(-b.extents.x * 0.85f, b.extents.x * 0.85f),
                    Random.Range(-b.extents.y * 0.6f, b.extents.y * 0.85f),
                    Random.Range(-b.extents.z * 0.85f, b.extents.z * 0.85f));
                chunk.transform.position = b.center + rndOffset;
                chunk.transform.rotation = Random.rotation;

                float sx = Mathf.Clamp(b.size.x * Random.Range(0.18f, 0.40f), 0.25f, 1.8f);
                float sy = Mathf.Clamp(b.size.y * Random.Range(0.18f, 0.38f), 0.22f, 1.5f);
                float sz = Mathf.Clamp(b.size.z * Random.Range(0.18f, 0.40f), 0.25f, 1.8f);
                chunk.transform.localScale = new Vector3(sx, sy, sz);

                if (debMat != null) chunk.GetComponent<Renderer>().sharedMaterial = debMat;

                Rigidbody rb = chunk.AddComponent<Rigidbody>();
                rb.mass = Mathf.Clamp(sx * sy * sz * 180f, 12f, 450f);
                rb.AddExplosionForce(Mathf.Max(350f, blastImpulse * 0.65f), blastOrigin, 28f, 2.2f, ForceMode.Impulse);
                Destroy(chunk, 35f);
            }

            // Spawn lingering structural smoke column
            GameObject smokeObj = new GameObject($"{name}_DestructionSmoke");
            smokeObj.transform.position = b.center;
            ParticleSystem ps = smokeObj.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.playOnAwake = false;
            main.duration = 6f;
            main.loop = false;
            main.startLifetime = new ParticleSystem.MinMaxCurve(3.5f, 6.5f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(1.5f, 4.5f);
            main.startSize = new ParticleSystem.MinMaxCurve(1.6f, 4.2f);
            main.gravityModifier = -0.06f;
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(0.18f, 0.17f, 0.16f, 0.72f),
                new Color(0.32f, 0.30f, 0.28f, 0.45f));
            var em = ps.emission;
            em.rateOverTime = 8f;
            var sh = ps.shape;
            sh.shapeType = ParticleSystemShapeType.Cone;
            sh.angle = 20f;
            sh.radius = Mathf.Max(0.8f, b.extents.x * 0.6f);
            var pr = ps.GetComponent<ParticleSystemRenderer>();
            pr.sharedMaterial = GetSoftSmokeMaterial();
            ps.Play();
            Destroy(smokeObj, 14f);

            Destroy(gameObject);
        }

        private static Material GetSoftSmokeMaterial()
        {
            if (_softSmokeMat != null) return _softSmokeMat;

            if (_softSmokeTex == null)
            {
                const int sz = 64;
                _softSmokeTex = new Texture2D(sz, sz, TextureFormat.RGBA32, false);
                _softSmokeTex.wrapMode = TextureWrapMode.Clamp;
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
                        a = a * a * (3f - 2f * a); // Smooth radial smoke puff fade (zero square edges!)
                        px[y * sz + x] = new Color(1f, 1f, 1f, a);
                    }
                }
                _softSmokeTex.SetPixels(px);
                _softSmokeTex.Apply();
            }

            Shader pShader = Shader.Find("Universal Render Pipeline/Particles/Unlit") ?? Shader.Find("Sprites/Default");
            _softSmokeMat = new Material(pShader);
            _softSmokeMat.SetTexture("_BaseMap", _softSmokeTex);
            _softSmokeMat.mainTexture = _softSmokeTex;
            _softSmokeMat.SetColor("_BaseColor", new Color(0.24f, 0.23f, 0.22f, 0.72f));
            _softSmokeMat.color = new Color(0.24f, 0.23f, 0.22f, 0.72f);
            // Configure URP Particles/Unlit transparent alpha blending cleanly
            _softSmokeMat.SetFloat("_Surface", 1f);
            _softSmokeMat.SetFloat("_Blend", 0f);
            _softSmokeMat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            _softSmokeMat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            _softSmokeMat.SetInt("_ZWrite", 0);
            _softSmokeMat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            _softSmokeMat.renderQueue = 3000;
            return _softSmokeMat;
        }
    }
}
