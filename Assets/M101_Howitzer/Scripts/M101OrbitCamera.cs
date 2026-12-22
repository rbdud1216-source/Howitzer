using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace M101Howitzer
{
    /// <summary>
    /// Fast, responsive 5-mode inspection, real-time BDC direct-fire optic & live ShellCam camera for M101A1 105mm Howitzer.
    /// - [C] Cycle Mode: HeroOrbit / BreechLoader / PanoramicSight / ElbowDirectSight / ShellFollow
    /// - [X] Instant Toggle: Direct-Fire 1st-Person Sight (with pitch-coupled RK4 ballistic drop compensator & live impact pip!)
    /// - [K] Instant Toggle: ShellFollow (live supersonic shell chase & impact observer)
    /// - [F] Reset to HeroOrbit | Scroll Wheel: Zoom / Optical Magnification (1x..5x)
    /// </summary>
    public class M101OrbitCamera : MonoBehaviour
    {
        public Transform targetHowitzer;
        public M101HowitzerController controller;

        public enum CamMode { HeroOrbit, BreechLoader, PanoramicSight, ElbowDirectSight, ShellFollow }
        public CamMode currentMode = CamMode.HeroOrbit;

        [Header("Orbit / Pan / Zoom Settings")]
        public float yaw = 138f;
        public float pitch = 15f;
        public float distance = 4.5f;
        public float minDistance = 1.2f;
        public float maxDistance = 32.0f;
        public float orbitSensitivity = 0.52f;
        public float panSensitivity = 0.0032f;
        public float zoomPerNotch = 1.15f;
        public Vector3 defaultFocusOffset = new Vector3(0f, 0.95f, 0.10f);
        public float smoothSpeed = 18f;

        [Header("Optic View & Magnification Settings")]
        public float orbitFov = 44f;
        public float panoramicFov = 11.0f;    // Authentic M12A7 4x Panoramic Telescope (~10-11 deg FOV)
        public float elbowDirectFov = 14.5f;  // Authentic M16A1D 3x Elbow Telescope (~13-14.5 deg FOV)
        public float shellCamFov = 48f;
        public float shellCamDistance = 3.2f;

        [Header("M16A1D / M12A7 Authentic Optical Reticle Options")]
        public bool nightIlluminationM36 = false;  // [L] M36 Night Amber-Red Glass Etching Illumination
        public bool showRk4BallisticAssist = true; // [H] Toggle modern RK4 curve/pip vs pure historical glass reticle

        [Header("Slow-Motion Inspection ([Z] Key)")]
        public float slowMotionScale = 0.12f;
        public bool IsSlowMotion { get; private set; }
        private const float BaseFixedDeltaTime = 0.02f;

        private float _shellOrbitYaw = 18f;
        private float _shellOrbitPitch = 14f;
        private float _impactOrbitYaw = 24f;
        private float _impactOrbitPitch = 22f;
        private float _impactCamDistance = 32f;
        private Vector3 _impactFocusOffset = new Vector3(0f, 3.5f, 0f);
        private float _lastObservedImpactTime = -999f;
        private Quaternion _shellSmoothedBasis = Quaternion.identity;
        private M101Projectile _lastTrackedShell;
        private CamMode _modeBeforeShell = CamMode.HeroOrbit;
        private CamMode _modeBeforeDirect = CamMode.HeroOrbit;

        private Vector3 _focusOffset;
        private Camera _cam;
        private Texture2D _reticleDayTex;
        private Texture2D _reticleNightTex;
        private Texture2D _scopeMaskTex;
        private Texture2D _blackTex;
        private Texture2D _bdcAmberTex;
        private Texture2D _bdcGreenTex;
        private Texture2D _bdcRedTex;
        private GUIStyle _opticLabelStyle;
        private GUIStyle _bdcTickLabelStyle;
        private GUIStyle _reticleNumDayStyle;
        private GUIStyle _reticleNumNightStyle;
        private GUIStyle _scopeBtnStyle;
        private string _cachedBannerStr = "";
        private float _lastBannerRefresh = -999f;
        private CamMode _lastBannerMode = (CamMode)(-1);

        // Cached Arsenal-Calibrated Ballistic Glass Stadia Table (exact drop angle in radians for each etched range bar)
        private struct EtchedRangeBar { public float rangeM; public float dropRad; public string label; }
        private readonly List<EtchedRangeBar> _etchedRangeBars = new List<EtchedRangeBar>(10);
        private int _cachedStadiaCharge = -1;
        private BallisticScaleMode _cachedStadiaMode = (BallisticScaleMode)(-1);

        public static M101OrbitCamera Instance { get; private set; }
        public Camera CachedCamera => _cam;

        // Live RK4 Direct-Fire Ballistic Drop Compensator (BDC) cache
        private bool _hasPredictedImpact;
        private Vector3 _predictedImpactWorld;
        private float _predictedImpactDist;
        private float _predictedImpactTime;
        private bool _predictedHitsTarget;
        private string _predictedTargetName = "";
        private float _crosshairRangeMeters = -1f;
        private readonly List<Vector3> _liveArcPoints = new List<Vector3>(48);
        private struct BdcTick { public float rangeM; public Vector3 worldPt; }
        private readonly List<BdcTick> _bdcTicks = new List<BdcTick>(8);
        // Dirty-flag throttle cache so 320-step RK4 + SphereCasts NEVER run redundantly every frame!
        private float _lastBallisticEvalTime = -999f;
        private float _lastBdcYaw = 9999f;
        private float _lastBdcPitch = 9999f;
        private int _lastBdcCharge = -1;
        private BallisticScaleMode _lastBdcMode = (BallisticScaleMode)(-1);
        private Vector3 _lastBdcWind = new Vector3(999f, 999f, 999f);
        private bool _lastBdcAssist;
        private bool _lastBdcPortOpen;

        // Camera impact/muzzle shake state
        private float _shakeIntensity;
        private float _shakeTimer;
        private float _shakeDuration;

        public void AddCameraShake(float intensity, float duration)
        {
            if (intensity > _shakeIntensity || _shakeTimer <= 0f)
            {
                _shakeIntensity = Mathf.Clamp(intensity, 0.01f, 1.2f);
                _shakeDuration = Mathf.Max(0.05f, duration);
                _shakeTimer = _shakeDuration;
            }
        }

        public void ToggleShellFollowMode()
        {
            if (currentMode == CamMode.ShellFollow)
            {
                currentMode = _modeBeforeShell == CamMode.ShellFollow ? CamMode.HeroOrbit : _modeBeforeShell;
            }
            else
            {
                _modeBeforeShell = currentMode;
                currentMode = CamMode.ShellFollow;
            }
        }

        public void ToggleDirectSightMode()
        {
            if (currentMode == CamMode.ElbowDirectSight)
            {
                currentMode = _modeBeforeDirect == CamMode.ElbowDirectSight ? CamMode.HeroOrbit : _modeBeforeDirect;
            }
            else
            {
                _modeBeforeDirect = currentMode;
                elbowDirectFov = 14.5f; // Reset to authentic M16A1D 3.0x optical magnification (~13-14.5 deg FOV)
                currentMode = CamMode.ElbowDirectSight;
            }
        }

        private void Awake()
        {
            Instance = this;
            _focusOffset = defaultFocusOffset;
            _cam = GetComponent<Camera>();
            if (_cam != null)
            {
                _cam.farClipPlane = 20000f;
                _cam.allowHDR = true;
                ConfigureUrpTaaAndExplosionBloom();
            }
        }

        private void ConfigureUrpTaaAndExplosionBloom()
        {
            if (_cam == null) return;

            // 1. Enable URP Temporal Anti-Aliasing (TAA) -> accumulates raymarched smoke samples across frames
            //    for silky-smooth cloud edges while CAS sharpening keeps steel howitzer & optics razor-crisp!
            UniversalAdditionalCameraData urpCam = _cam.GetUniversalAdditionalCameraData();
            if (urpCam != null)
            {
                urpCam.renderPostProcessing = true;
                urpCam.antialiasing = AntialiasingMode.TemporalAntiAliasing;
                urpCam.antialiasingQuality = AntialiasingQuality.High;
                urpCam.taaSettings.quality = TemporalAAQuality.High;
                urpCam.taaSettings.baseBlendFactor = 0.87f;
                urpCam.taaSettings.jitterScale = 1.0f;
                urpCam.taaSettings.contrastAdaptiveSharpening = 0.18f;
            }

            // 2. Ensure a clean Global HDR Bloom Volume (threshold 1.15 -> ONLY fireball, sparks & muzzle flash glow!)
            if (GameObject.Find("M101_ExplosionBloom_Volume") == null)
            {
                GameObject volGo = new GameObject("M101_ExplosionBloom_Volume");
                Volume vol = volGo.AddComponent<Volume>();
                vol.isGlobal = true;
                vol.priority = 10f;
                VolumeProfile profile = ScriptableObject.CreateInstance<VolumeProfile>();
                Bloom bloom = profile.Add<Bloom>(true);
                bloom.threshold.Override(1.15f);
                bloom.intensity.Override(0.42f);
                bloom.scatter.Override(0.68f);
                bloom.highQualityFiltering.Override(true);
                vol.sharedProfile = profile;
            }
        }

        public void SetSlowMotion(bool enabled)
        {
            IsSlowMotion = enabled;
            float scale = enabled ? Mathf.Clamp(slowMotionScale, 0.04f, 0.5f) : 1.0f;
            Time.timeScale = scale;
            Time.fixedDeltaTime = BaseFixedDeltaTime * scale;
        }

        public void ToggleSlowMotion()
        {
            SetSlowMotion(!IsSlowMotion);
        }

        private void OnDisable()
        {
            if (IsSlowMotion) SetSlowMotion(false);
        }

        private void OnDestroy()
        {
            if (IsSlowMotion) SetSlowMotion(false);
            if (Instance == this) Instance = null;
        }

        private void Start()
        {
            if (controller == null)
            {
#if UNITY_2023_1_OR_NEWER
                controller = FindFirstObjectByType<M101HowitzerController>();
#else
                controller = FindObjectOfType<M101HowitzerController>();
#endif
            }
            if (targetHowitzer == null && controller != null)
            {
                targetHowitzer = controller.transform;
            }
        }

        private void LateUpdate()
        {
            if (targetHowitzer == null) return;

            bool typingUi = controller != null && controller.IsTypingUI;
            if (!typingUi)
            {
                if (WasKeyPressed_C())
                {
                    currentMode = (CamMode)(((int)currentMode + 1) % 5);
                }
                if (WasKeyPressed_X())
                {
                    ToggleDirectSightMode();
                }
                if (WasKeyPressed_K())
                {
                    ToggleShellFollowMode();
                }
                if (WasKeyPressed_Z())
                {
                    ToggleSlowMotion();
                }
                if (WasKeyPressed_F())
                {
                    currentMode = CamMode.HeroOrbit;
                    _focusOffset = defaultFocusOffset;
                    distance = 4.5f;
                }
                if (currentMode == CamMode.ElbowDirectSight || currentMode == CamMode.PanoramicSight)
                {
                    if (WasKeyPressed_L()) nightIlluminationM36 = !nightIlluminationM36;
                    if (WasKeyPressed_H()) showRk4BallisticAssist = !showRk4BallisticAssist;
                }
            }

            float camDt = Time.unscaledDeltaTime;
            float targetFov = orbitFov;

            if (currentMode == CamMode.HeroOrbit)
            {
                HandleOrbitPanZoomInput();
                Quaternion rot = Quaternion.Euler(pitch, yaw, 0f);
                Vector3 focus = targetHowitzer.position + _focusOffset;
                Vector3 desiredPos = focus - rot * Vector3.forward * distance;
                desiredPos.y = Mathf.Max(0.22f, desiredPos.y);

                transform.position = Vector3.Lerp(transform.position, desiredPos, camDt * smoothSpeed);
                transform.LookAt(focus);
            }
            else if (currentMode == CamMode.BreechLoader && controller != null && controller.breechAnchor != null)
            {
                Transform a = controller.breechAnchor;
                Vector3 desiredPos = a.position + a.right * 0.55f - a.forward * 1.15f + Vector3.up * 0.35f;
                transform.position = Vector3.Lerp(transform.position, desiredPos, camDt * smoothSpeed);
                transform.LookAt(a.position + Vector3.up * 0.05f);
            }
            else if (currentMode == CamMode.PanoramicSight && controller != null)
            {
                HandleOpticMagnification(ref panoramicFov, 6f, 26f);
                targetFov = panoramicFov;
                Transform head = controller.panoramicSightHead != null ? controller.panoramicSightHead : controller.sightAnchor;
                if (head != null)
                {
                    Vector3 gunUp = controller.transform.up;
                    Vector3 lookDir = Quaternion.AngleAxis(controller.CurrentYaw + controller.CurrentSightAzimuth, gunUp) * controller.transform.forward;
                    Vector3 eyePos = controller.panoramicOpticPoint != null
                        ? controller.panoramicOpticPoint.position + lookDir * 0.06f
                        : head.position + lookDir * 0.10f;
                    transform.position = Vector3.Lerp(transform.position, eyePos, camDt * 22f);
                    transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(lookDir, gunUp), camDt * 22f);
                }
            }
            else if (currentMode == CamMode.ElbowDirectSight && controller != null)
            {
                // Authentic M16A1D 3x Elbow Telescope through Gun Shield Sight Port:
                // When shutter is OPEN (>0.65), objective lens clears the front of the shield cutout for a pure circular 3x sight picture!
                // When shutter is CLOSED, stays behind the armored shutter door so you visibly see the armor blocking the lens until [O] opens it.
                HandleOpticMagnification(ref elbowDirectFov, 6.5f, 28f);
                targetFov = elbowDirectFov;

                bool portOpen = controller.sightDoor01 > 0.65f;
                Vector3 gunUp = controller.transform.up;
                Vector3 yawFwd = Quaternion.AngleAxis(controller.CurrentYaw, gunUp) * controller.transform.forward;
                Vector3 yawRight = Vector3.Cross(gunUp, yawFwd).normalized;
                float sightPitch = Mathf.Clamp(controller.CurrentPitch, -5f, portOpen ? 24f : 11.5f);

                Vector3 baseOpticPos = controller.elbowOpticPoint != null
                    ? controller.elbowOpticPoint.position
                    : (controller.sightAnchor != null ? controller.sightAnchor.position + gunUp * 0.34f : targetHowitzer.position + gunUp * 1.365f);

                // Push objective cleanly to the front plane of the open sight port so the square cutout doesn't intrude on the 3x lens!
                Vector3 eyePos = portOpen
                    ? baseOpticPos + yawFwd * 0.34f
                    : baseOpticPos - yawFwd * 0.02f;

                // Authentic arsenal boresight convergence (zeroed to 200m CompactRange / 1000m RealWorld11km)
                float zeroDist = controller.ballisticMode == BallisticScaleMode.RealWorld11km ? 1000f : 200f;
                float convDeg = 0f;
                if (controller.MuzzlePoint != null)
                {
                    float latOff = Vector3.Dot(controller.MuzzlePoint.position - eyePos, yawRight);
                    convDeg = Mathf.Atan2(latOff, zeroDist) * Mathf.Rad2Deg;
                }
                Vector3 boresightFwd = Quaternion.AngleAxis(convDeg, gunUp) * yawFwd;
                Vector3 boresightRight = Vector3.Cross(gunUp, boresightFwd).normalized;
                Vector3 lookDir = Quaternion.AngleAxis(-sightPitch, boresightRight) * boresightFwd;

                transform.position = Vector3.Lerp(transform.position, eyePos, camDt * 26f);
                transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(lookDir, gunUp), camDt * 26f);

                // Ensure arsenal-calibrated etched glass range bars match current Charge & Mode
                EnsureEtchedGlassStadiaTable();

                // Compute EXACT real-time RK4 predicted trajectory, impact point & BDC range drop ticks!
                ComputeLiveDirectFireBallistics(eyePos, lookDir);
            }
            else if (currentMode == CamMode.ShellFollow)
            {
                targetFov = shellCamFov;
                M101Projectile shell = M101Projectile.ActiveTrackedShell;
                if (shell != null && !shell.HasDetonated)
                {
                    HandleShellCamOrbitZoom();
                    Vector3 vDir = shell.Velocity.sqrMagnitude > 0.1f ? shell.Velocity.normalized : Vector3.forward;
                    Quaternion targetBasis = Quaternion.LookRotation(vDir, Vector3.up);
                    if (_lastTrackedShell != shell)
                    {
                        _lastTrackedShell = shell;
                        _shellSmoothedBasis = targetBasis;
                    }
                    else
                    {
                        _shellSmoothedBasis = Quaternion.Slerp(_shellSmoothedBasis, targetBasis, camDt * 10f);
                    }

                    // Zero-lag 1:1 lock onto 144Hz sub-frame interpolated shell position (even at 0.12x slow-mo close-up!)
                    Quaternion userOffset = Quaternion.Euler(_shellOrbitPitch, _shellOrbitYaw, 0f);
                    Vector3 offsetVec = _shellSmoothedBasis * (userOffset * (Vector3.back * shellCamDistance));
                    Vector3 desiredPos = shell.transform.position + offsetVec;
                    desiredPos.y = Mathf.Max(0.35f, desiredPos.y);
                    transform.position = desiredPos;
                    // Focus tightly on the spinning copper driving band when zoomed in close!
                    float lookAhead = Mathf.Lerp(0.14f, 1.35f, Mathf.InverseLerp(0.55f, 3.5f, shellCamDistance));
                    transform.LookAt(shell.transform.position + (_shellSmoothedBasis * Vector3.forward) * lookAhead);
                }
                else if (M101Projectile.LastImpactTime > -100f)
                {
                    // Free 360-deg Orbit / Pan / Zoom at the impact site (just like orbiting the shell or howitzer!)
                    if (!Mathf.Approximately(_lastObservedImpactTime, M101Projectile.LastImpactTime))
                    {
                        _lastObservedImpactTime = M101Projectile.LastImpactTime;
                        _impactFocusOffset = new Vector3(0f, 3.5f, 0f);
                        // Smoothly inherit current approach azimuth so detonation transition has zero sudden flip!
                        Vector3 toImpact = M101Projectile.LastImpactPoint - transform.position;
                        toImpact.y = 0f;
                        if (toImpact.sqrMagnitude > 0.25f)
                        {
                            _impactOrbitYaw = Mathf.Atan2(toImpact.x, toImpact.z) * Mathf.Rad2Deg;
                        }
                        _impactOrbitPitch = 22f;
                        _impactCamDistance = 32f;
                    }

                    HandleImpactOrbitPanZoom();
                    Vector3 focus = M101Projectile.LastImpactPoint + _impactFocusOffset;
                    Quaternion rot = Quaternion.Euler(_impactOrbitPitch, _impactOrbitYaw, 0f);
                    Vector3 desiredPos = focus - rot * Vector3.forward * _impactCamDistance;
                    desiredPos.y = Mathf.Max(M101Projectile.LastImpactPoint.y + 0.45f, desiredPos.y);

                    transform.position = Vector3.Lerp(transform.position, desiredPos, camDt * 14f);
                    transform.LookAt(focus);
                }
                else
                {
                    Vector3 desiredPos = targetHowitzer.position - targetHowitzer.forward * 5.2f + Vector3.up * 2.8f + targetHowitzer.right * 1.1f;
                    transform.position = Vector3.Lerp(transform.position, desiredPos, camDt * 10f);
                    transform.LookAt(targetHowitzer.position + targetHowitzer.forward * 18f + Vector3.up * 1.4f);
                }
            }

            if (_shakeTimer > 0f)
            {
                _shakeTimer -= camDt;
                float amp = _shakeIntensity * Mathf.Clamp01(_shakeTimer / Mathf.Max(0.01f, _shakeDuration));
                transform.position += Random.insideUnitSphere * amp;
            }

            if (_cam != null)
            {
                _cam.fieldOfView = Mathf.Lerp(_cam.fieldOfView, targetFov, camDt * 14f);
            }
        }

        /// <summary>
        /// Runs the EXACT same RK4 + SphereCast math as M101Projectile from the live barrel MuzzlePoint
        /// to compute (1) exact predicted 3D impact point, (2) live trajectory curve, and (3) BDC distance tick marks!
        /// Optimized with dirty-flag + throttle caching (and skips RK4 completely when RK4 overlay is OFF!).
        /// </summary>
        private void ComputeLiveDirectFireBallistics(Vector3 eyePos, Vector3 sightLookDir)
        {
            if (controller == null || controller.MuzzlePoint == null) return;

            bool portOpen = controller.sightDoor01 > 0.65f;
            bool modeChanged = controller.chargeZone != _lastBdcCharge
                               || controller.ballisticMode != _lastBdcMode
                               || showRk4BallisticAssist != _lastBdcAssist
                               || portOpen != _lastBdcPortOpen
                               || (controller.windVelocity - _lastBdcWind).sqrMagnitude > 0.0001f;
            bool angleChanged = Mathf.Abs(controller.CurrentYaw - _lastBdcYaw) > 0.004f
                                || Mathf.Abs(controller.CurrentPitch - _lastBdcPitch) > 0.004f;
            float elapsed = Time.time - _lastBallisticEvalTime;

            // Skip redundant per-frame recomputation when gun is stationary (refresh every 0.35s for moving/destroyed targets)
            if (!modeChanged && !angleChanged && elapsed < 0.35f) return;
            // Throttle full RK4+SphereCast during continuous slewing to ~20Hz (imperceptible, cuts CPU 6x!)
            if (!modeChanged && elapsed < 0.05f) return;

            _lastBallisticEvalTime = Time.time;
            _lastBdcYaw = controller.CurrentYaw;
            _lastBdcPitch = controller.CurrentPitch;
            _lastBdcCharge = controller.chargeZone;
            _lastBdcMode = controller.ballisticMode;
            _lastBdcWind = controller.windVelocity;
            _lastBdcAssist = showRk4BallisticAssist;
            _lastBdcPortOpen = portOpen;

            _hasPredictedImpact = false;
            _predictedHitsTarget = false;
            _predictedTargetName = "";
            _crosshairRangeMeters = -1f;
            _liveArcPoints.Clear();
            _bdcTicks.Clear();

            int mask = ~LayerMask.GetMask("Ignore Raycast");

            // Optical rangefinder ray straight through center crosshair (skipping howitzer's own shield if open)
            Vector3 rfStart = eyePos + sightLookDir * 0.85f;
            if (Physics.Raycast(rfStart, sightLookDir, out RaycastHit rfHit, 12000f, mask, QueryTriggerInteraction.Ignore))
            {
                if (rfHit.collider.GetComponentInParent<M101HowitzerController>() == null)
                {
                    _crosshairRangeMeters = Vector3.Distance(eyePos, rfHit.point);
                }
            }

            // Pure optical glass mode ([H] OFF or Course 5/6): skip 320-step RK4 + 320 SphereCasts completely!
            if (!showRk4BallisticAssist) return;

            Transform mp = controller.MuzzlePoint;
            Vector3 pos = mp.position;
            float v0 = M101Ballistics.GetMuzzleVelocity(controller.ballisticMode, controller.chargeZone);
            Vector3 vel = mp.forward * v0;
            Vector3 wind = controller.windVelocity;
            BallisticScaleMode mode = controller.ballisticMode;

            // Distance BDC ticks along live RK4 flight path
            float[] tickRanges = mode == BallisticScaleMode.RealWorld11km
                ? new[] { 250f, 500f, 1000f, 1500f, 2500f, 3500f }
                : new[] { 60f, 120f, 200f, 320f, 450f };
            int nextTickIdx = 0;

            float dt = mode == BallisticScaleMode.RealWorld11km ? 0.08f : 0.04f;
            float t = 0f;
            float maxSimTime = mode == BallisticScaleMode.RealWorld11km ? 55f : 14f;
            Vector3 origin = pos;

            _liveArcPoints.Add(pos);

            for (int step = 0; step < 320 && t < maxSimTime; step++)
            {
                Vector3 prevPos = pos;
                M101Ballistics.StepRK4(ref pos, ref vel, dt, wind, mode);
                t += dt;

                float hDist = Vector2.Distance(new Vector2(origin.x, origin.z), new Vector2(pos.x, pos.z));
                while (nextTickIdx < tickRanges.Length && hDist >= tickRanges[nextTickIdx])
                {
                    _bdcTicks.Add(new BdcTick { rangeM = tickRanges[nextTickIdx], worldPt = pos });
                    nextTickIdx++;
                }

                if (step % 2 == 0 && _liveArcPoints.Count < 45)
                {
                    _liveArcPoints.Add(pos);
                }

                Vector3 seg = pos - prevPos;
                float segLen = seg.magnitude;
                if (segLen > 0.001f && t > 0.04f)
                {
                    if (Physics.SphereCast(prevPos, 0.065f, seg / segLen, out RaycastHit hit, segLen, mask, QueryTriggerInteraction.Ignore))
                    {
                        if (hit.collider.GetComponentInParent<M101HowitzerController>() == null)
                        {
                            _hasPredictedImpact = true;
                            _predictedImpactWorld = hit.point;
                            _predictedImpactDist = Vector2.Distance(new Vector2(origin.x, origin.z), new Vector2(hit.point.x, hit.point.z));
                            _predictedImpactTime = t;
                            M101Destructible dest = hit.collider.GetComponentInParent<M101Destructible>();
                            if (dest != null)
                            {
                                _predictedHitsTarget = true;
                                _predictedTargetName = dest.name;
                            }
                            _liveArcPoints.Add(hit.point);
                            break;
                        }
                    }
                }

                if (pos.y <= 0.02f && t > 0.15f)
                {
                    _hasPredictedImpact = true;
                    _predictedImpactWorld = new Vector3(pos.x, 0.02f, pos.z);
                    _predictedImpactDist = hDist;
                    _predictedImpactTime = t;
                    _liveArcPoints.Add(_predictedImpactWorld);
                    break;
                }
            }
        }

        /// <summary>
        /// Arsenal-calibrates the etched glass M16A1D range stadia ladder for the active Charge & Mode.
        /// Solves exact elevation angle (dropRad) so placing the "600" or "200" etched bar on a target hits dead center!
        /// </summary>
        private void EnsureEtchedGlassStadiaTable()
        {
            if (controller == null) return;
            if (_cachedStadiaCharge == controller.chargeZone && _cachedStadiaMode == controller.ballisticMode)
                return;

            _cachedStadiaCharge = controller.chargeZone;
            _cachedStadiaMode = controller.ballisticMode;
            _etchedRangeBars.Clear();

            float v0 = M101Ballistics.GetMuzzleVelocity(controller.ballisticMode, controller.chargeZone);
            float[] ranges = controller.ballisticMode == BallisticScaleMode.RealWorld11km
                ? new[] { 200f, 400f, 600f, 800f, 1000f, 1200f, 1500f, 2000f, 2500f }
                : new[] { 40f, 60f, 100f, 120f, 160f, 200f, 260f, 320f, 450f };

            // Quick max-range check at +22 deg so we only etch bars reachable within the direct-fire aperture
            FiringSolution maxSol = M101Ballistics.SimulateTrajectory(v0, 22f, Vector3.zero, controller.ballisticMode, 1.4f, 1.2f, controller.chargeZone);
            float maxDirectRange = maxSol.valid ? maxSol.predictedRangeMeters : 0f;

            foreach (float r in ranges)
            {
                if (r > maxDirectRange * 0.98f) continue;

                float lo = 0f, hi = 22f;
                for (int iter = 0; iter < 10; iter++)
                {
                    float mid = 0.5f * (lo + hi);
                    FiringSolution s = M101Ballistics.SimulateTrajectory(v0, mid, Vector3.zero, controller.ballisticMode, 1.4f, 1.2f, controller.chargeZone);
                    if (s.valid && s.predictedRangeMeters < r) lo = mid;
                    else hi = mid;
                }
                float elevDeg = 0.5f * (lo + hi);
                string lbl = controller.ballisticMode == BallisticScaleMode.RealWorld11km
                    ? $"{r / 100f:0}"  // Military artillery shorthand: 2, 4, 6, 8, 10, 12, 15, 20 (x100m)
                    : $"{r:0}";
                _etchedRangeBars.Add(new EtchedRangeBar { rangeM = r, dropRad = elevDeg * Mathf.Deg2Rad, label = lbl });
            }
        }

        private void EnsureReticleResources()
        {
            if (_reticleDayTex == null) _reticleDayTex = MakeSolidTex(new Color(0.03f, 0.03f, 0.03f, 0.92f));
            if (_reticleNightTex == null) _reticleNightTex = MakeSolidTex(new Color(1.0f, 0.34f, 0.12f, 0.95f));
            if (_blackTex == null) _blackTex = MakeSolidTex(new Color(0.015f, 0.016f, 0.018f, 1.0f));
            if (_scopeMaskTex == null) _scopeMaskTex = MakeScopeVignetteTex(512);
            if (_bdcAmberTex == null) _bdcAmberTex = MakeSolidTex(new Color(1.0f, 0.78f, 0.12f, 0.96f));
            if (_bdcGreenTex == null) _bdcGreenTex = MakeSolidTex(new Color(0.35f, 1.0f, 0.35f, 0.98f));
            if (_bdcRedTex == null) _bdcRedTex = MakeSolidTex(new Color(1.0f, 0.32f, 0.24f, 0.95f));

            if (_opticLabelStyle == null)
            {
                _opticLabelStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 14,
                    richText = true
                };
            }
            if (_bdcTickLabelStyle == null)
            {
                _bdcTickLabelStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleLeft,
                    fontSize = 12,
                    fontStyle = FontStyle.Bold,
                    richText = true
                };
            }
            if (_reticleNumDayStyle == null)
            {
                _reticleNumDayStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 11,
                    fontStyle = FontStyle.Bold
                };
                _reticleNumDayStyle.normal.textColor = new Color(0.04f, 0.04f, 0.04f, 0.92f);
            }
            if (_reticleNumNightStyle == null)
            {
                _reticleNumNightStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 11,
                    fontStyle = FontStyle.Bold
                };
                _reticleNumNightStyle.normal.textColor = new Color(1.0f, 0.40f, 0.14f, 0.96f);
            }
            if (_scopeBtnStyle == null)
            {
                Texture2D btnBg = MakeSolidTex(new Color(0.10f, 0.12f, 0.10f, 0.88f));
                Texture2D btnHover = MakeSolidTex(new Color(0.20f, 0.24f, 0.16f, 0.95f));
                _scopeBtnStyle = new GUIStyle(GUI.skin.button)
                {
                    fontSize = 12,
                    fontStyle = FontStyle.Bold,
                    alignment = TextAnchor.MiddleCenter
                };
                _scopeBtnStyle.normal.background = btnBg;
                _scopeBtnStyle.hover.background = btnHover;
                _scopeBtnStyle.active.background = btnHover;
                _scopeBtnStyle.normal.textColor = new Color(0.92f, 0.92f, 0.84f, 1f);
                _scopeBtnStyle.hover.textColor = Color.white;
            }
        }

        private static Texture2D MakeSolidTex(Color c)
        {
            Texture2D t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            t.SetPixels(new[] { c, c, c, c });
            t.Apply();
            return t;
        }

        /// <summary>
        /// Generates a crisp 512x512 circular military optical tube vignette (eyecup bezel + subtle multi-element glass tint).
        /// </summary>
        private static Texture2D MakeScopeVignetteTex(int size)
        {
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            Color[] px = new Color[size * size];
            float half = size * 0.5f;

            for (int y = 0; y < size; y++)
            {
                float dy = (y + 0.5f - half) / half;
                for (int x = 0; x < size; x++)
                {
                    float dx = (x + 0.5f - half) / half;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    Color c;
                    if (r >= 0.992f)
                    {
                        // Solid matte black rubber eyecup / telescope tube housing
                        c = new Color(0.015f, 0.016f, 0.018f, 1.0f);
                    }
                    else if (r >= 0.945f)
                    {
                        // Crisp optical aperture rim shadow
                        float t = Mathf.SmoothStep(0f, 1f, (r - 0.945f) / 0.047f);
                        c = new Color(0.015f, 0.018f, 0.016f, Mathf.Lerp(0.18f, 1.0f, t));
                    }
                    else if (r >= 0.76f)
                    {
                        // Subtle vintage optical glass coating vignetting near lens perimeter
                        float t = (r - 0.76f) / 0.185f;
                        c = new Color(0.03f, 0.045f, 0.025f, t * t * 0.18f);
                    }
                    else
                    {
                        // Crystal-clear central optical glass (tiny warm military glass hue)
                        c = new Color(0.05f, 0.07f, 0.03f, 0.02f);
                    }
                    px[y * size + x] = c;
                }
            }
            tex.SetPixels(px);
            tex.Apply();
            return tex;
        }

        private void DrawScopeApertureMask(float cx, float cy, float scopeRadius)
        {
            float left = cx - scopeRadius;
            float right = cx + scopeRadius;
            float top = cy - scopeRadius;
            float bottom = cy + scopeRadius;

            // Fill 4 solid matte-black margins cleanly for any aspect ratio (16:9, 21:9, 4:3)
            if (left > 0f) GUI.DrawTexture(new Rect(0f, 0f, left + 1f, Screen.height), _blackTex);
            if (right < Screen.width) GUI.DrawTexture(new Rect(right - 1f, 0f, Screen.width - right + 2f, Screen.height), _blackTex);
            if (top > 0f) GUI.DrawTexture(new Rect(left, 0f, scopeRadius * 2f, top + 1f), _blackTex);
            if (bottom < Screen.height) GUI.DrawTexture(new Rect(left, bottom - 1f, scopeRadius * 2f, Screen.height - bottom + 2f), _blackTex);

            // Circular optical eyecup aperture mask
            GUI.DrawTexture(new Rect(left, top, scopeRadius * 2f, scopeRadius * 2f), _scopeMaskTex);
        }

        private void OnGUI()
        {
            bool isOverlayMode = currentMode == CamMode.PanoramicSight || currentMode == CamMode.ElbowDirectSight || currentMode == CamMode.ShellFollow;
            if (!isOverlayMode)
            {
                if (IsSlowMotion)
                {
                    EnsureReticleResources();
                    if (GUI.Button(new Rect(Screen.width - 216f, 16f, 200f, 28f), "[Z] 슬로우모션: 0.12x ON", _scopeBtnStyle))
                    {
                        ToggleSlowMotion();
                    }
                }
                return;
            }

            EnsureReticleResources();

            float cx = Screen.width * 0.5f;
            float cy = Screen.height * 0.5f;
            float scopeRadius = Mathf.Min(Screen.width, Screen.height) * 0.44f;

            if (currentMode == CamMode.ElbowDirectSight || currentMode == CamMode.PanoramicSight)
            {
                // 1. Draw live RK4 computer overlay INSIDE lens first (optional, toggled by [H])
                if (currentMode == CamMode.ElbowDirectSight && showRk4BallisticAssist && _cam != null && controller != null && controller.sightDoor01 > 0.65f)
                {
                    DrawDirectFireBallisticReticle(cx, cy, scopeRadius);
                }

                // 2. Draw authentic etched glass military reticle (M16A1D 3x or M12A7 4x) in exact NATO 6400-mil scale!
                if (currentMode == CamMode.ElbowDirectSight)
                {
                    DrawAuthenticM16A1DReticle(cx, cy, scopeRadius);
                }
                else
                {
                    DrawAuthenticM12A7Reticle(cx, cy, scopeRadius);
                }

                // 3. Draw circular optical scope aperture & matte black eyecup mask over edges!
                DrawScopeApertureMask(cx, cy, scopeRadius);

                // 4. Compact clickable optical control switches on the matte black bezel (top-right corner)
                float bx = Screen.width - 216f;
                float by = 16f;
                if (GUI.Button(new Rect(bx, by, 200f, 26f),
                    nightIlluminationM36 ? "[L] M36 야간조명: ON" : "[L] M36 야간조명: OFF", _scopeBtnStyle))
                {
                    nightIlluminationM36 = !nightIlluminationM36;
                }
                if (currentMode == CamMode.ElbowDirectSight)
                {
                    if (GUI.Button(new Rect(bx, by + 32f, 200f, 26f),
                        showRk4BallisticAssist ? "[H] 컴퓨터 탄도선: ON" : "[H] 컴퓨터 탄도선: OFF", _scopeBtnStyle))
                    {
                        showRk4BallisticAssist = !showRk4BallisticAssist;
                    }
                }
            }

            if (currentMode == CamMode.ShellFollow)
            {
                if (GUI.Button(new Rect(Screen.width - 216f, 16f, 200f, 28f),
                    IsSlowMotion ? "[Z] 슬로우모션: 0.12x ON" : "[Z] 슬로우모션: OFF (1.0x)", _scopeBtnStyle))
                {
                    ToggleSlowMotion();
                    _lastBannerRefresh = -999f;
                }
            }

            // Rebuild rich-text overlay banner at ~12Hz on Layout pass only (eliminates ~90% of OnGUI string GC allocs!)
            bool needBanner = string.IsNullOrEmpty(_cachedBannerStr)
                              || _lastBannerMode != currentMode
                              || (Event.current.type == EventType.Layout && Time.unscaledTime - _lastBannerRefresh >= 0.08f);
            if (needBanner)
            {
                _lastBannerRefresh = Time.unscaledTime;
                _lastBannerMode = currentMode;

                if (currentMode == CamMode.PanoramicSight)
                {
                    float mils = controller != null ? controller.CurrentDeflectionMils : 3200f;
                    float deltaMils = controller != null ? Mathf.DeltaAngle(M101HowitzerController.AimingPostAzimuthDeg, controller.CurrentSightAzimuth) * (6400f / 360f) : 0f;
                    string larsTag = Mathf.Abs(deltaMils) < 0.5f ? "기준 3200 영점 (좌후방 겨냥대)" : (deltaMils > 0f ? $"좌가 +{deltaMils:0}밀" : $"우감 {deltaMils:0}밀");
                    float mag = 44f / Mathf.Max(5f, panoramicFov);
                    _cachedBannerStr = $"<b><color=#FFD166>[M12A7 방향포경 ({mag:F1}x 원형 경통) — 좌후방 겨냥대 · 기준편각 3200밀 영점]</color></b>\n" +
                                       $"<color=#FFFFFF>장입 편각: <b>{mils:0} 밀</b> ({larsTag})  |  [Q/E] 편각장입(Shift 고속) · [A/D] 선회일치 · [L] 야간조명 · [휠] 배율 · [X] 직사 · [C/F] 복귀</color>";
                }
                else if (currentMode == CamMode.ElbowDirectSight)
                {
                    bool isOpen = controller != null && controller.sightDoor01 > 0.65f;
                    float mag = 44f / Mathf.Max(5f, elbowDirectFov);
                    string rfStr = _crosshairRangeMeters > 0f ? $"{_crosshairRangeMeters:0}m" : "---";
                    string impStr = showRk4BallisticAssist
                        ? (_hasPredictedImpact
                            ? (_predictedHitsTarget
                                ? $"<color=#7CFC00><b>표적 명중권! ({_predictedImpactDist:0}m · {_predictedImpactTime:F1}초)</b></color>"
                                : $"<color=#FFD166>예상 탄착 {_predictedImpactDist:0}m ({_predictedImpactTime:F1}초)</color>")
                            : "<color=#FF6B6B>사거리 밖 / 상공</color>")
                        : "<color=#90E0EF>순수 광학 각인 모드 (눈금으로 직접 조준)</color>";

                    string unitNote = controller != null && controller.ballisticMode == BallisticScaleMode.RealWorld11km ? "눈금=×100m" : "눈금=m";
                    string doorStatus = isOpen
                        ? $"<color=#FFFFFF>고각 {controller.CurrentPitch:+0.0;-0.0;0.0}° · {controller.chargeZone}호 장약({controller.muzzleVelocity:0}m/s · {unitNote}) | 중앙거리 {rfStr} | {impStr}</color>"
                        : "<color=#FF6B6B>포방패 조준창 셔터가 닫혀 있습니다! → <b>[O] 키</b>를 눌러 셔터를 여세요!</color>";

                    _cachedBannerStr = $"<b><color=#90E0EF>[M16A1D 직사 망원경 ({mag:F1}x 원형 광학 경통)]</color></b>  <color=#FFD166>([WASD] 정밀 · [Shift+WASD] 고속 · [1~7] 장약 · [L] 야간조명 · [H] 탄도보조 · [Space] 발사 · [X/F] 복귀)</color>\n{doorStatus}";
                }
                else
                {
                    M101Projectile shell = M101Projectile.ActiveTrackedShell;
                    string slowTag = IsSlowMotion ? "<color=#7CFC00><b>ON (0.12x)</b></color>" : "<color=#ADB5BD>OFF (1.0x)</color>";
                    if (shell != null && !shell.HasDetonated)
                    {
                        float hDist = Vector2.Distance(new Vector2(shell.LaunchOrigin.x, shell.LaunchOrigin.z), new Vector2(shell.transform.position.x, shell.transform.position.z));
                        float spd = shell.Velocity.magnitude;
                        _cachedBannerStr = $"<b><color=#FF9F1C>[105mm M1 HE 탄두 실시간 추적 (ShellCam)]</color></b>  <color=#90E0EF>([Z] 슬로우모션: {slowTag} · [우클릭] 회전 · [휠] 근접 줌 · [K/F] 복귀)</color>\n" +
                                           $"<color=#FFFFFF>비행: {shell.ElapsedFlightTime:F2}초  |  거리: {hDist:0} m  |  고도: {shell.transform.position.y:0} m  |  속도: {spd:0} m/s (마하 {spd / 343f:F2})  |  <color=#FFD166>강선 우회전: {shell.PhysicalSpinRpm:N0} RPM</color></color>";
                    }
                    else
                    {
                        _cachedBannerStr = $"<b><color=#FFD166>[착탄 지점 자유 관측 (ShellCam)]</color></b>  <color=#90E0EF>([우클릭] 360° 회전 · [휠드래그] 이동 · [휠] 줌 · [Z] 슬로우모션: {slowTag} · [K/F] 포로 복귀)</color>\n" +
                                           $"<color=#FFFFFF>{M101Projectile.LastImpactSummary}</color>";
                    }
                }
            }

            GUI.Label(new Rect(cx - 520f, Screen.height - 54f, 1040f, 48f), _cachedBannerStr, _opticLabelStyle);
        }

        /// <summary>
        /// Draws the historically faithful M16A1D 3x Direct-Fire etched glass reticle:
        /// - True NATO 6400-mil angular scale (horizontal 5/10-mil ticks + 20/40/60/80 mil numbers for WORM ranging & moving lead)
        /// - Thick outer military target-acquisition posts transitioning to hairline glass center
        /// - Vertical arsenal-calibrated ballistic drop stadia ladder matched to active Charge & Mode (bar width = 4m target bracketing!)
        /// </summary>
        private void DrawAuthenticM16A1DReticle(float cx, float cy, float scopeRadius)
        {
            Texture2D ink = nightIlluminationM36 ? _reticleNightTex : _reticleDayTex;
            GUIStyle numStyle = nightIlluminationM36 ? _reticleNumNightStyle : _reticleNumDayStyle;

            float fovRad = (_cam != null ? _cam.fieldOfView : elbowDirectFov) * Mathf.Deg2Rad;
            float focalPx = (Screen.height * 0.5f) / Mathf.Max(0.05f, Mathf.Tan(fovRad * 0.5f));
            // 1 NATO mil = 2*pi / 6400 = 0.000981748 rad
            float pxPerMil = focalPx * 0.000981748f;
            float innerR = scopeRadius * 0.94f;

            // 1. Center horizontal hairline + thick outer military stadia posts (beyond +-65 mils)
            float postStart = Mathf.Min(65f * pxPerMil, innerR * 0.72f);
            GUI.DrawTexture(new Rect(cx - innerR, cy - 0.75f, innerR * 2f, 1.5f), ink);
            if (innerR > postStart + 4f)
            {
                float postLen = innerR - postStart;
                GUI.DrawTexture(new Rect(cx - innerR, cy - 2.5f, postLen, 5f), ink);
                GUI.DrawTexture(new Rect(cx + postStart, cy - 2.5f, postLen, 5f), ink);
            }

            // 2. Horizontal 5-mil / 10-mil glass graduations (for WORM distance estimation & target lead!)
            int maxMil = Mathf.FloorToInt((postStart - 4f) / Mathf.Max(0.5f, pxPerMil));
            maxMil = Mathf.Clamp((maxMil / 5) * 5, 10, 90);
            for (int m = -maxMil; m <= maxMil; m += 5)
            {
                if (m == 0) continue;
                float x = cx + m * pxPerMil;
                bool major = (m % 10 == 0);
                float tickH = major ? 13f : 7f;
                GUI.DrawTexture(new Rect(x - 0.75f, cy - tickH * 0.5f, 1.5f, tickH), ink);

                if (m % 20 == 0)
                {
                    GUI.Label(new Rect(x - 16f, cy - 24f, 32f, 16f), $"{Mathf.Abs(m)}", numStyle);
                }
            }

            // 3. Vertical center hairline + upper 10-mil spotting ticks + lower thick anchor post
            GUI.DrawTexture(new Rect(cx - 0.75f, cy - innerR, 1.5f, innerR * 2f), ink);
            GUI.DrawTexture(new Rect(cx - 2.5f, cy - innerR, 5f, innerR * 0.24f), ink);
            for (int m = 10; m <= 50; m += 10)
            {
                float yUp = cy - m * pxPerMil;
                if (yUp < cy - innerR * 0.74f) break;
                float tw = (m % 20 == 0) ? 14f : 8f;
                GUI.DrawTexture(new Rect(cx - tw * 0.5f, yUp - 0.75f, tw, 1.5f), ink);
            }

            // 4. Arsenal-Calibrated Etched Ballistic Range Stadia Ladder below center!
            //    Each bar sits at exact dropRad below optical center AND spans a 4m target width at that distance (stadiametric bracketing)!
            float lastDrawnY = cy + 10f;
            foreach (EtchedRangeBar bar in _etchedRangeBars)
            {
                float dy = Mathf.Tan(bar.dropRad) * focalPx;
                float gy = cy + dy;
                if (gy < cy + 6f || gy > cy + innerR - 14f) continue;

                // Stadiametric width of a 4m wide armored target at bar.rangeM (clamped neatly for readability)
                float stadiaHalfW = Mathf.Clamp(((4.0f / Mathf.Max(20f, bar.rangeM)) * 1000f * pxPerMil) * 0.5f, 8f, 36f);
                GUI.DrawTexture(new Rect(cx - stadiaHalfW, gy - 0.9f, stadiaHalfW * 2f, 1.8f), ink);
                // Small crisp downward end-hooks like authentic M16A1D / M76 artillery stadia bars
                GUI.DrawTexture(new Rect(cx - stadiaHalfW, gy - 0.9f, 1.5f, 5f), ink);
                GUI.DrawTexture(new Rect(cx + stadiaHalfW - 1.5f, gy - 0.9f, 1.5f, 5f), ink);

                // Avoid overlapping labels when bars cluster tightly at high muzzle velocity
                if (gy - lastDrawnY >= 13f)
                {
                    GUI.Label(new Rect(cx + stadiaHalfW + 3f, gy - 8f, 36f, 16f), bar.label, numStyle);
                    lastDrawnY = gy;
                }
            }

            // Subtle top-inside engraved charge stamp (like etched reticle plate markings: "CHG 5 · MIL")
            if (controller != null)
            {
                string stamp = controller.ballisticMode == BallisticScaleMode.RealWorld11km
                    ? $"M16A1D · CHG {controller.chargeZone} (×100m / MIL)"
                    : $"M16A1D · CHG {controller.chargeZone} (m / MIL)";
                GUI.Label(new Rect(cx - 120f, cy - innerR + 18f, 240f, 18f), stamp, numStyle);
            }
        }

        /// <summary>
        /// Draws the authentic M12A7 4x Panoramic Telescope reticle (precision mil crosshairs + aiming-post vertical hairline).
        /// </summary>
        private void DrawAuthenticM12A7Reticle(float cx, float cy, float scopeRadius)
        {
            Texture2D ink = nightIlluminationM36 ? _reticleNightTex : _reticleDayTex;
            GUIStyle numStyle = nightIlluminationM36 ? _reticleNumNightStyle : _reticleNumDayStyle;

            float fovRad = (_cam != null ? _cam.fieldOfView : panoramicFov) * Mathf.Deg2Rad;
            float focalPx = (Screen.height * 0.5f) / Mathf.Max(0.05f, Mathf.Tan(fovRad * 0.5f));
            float pxPerMil = focalPx * 0.000981748f;
            float innerR = scopeRadius * 0.94f;

            GUI.DrawTexture(new Rect(cx - innerR, cy - 0.75f, innerR * 2f, 1.5f), ink);
            GUI.DrawTexture(new Rect(cx - 0.75f, cy - innerR, 1.5f, innerR * 2f), ink);

            // Outer heavy posts
            float postStart = innerR * 0.68f;
            GUI.DrawTexture(new Rect(cx - innerR, cy - 2.5f, innerR - postStart, 5f), ink);
            GUI.DrawTexture(new Rect(cx + postStart, cy - 2.5f, innerR - postStart, 5f), ink);
            GUI.DrawTexture(new Rect(cx - 2.5f, cy + postStart, 5f, innerR - postStart), ink);

            // Precision 5/10-mil aiming-post deflection ticks
            int maxMil = Mathf.Clamp((Mathf.FloorToInt((postStart - 4f) / Mathf.Max(0.5f, pxPerMil)) / 5) * 5, 10, 60);
            for (int m = -maxMil; m <= maxMil; m += 5)
            {
                if (m == 0) continue;
                float d = m * pxPerMil;
                float th = (m % 10 == 0) ? 14f : 7f;
                GUI.DrawTexture(new Rect(cx + d - 0.75f, cy - th * 0.5f, 1.5f, th), ink);
                GUI.DrawTexture(new Rect(cx - th * 0.5f, cy + d - 0.75f, th, 1.5f), ink);
                if (m % 20 == 0)
                {
                    GUI.Label(new Rect(cx + d - 16f, cy - 24f, 32f, 16f), $"{Mathf.Abs(m)}", numStyle);
                }
            }
            float panMils = controller != null ? controller.CurrentDeflectionMils : 3200f;
            GUI.Label(new Rect(cx - 135f, cy - innerR + 18f, 270f, 18f), $"M12A7 · 편각 {panMils:0000} MIL (기준 3200)", numStyle);
        }

        private void DrawDirectFireBallisticReticle(float cx, float cy, float scopeRadius)
        {
            float clipR2 = (scopeRadius - 10f) * (scopeRadius - 10f);

            // 1. Draw dotted live ballistic trajectory lead dots cleanly clipped INSIDE circular lens!
            for (int i = 1; i < _liveArcPoints.Count; i++)
            {
                Vector3 sp = _cam.WorldToScreenPoint(_liveArcPoints[i]);
                if (sp.z <= 0.5f) continue;
                float gx = sp.x;
                float gy = Screen.height - sp.y;
                float d2 = (gx - cx) * (gx - cx) + (gy - cy) * (gy - cy);
                if (d2 > clipR2) continue;
                GUI.DrawTexture(new Rect(gx - 2f, gy - 2f, 4f, 4f), _bdcAmberTex);
            }

            // 2. Draw exact distance-calibrated RK4 live trajectory markers clipped inside circular lens
            foreach (BdcTick tick in _bdcTicks)
            {
                Vector3 sp = _cam.WorldToScreenPoint(tick.worldPt);
                if (sp.z <= 1f) continue;
                float gx = sp.x;
                float gy = Screen.height - sp.y;
                float d2 = (gx - cx) * (gx - cx) + (gy - cy) * (gy - cy);
                if (d2 > clipR2) continue;

                float barW = 24f;
                GUI.DrawTexture(new Rect(gx - barW * 0.5f, gy - 1f, barW, 2f), _bdcAmberTex);
                string lbl = tick.rangeM >= 1000f ? $"{tick.rangeM / 1000f:0.#}km" : $"{tick.rangeM:0}m";
                GUI.Label(new Rect(gx + barW * 0.5f + 4f, gy - 10f, 70f, 20f), $"<color=#FFD166>{lbl}</color>", _bdcTickLabelStyle);
            }

            // 3. Draw LIVE PREDICTED IMPACT PIP (Green lock-on box on target, Amber on ground) clipped inside circular lens
            if (_hasPredictedImpact)
            {
                Vector3 sp = _cam.WorldToScreenPoint(_predictedImpactWorld);
                if (sp.z > 0.5f)
                {
                    float gx = sp.x;
                    float gy = Screen.height - sp.y;
                    float d2 = (gx - cx) * (gx - cx) + (gy - cy) * (gy - cy);
                    if (d2 <= clipR2)
                    {
                        Texture2D pipTex = _predictedHitsTarget ? _bdcGreenTex : _bdcAmberTex;
                        float s = _predictedHitsTarget ? 13f : 10f;

                        GUI.DrawTexture(new Rect(gx - s, gy - s, s * 2f, 2f), pipTex);
                        GUI.DrawTexture(new Rect(gx - s, gy + s - 2f, s * 2f, 2f), pipTex);
                        GUI.DrawTexture(new Rect(gx - s, gy - s, 2f, s * 2f), pipTex);
                        GUI.DrawTexture(new Rect(gx + s - 2f, gy - s, 2f, s * 2f), pipTex);
                        GUI.DrawTexture(new Rect(gx - 2f, gy - 2f, 4f, 4f), _bdcRedTex);

                        string tag = _predictedHitsTarget
                            ? $"<color=#7CFC00>◆ 탄착 조준 ({_predictedImpactDist:0}m)</color>"
                            : $"<color=#FFD166>◇ 탄착점 {_predictedImpactDist:0}m</color>";
                        GUI.Label(new Rect(gx + s + 6f, gy - 10f, 170f, 22f), tag, _bdcTickLabelStyle);
                    }
                }
            }
        }

        private void HandleOpticMagnification(ref float fovField, float minFov, float maxFov)
        {
#if ENABLE_INPUT_SYSTEM
            var mouse = Mouse.current;
            if (mouse != null)
            {
                float scrollY = mouse.scroll.ReadValue().y;
                if (Mathf.Abs(scrollY) > 0.001f)
                {
                    float notches = Mathf.Abs(scrollY) > 10f ? (scrollY / 120f) : scrollY;
                    fovField = Mathf.Clamp(fovField - notches * 3.0f, minFov, maxFov);
                }
            }
#else
            float scroll = Input.GetAxis("Mouse ScrollWheel");
            if (Mathf.Abs(scroll) > 0.001f)
            {
                fovField = Mathf.Clamp(fovField - scroll * 25f, minFov, maxFov);
            }
#endif
        }

        private void HandleShellCamOrbitZoom()
        {
#if ENABLE_INPUT_SYSTEM
            var mouse = Mouse.current;
            if (mouse != null)
            {
                if (mouse.rightButton.isPressed)
                {
                    Vector2 d = mouse.delta.ReadValue();
                    _shellOrbitYaw += d.x * 0.45f;
                    _shellOrbitPitch = Mathf.Clamp(_shellOrbitPitch - d.y * 0.45f, -35f, 65f);
                }
                float scrollY = mouse.scroll.ReadValue().y;
                if (Mathf.Abs(scrollY) > 0.001f)
                {
                    float notches = Mathf.Abs(scrollY) > 10f ? (scrollY / 120f) : scrollY;
                    shellCamDistance = Mathf.Clamp(shellCamDistance - notches * 0.38f, 0.55f, 18f);
                }
            }
#else
            if (Input.GetMouseButton(1))
            {
                _shellOrbitYaw += Input.GetAxis("Mouse X") * 4.5f;
                _shellOrbitPitch = Mathf.Clamp(_shellOrbitPitch - Input.GetAxis("Mouse Y") * 4.5f, -35f, 65f);
            }
            float scroll = Input.GetAxis("Mouse ScrollWheel");
            if (Mathf.Abs(scroll) > 0.001f)
            {
                shellCamDistance = Mathf.Clamp(shellCamDistance - scroll * 3.2f, 0.55f, 18f);
            }
#endif
        }

        private void HandleImpactOrbitPanZoom()
        {
#if ENABLE_INPUT_SYSTEM
            var mouse = Mouse.current;
            if (mouse != null)
            {
                Vector2 delta = mouse.delta.ReadValue();

                if (mouse.rightButton.isPressed)
                {
                    _impactOrbitYaw += delta.x * orbitSensitivity;
                    _impactOrbitPitch = Mathf.Clamp(_impactOrbitPitch - delta.y * orbitSensitivity, 2f, 84f);
                }

                if (mouse.middleButton.isPressed)
                {
                    float panScale = panSensitivity * Mathf.Max(4f, _impactCamDistance);
                    _impactFocusOffset -= transform.right * (delta.x * panScale);
                    _impactFocusOffset -= transform.up * (delta.y * panScale);
                    _impactFocusOffset.y = Mathf.Clamp(_impactFocusOffset.y, 0.2f, 45f);
                }

                float scrollY = mouse.scroll.ReadValue().y;
                if (Mathf.Abs(scrollY) > 0.001f)
                {
                    float notches = Mathf.Abs(scrollY) > 10f ? (scrollY / 120f) : scrollY;
                    float step = Mathf.Max(1.2f, _impactCamDistance * 0.14f);
                    _impactCamDistance = Mathf.Clamp(_impactCamDistance - notches * step, 3.0f, 140.0f);
                }
            }
#else
            if (Input.GetMouseButton(1))
            {
                _impactOrbitYaw += Input.GetAxis("Mouse X") * 5.0f;
                _impactOrbitPitch = Mathf.Clamp(_impactOrbitPitch - Input.GetAxis("Mouse Y") * 5.0f, 2f, 84f);
            }
            if (Input.GetMouseButton(2))
            {
                float panScale = 0.08f * Mathf.Max(4f, _impactCamDistance);
                _impactFocusOffset -= transform.right * (Input.GetAxis("Mouse X") * panScale);
                _impactFocusOffset -= transform.up * (Input.GetAxis("Mouse Y") * panScale);
                _impactFocusOffset.y = Mathf.Clamp(_impactFocusOffset.y, 0.2f, 45f);
            }
            float scroll = Input.GetAxis("Mouse ScrollWheel");
            if (Mathf.Abs(scroll) > 0.001f)
            {
                float step = Mathf.Max(8f, _impactCamDistance * 1.1f);
                _impactCamDistance = Mathf.Clamp(_impactCamDistance - scroll * step, 3.0f, 140.0f);
            }
#endif
        }

        private void HandleOrbitPanZoomInput()
        {
#if ENABLE_INPUT_SYSTEM
            var mouse = Mouse.current;
            if (mouse != null)
            {
                Vector2 delta = mouse.delta.ReadValue();

                if (mouse.rightButton.isPressed)
                {
                    yaw += delta.x * orbitSensitivity;
                    pitch = Mathf.Clamp(pitch - delta.y * orbitSensitivity, 2f, 80f);
                }

                if (mouse.middleButton.isPressed)
                {
                    float panScale = panSensitivity * Mathf.Max(1.5f, distance);
                    _focusOffset -= transform.right * (delta.x * panScale);
                    _focusOffset -= transform.up * (delta.y * panScale);
                    _focusOffset.y = Mathf.Clamp(_focusOffset.y, 0.2f, 6.0f);
                }

                float scrollY = mouse.scroll.ReadValue().y;
                if (Mathf.Abs(scrollY) > 0.001f)
                {
                    float notches = Mathf.Abs(scrollY) > 10f ? (scrollY / 120f) : scrollY;
                    distance = Mathf.Clamp(distance - notches * zoomPerNotch, minDistance, maxDistance);
                }
            }
#else
            if (Input.GetMouseButton(1))
            {
                yaw += Input.GetAxis("Mouse X") * 5.0f;
                pitch = Mathf.Clamp(pitch - Input.GetAxis("Mouse Y") * 5.0f, 2f, 80f);
            }
            if (Input.GetMouseButton(2))
            {
                float panScale = 0.08f * Mathf.Max(1.5f, distance);
                _focusOffset -= transform.right * (Input.GetAxis("Mouse X") * panScale);
                _focusOffset -= transform.up * (Input.GetAxis("Mouse Y") * panScale);
                _focusOffset.y = Mathf.Clamp(_focusOffset.y, 0.2f, 6.0f);
            }
            float scroll = Input.GetAxis("Mouse ScrollWheel");
            if (Mathf.Abs(scroll) > 0.001f)
            {
                distance = Mathf.Clamp(distance - scroll * 10.0f, minDistance, maxDistance);
            }
#endif
        }

        private static bool WasKeyPressed_C()
        {
#if ENABLE_INPUT_SYSTEM
            return Keyboard.current != null && Keyboard.current.cKey.wasPressedThisFrame;
#else
            return Input.GetKeyDown(KeyCode.C);
#endif
        }

        private static bool WasKeyPressed_X()
        {
#if ENABLE_INPUT_SYSTEM
            return Keyboard.current != null && Keyboard.current.xKey.wasPressedThisFrame;
#else
            return Input.GetKeyDown(KeyCode.X);
#endif
        }

        private static bool WasKeyPressed_K()
        {
#if ENABLE_INPUT_SYSTEM
            return Keyboard.current != null && Keyboard.current.kKey.wasPressedThisFrame;
#else
            return Input.GetKeyDown(KeyCode.K);
#endif
        }

        private static bool WasKeyPressed_F()
        {
#if ENABLE_INPUT_SYSTEM
            return Keyboard.current != null && Keyboard.current.fKey.wasPressedThisFrame;
#else
            return Input.GetKeyDown(KeyCode.F);
#endif
        }

        private static bool WasKeyPressed_L()
        {
#if ENABLE_INPUT_SYSTEM
            return Keyboard.current != null && Keyboard.current.lKey.wasPressedThisFrame;
#else
            return Input.GetKeyDown(KeyCode.L);
#endif
        }

        private static bool WasKeyPressed_H()
        {
#if ENABLE_INPUT_SYSTEM
            return Keyboard.current != null && Keyboard.current.hKey.wasPressedThisFrame;
#else
            return Input.GetKeyDown(KeyCode.H);
#endif
        }

        private static bool WasKeyPressed_Z()
        {
#if ENABLE_INPUT_SYSTEM
            return Keyboard.current != null && Keyboard.current.zKey.wasPressedThisFrame;
#else
            return Input.GetKeyDown(KeyCode.Z);
#endif
        }
    }
}
