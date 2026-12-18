using System.Collections.Generic;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace M101Howitzer
{
    public enum MissionTargetPreset
    {
        StandardCompound,
        TrenchCoverVT,
        BunkerDelay,
        DirectArmorColumn
    }

    /// <summary>
    /// [F11] Authentic ROK Army KM101A1 / U.S. M101A1 105mm Field Artilleryman Qualification Tutorial,
    /// Dynamic Recognizable 3D Mission Target Auto-Spawner & Always-On Forward Observer (FO) Spotter Radio!
    /// </summary>
    public class M101TutorialManager : MonoBehaviour
    {
        public bool isTutorialOpen = false;
        public int currentCourse = 0; // 0..5 (제1과 ~ 제6과 최종검정)
        public int currentStep = 0;

        private M101HowitzerController _ctrl;
        private M101OrbitCamera _cam;
        private AudioSource _radioAudio;
        private AudioClip _squelchClip;
        private AudioClip _completeClip;

        // Active dynamically spawned mission target compound
        private GameObject _activeMissionTargetRoot;
        private M101Destructible _primaryMissionTarget;
        private bool _hasActiveTarget;
        private Vector3 _activeTargetPos;
        private float _activeTargetRangeM;
        private float _activeTargetAzDeg;
        private string _activeTargetName = "";
        private string _activeTargetTag = "";
        private float _activeTargetTagHeight = 4.2f;

        // Always-on FO (Forward Observer) Spotter Radio state
        private string _lastFoRadioText = "";
        private float _lastFoRadioTime = -999f;
        private DetonationReport _lastDetonation;
        private float _lastDetonationMissM = 9999f;
        private bool _hasNewDetonationThisStep;

        // Step progression tracking
        private int _stepStartShots;
        private int _stepStartReloads;
        private bool _stepCompletedFlash;
        private float _stepCompleteTimer;
        private bool _course1ShiftedDeflection;
        private bool _course4BracketShotFired;

        // Course 6 randomized Final Qualification state
        private float _qualIndirectRangeM = 3200f;
        private int _qualIndirectDeflMils = 3240;
        private float _qualIndirectAzDeg = -2.25f;
        private float _qualDirectRangeM = 180f;
        private float _qualDirectAzDeg = 3.5f;
        private int _qualTotalShots;
        private float _qualStartTime;
        private bool _qualPassed;
        private string _qualGradeText = "";

        // Saved assist states so we cleanly restore them when leaving Course 5 / Course 6
        private bool _savedRk4Assist = true;
        private bool _hasSavedAssist;

        // GUI styles
        private Texture2D _cardBgTex;
        private Texture2D _cardBorderTex;
        private Texture2D _actionBoxTex;
        private Texture2D _actionBorderTex;
        private Texture2D _foBgTex;
        private Texture2D _tabActiveTex;
        private Texture2D _tabIdleTex;
        private Texture2D _progBgTex;
        private Texture2D _progFillTex;
        private Texture2D _markerBgTex;
        private GUIStyle _titleStyle;
        private GUIStyle _actionStyle;
        private GUIStyle _checklistStyle;
        private GUIStyle _tipStyle;
        private GUIStyle _radioStyle;
        private GUIStyle _btnStyle;
        private GUIStyle _tabBtnStyle;
        private GUIStyle _markerStyle;

        private static readonly string[] CourseShortNames =
        {
            "1.방열",
            "2.장전·사각",
            "3.간접곡사",
            "4.협차·신관",
            "5.광학직사",
            "6.최종검정"
        };

        private void Awake()
        {
            _ctrl = GetComponent<M101HowitzerController>();
            CreateRadioAudio();
        }

        private void OnEnable()
        {
            M101Projectile.OnShellDetonated += HandleShellDetonated;
        }

        // Cached static proving-ground Target_Complex_* objects (hidden cleanly during tutorial!)
        private readonly List<GameObject> _staticRangeTargets = new List<GameObject>();
        private bool _staticTargetsCached;

        private void OnDisable()
        {
            M101Projectile.OnShellDetonated -= HandleShellDetonated;
            SetStaticRangeTargetsVisible(true);
            RestoreAssistsIfNeeded();
        }

        private void Start()
        {
            if (_ctrl == null) _ctrl = GetComponent<M101HowitzerController>();
            FindOrbitCam();
            CacheStaticRangeTargets();
        }

        private void CacheStaticRangeTargets()
        {
            if (_staticTargetsCached) return;
            _staticTargetsCached = true;
            _staticRangeTargets.Clear();

            GameObject rangeRoot = GameObject.Find("Artillery_Firing_Range");
            if (rangeRoot == null) return;
            foreach (Transform child in rangeRoot.transform)
            {
                if (child != null && child.name.StartsWith("Target_Complex_"))
                {
                    _staticRangeTargets.Add(child.gameObject);
                }
            }
        }

        private void SetStaticRangeTargetsVisible(bool visible)
        {
            CacheStaticRangeTargets();
            for (int i = 0; i < _staticRangeTargets.Count; i++)
            {
                if (_staticRangeTargets[i] != null && _staticRangeTargets[i].activeSelf != visible)
                {
                    _staticRangeTargets[i].SetActive(visible);
                }
            }
        }

        private void ClearMissionTarget()
        {
            if (_activeMissionTargetRoot != null)
            {
                Destroy(_activeMissionTargetRoot);
                _activeMissionTargetRoot = null;
            }
            _primaryMissionTarget = null;
            _hasActiveTarget = false;
            _activeTargetName = "";
            _activeTargetTag = "";
        }

        private void FindOrbitCam()
        {
            if (_cam == null && Camera.main != null)
            {
                _cam = Camera.main.GetComponent<M101OrbitCamera>();
            }
        }

        public void ToggleTutorial()
        {
            isTutorialOpen = !isTutorialOpen;
            if (isTutorialOpen)
            {
                // Hide all static proving-ground Target_Complex_* so ONLY the current tutorial mission target is on the field!
                SetStaticRangeTargetsVisible(false);

                // Auto-switch bulky Left HUD to sleek 1-line CompactMini so tutorial card has 100% clean breathing room!
                if (_ctrl != null && _ctrl.hudMode == HudDisplayMode.Full)
                {
                    _ctrl.hudMode = HudDisplayMode.CompactMini;
                    _ctrl.showHud = false;
                }
                PlaySquelch();
                StartCourse(currentCourse, currentStep);
            }
            else
            {
                ClearMissionTarget();
                SetStaticRangeTargetsVisible(true);
                RestoreAssistsIfNeeded();
            }
        }

        private void RestoreAssistsIfNeeded()
        {
            if (_ctrl != null) _ctrl.tutorialLocksAutoAim = false;
            if (_hasSavedAssist)
            {
                FindOrbitCam();
                if (_cam != null) _cam.showRk4BallisticAssist = _savedRk4Assist;
                _hasSavedAssist = false;
            }
        }

        private void Update()
        {
            if (_ctrl == null) _ctrl = GetComponent<M101HowitzerController>();
            FindOrbitCam();

            if (WasKeyPressed_F11() && (_ctrl == null || !_ctrl.IsTypingUI))
            {
                ToggleTutorial();
            }

            if (!isTutorialOpen || _ctrl == null) return;

            bool lockRk4 = (currentCourse == 4) || (currentCourse == 5 && !_qualPassed);
            if (lockRk4 && _cam != null)
            {
                if (!_hasSavedAssist)
                {
                    _savedRk4Assist = _cam.showRk4BallisticAssist;
                    _hasSavedAssist = true;
                }
                _cam.showRk4BallisticAssist = false;
            }
            else if (!lockRk4 && _hasSavedAssist)
            {
                if (_cam != null) _cam.showRk4BallisticAssist = _savedRk4Assist;
                _hasSavedAssist = false;
            }
            _ctrl.tutorialLocksAutoAim = (currentCourse == 5 && !_qualPassed);

            if (_stepCompletedFlash)
            {
                _stepCompleteTimer -= Time.deltaTime;
                if (_stepCompleteTimer <= 0f)
                {
                    _stepCompletedFlash = false;
                    AdvanceToNextStep();
                }
                return;
            }

            if (CheckCurrentStepCompletion())
            {
                _stepCompletedFlash = true;
                _stepCompleteTimer = 1.0f;
                PlayCompleteChime();
            }
        }

        public void StartCourse(int courseIdx, int stepIdx = 0)
        {
            currentCourse = Mathf.Clamp(courseIdx, 0, 5);
            currentStep = Mathf.Max(0, stepIdx);
            _stepCompletedFlash = false;
            _qualPassed = false;
            _course1ShiftedDeflection = false;
            _course4BracketShotFired = false;

            if (_ctrl == null) _ctrl = GetComponent<M101HowitzerController>();
            FindOrbitCam();

            if (currentCourse == 5 && currentStep == 0)
            {
                _qualIndirectRangeM = Mathf.Round(Random.Range(2200f, 4600f) / 100f) * 100f;
                int offsetMils = Random.Range(25, 65) * (Random.value > 0.5f ? 1 : -1);
                _qualIndirectDeflMils = 3200 + offsetMils;
                _qualIndirectAzDeg = -offsetMils * (360f / 6400f);

                _qualDirectRangeM = Mathf.Round(Random.Range(3f, 7f)) * 100f; // 300m..700m real supersonic direct fire!
                _qualDirectAzDeg = Random.Range(-5.5f, 5.5f);
                _qualTotalShots = 0;
                _qualStartTime = Time.time;
            }

            SetupEnvironmentForStep(currentCourse, currentStep);
            MarkStepStarted();
            PlaySquelch();
        }

        private void MarkStepStarted()
        {
            _stepStartShots = _ctrl != null ? _ctrl.TotalShotsFired : 0;
            _stepStartReloads = _ctrl != null ? _ctrl.TotalReloadsCompleted : 0;
            _hasNewDetonationThisStep = false;
        }

        private void AdvanceToNextStep()
        {
            int maxSteps = GetStepCountForCourse(currentCourse);
            if (currentStep + 1 < maxSteps)
            {
                currentStep++;
                SetupEnvironmentForStep(currentCourse, currentStep);
                MarkStepStarted();
                PlaySquelch();
            }
            else if (currentCourse < 5)
            {
                StartCourse(currentCourse + 1, 0);
            }
            else
            {
                _qualPassed = true;
                RestoreAssistsIfNeeded();
                float elapsed = Mathf.Max(1f, Time.time - _qualStartTime);
                if (_qualTotalShots <= 3)
                    _qualGradeText = $"🎖️ 특등 포수 (S등급) — 총 {_qualTotalShots}발 · {elapsed:0}초!";
                else if (_qualTotalShots <= 5)
                    _qualGradeText = $"🥇 1급 포수 (A등급) — 총 {_qualTotalShots}발 · {elapsed:0}초!";
                else
                    _qualGradeText = $"🥈 2급 포수 (B등급) — 총 {_qualTotalShots}발 · {elapsed:0}초!";
                PlayCompleteChime();
            }
        }

        private static int GetStepCountForCourse(int course)
        {
            switch (course)
            {
                case 0: return 3;
                case 1: return 5;
                case 2: return 5;
                case 3: return 3;
                case 4: return 4;
                case 5: return 2;
                default: return 1;
            }
        }

        private void SetupEnvironmentForStep(int course, int step)
        {
            if (_ctrl == null) return;

            if (course == 0 && step == 0)
            {
                ClearMissionTarget();
                // Always start Course 1 (방열) in unemplaced travel state so user genuinely deploys trails [T] & stakes aiming posts [P]!
                _ctrl.SetEmplacementState(trailFolded: true, aimingPostsPlanted: false);
            }
            else if (course >= 1 && (_ctrl.isTrailFolded || !_ctrl.isAimingPostsPlanted))
            {
                // Auto-emplace trails & aiming posts when jumping directly into firing courses 2..6
                _ctrl.SetEmplacementState(trailFolded: false, aimingPostsPlanted: true);
            }

            if (course == 1 && step == 0)
            {
                _ctrl.ballisticMode = BallisticScaleMode.CompactRange;
                _ctrl.chargeZone = 1;
                _ctrl.UnloadChamberForDrill();
                _ctrl.SetFiringTableTarget(200f, false);
                _ctrl.SetGunLayAngles(0f, 2f, M101HowitzerController.AimingPostAzimuthDeg);
                SpawnMissionTargetCompound(200f, 0f, MissionTargetPreset.StandardCompound, "기초사격 적 진지 (200m)", "적 진지 · 200m");
            }
            else if (course == 2 && step == 0)
            {
                _ctrl.ballisticMode = BallisticScaleMode.RealWorld11km;
                _ctrl.chargeZone = 5;
                _ctrl.fuzeType = ArtilleryFuzeType.PointDetonating_PD;
                _ctrl.SetFiringTableTarget(1500f, false);
                _ctrl.SetGunLayAngles(0f, 4f, M101HowitzerController.AimingPostAzimuthDeg);
                float azDeg = -45f * (360f / 6400f);
                SpawnMissionTargetCompound(3500f, azDeg, MissionTargetPreset.StandardCompound, "산 너머 적 포진지 (3,500m)", "적 포진지 · 3,500m (편각 3245)");
            }
            else if (course == 3 && step == 0)
            {
                _course4BracketShotFired = false;
                _ctrl.ballisticMode = BallisticScaleMode.RealWorld11km;
                _ctrl.fuzeType = ArtilleryFuzeType.PointDetonating_PD;
                FiringSolution shortSol = M101Ballistics.SolveForTargetRange(2200f, BallisticScaleMode.RealWorld11km, _ctrl.windVelocity, false);
                float initPitch = shortSol.valid ? shortSol.pitchDegrees : 10f;
                if (shortSol.valid) _ctrl.chargeZone = shortSol.recommendedCharge;
                _ctrl.SetFiringTableTarget(2200f, false);
                _ctrl.SetGunLayAngles(0f, initPitch, M101HowitzerController.AimingPostAzimuthDeg);
                float azDeg = +35f * (360f / 6400f);
                SpawnMissionTargetCompound(2400f, azDeg, MissionTargetPreset.StandardCompound, "협차 표적 (2,400m)", "적 진지 · 2,400m (편각 3165)");
            }
            else if (course == 3 && step == 1)
            {
                _ctrl.ballisticMode = BallisticScaleMode.CompactRange;
                _ctrl.chargeZone = 4;
                _ctrl.fuzeType = ArtilleryFuzeType.PointDetonating_PD;
                FiringSolution sol = M101Ballistics.SolveForTargetRange(200f, BallisticScaleMode.CompactRange, _ctrl.windVelocity, false);
                _ctrl.SetFiringTableTarget(200f, false);
                _ctrl.SetGunLayAngles(0f, sol.valid ? sol.pitchDegrees : 15f, M101HowitzerController.AimingPostAzimuthDeg);
                SpawnMissionTargetCompound(200f, 0f, MissionTargetPreset.TrenchCoverVT, "엄폐 참호 (200m)", "엄폐 참호 · VT 공중폭발 권장 (200m)");
            }
            else if (course == 3 && step == 2)
            {
                _ctrl.ballisticMode = BallisticScaleMode.CompactRange;
                _ctrl.chargeZone = 5;
                _ctrl.fuzeType = ArtilleryFuzeType.PointDetonating_PD;
                FiringSolution sol = M101Ballistics.SolveForTargetRange(180f, BallisticScaleMode.CompactRange, _ctrl.windVelocity, false);
                _ctrl.SetFiringTableTarget(180f, false);
                _ctrl.SetGunLayAngles(0f, sol.valid ? sol.pitchDegrees : 9f, M101HowitzerController.AimingPostAzimuthDeg);
                SpawnMissionTargetCompound(180f, 0f, MissionTargetPreset.BunkerDelay, "콘크리트 지휘벙커 (180m)", "콘크리트 벙커 · DELAY 필수 (180m)");
            }
            else if (course == 4 && step == 0)
            {
                // Authentic RealWorld11km Direct Fire! 400m armored vehicle -> flat ~1.2 deg supersonic trajectory (311 m/s Charge 5)!
                _ctrl.ballisticMode = BallisticScaleMode.RealWorld11km;
                _ctrl.fuzeType = ArtilleryFuzeType.PointDetonating_PD;
                _ctrl.isSightDoorOpen = false;
                _ctrl.SetFiringTableTarget(400f, false);
                _ctrl.SetGunLayAngles(0f, 0.2f, M101HowitzerController.AimingPostAzimuthDeg);
                SpawnMissionTargetCompound(400f, 3.0f, MissionTargetPreset.DirectArmorColumn, "적 장갑차 (400m · 실전탄도)", "적 장갑차 (폭 4m) · 400m");
            }
            else if (course == 5 && step == 0)
            {
                _ctrl.ballisticMode = BallisticScaleMode.RealWorld11km;
                _ctrl.fuzeType = ArtilleryFuzeType.PointDetonating_PD;
                _ctrl.SetFiringTableTarget(1500f, false);
                _ctrl.SetGunLayAngles(0f, 5f, M101HowitzerController.AimingPostAzimuthDeg);
                SpawnMissionTargetCompound(_qualIndirectRangeM, _qualIndirectAzDeg, MissionTargetPreset.StandardCompound,
                    $"최종검정 표적 ({_qualIndirectRangeM:0}m)", $"적 포병진지 · {_qualIndirectRangeM:0}m");
            }
            else if (course == 5 && step == 1)
            {
                _ctrl.ballisticMode = BallisticScaleMode.RealWorld11km;
                _ctrl.fuzeType = ArtilleryFuzeType.PointDetonating_PD;
                _ctrl.isSightDoorOpen = false;
                _ctrl.SetFiringTableTarget(_qualDirectRangeM, false);
                _ctrl.SetGunLayAngles(0f, 0.2f, M101HowitzerController.AimingPostAzimuthDeg);
                SpawnMissionTargetCompound(_qualDirectRangeM, _qualDirectAzDeg, MissionTargetPreset.DirectArmorColumn,
                    $"최종검정 장갑차 ({_qualDirectRangeM:0}m · 실전탄도)", $"돌입 적 장갑차 · {_qualDirectRangeM:0}m");
            }
        }

        private bool CheckCurrentStepCompletion()
        {
            if (_ctrl == null) return false;
            float defl = _ctrl.CurrentDeflectionMils;

            switch (currentCourse)
            {
                case 0:
                    if (currentStep == 0) return _ctrl.trailFold01 < 0.08f && _ctrl.aimingPosts01 > 0.92f;
                    if (currentStep == 1) return _cam != null && _cam.currentMode == M101OrbitCamera.CamMode.PanoramicSight && Mathf.Abs(defl - 3200f) <= 10f;
                    if (currentStep == 2)
                    {
                        if (Mathf.Abs(defl - 3200f) >= 18f) _course1ShiftedDeflection = true;
                        return _course1ShiftedDeflection && Mathf.Abs(defl - 3200f) <= 5f;
                    }
                    break;

                case 1:
                    if (currentStep == 0) return _ctrl.BreechOpen01 > 0.88f;
                    if (currentStep == 1) return _ctrl.chargeZone == 4 && _ctrl.fuzeType == ArtilleryFuzeType.PointDetonating_PD && _ctrl.IsLoaded && _ctrl.BreechOpen01 < 0.08f;
                    if (currentStep == 2)
                    {
                        float reqPitch = SolveElevationForCurrentCharge(200f, BallisticScaleMode.CompactRange, _ctrl.chargeZone);
                        return Mathf.Abs(_ctrl.CurrentPitch - reqPitch) <= 1.8f;
                    }
                    if (currentStep == 3) return _ctrl.TotalShotsFired > _stepStartShots;
                    if (currentStep == 4) return _ctrl.TotalReloadsCompleted > _stepStartReloads && _ctrl.IsLoaded;
                    break;

                case 2:
                    if (currentStep == 0)
                    {
                        FiringSolution s = GetCachedCourse3Solution(_ctrl.windVelocity);
                        float reqPitch = s.valid ? s.pitchDegrees : 16f;
                        return _ctrl.ballisticMode == BallisticScaleMode.RealWorld11km
                            && Mathf.Abs(_ctrl.FiringTableTargetRange - 3500f) <= 60f
                            && Mathf.Abs(_ctrl.CurrentPitch - reqPitch) <= 1.2f;
                    }
                    if (currentStep == 1) return _cam != null && _cam.currentMode == M101OrbitCamera.CamMode.PanoramicSight;
                    if (currentStep == 2) return Mathf.Abs(defl - 3245f) <= 6f;
                    if (currentStep == 3)
                    {
                        float targetYaw = -45f * (360f / 6400f);
                        return Mathf.Abs(_ctrl.CurrentYaw - targetYaw) <= 0.55f && Mathf.Abs(defl - 3245f) <= 7f;
                    }
                    if (currentStep == 4)
                    {
                        return _hasNewDetonationThisStep && (_lastDetonationMissM <= 120f || _lastDetonation.hitTargets > 0);
                    }
                    break;

                case 3:
                    if (currentStep == 0)
                    {
                        if (_hasNewDetonationThisStep)
                        {
                            if (_lastDetonationMissM <= 75f || _lastDetonation.hitTargets > 0) return true;
                            _course4BracketShotFired = true;
                        }
                        return false;
                    }
                    if (currentStep == 1)
                    {
                        return _hasNewDetonationThisStep && _lastDetonation.isAirburst && (_lastDetonation.hitTargets > 0 || _lastDetonationMissM <= 30f);
                    }
                    if (currentStep == 2)
                    {
                        // Concrete Command Bunker MUST actually be destroyed by DELAY fuze!
                        return _primaryMissionTarget == null || _primaryMissionTarget.IsDestroyed;
                    }
                    break;

                case 4:
                    if (currentStep == 0) return _ctrl.sightDoor01 > 0.85f;
                    if (currentStep == 1) return _cam != null && _cam.currentMode == M101OrbitCamera.CamMode.ElbowDirectSight && _ctrl.chargeZone == 5;
                    if (currentStep == 2)
                    {
                        bool targetHitOrDead = (_primaryMissionTarget == null || _primaryMissionTarget.IsDestroyed)
                            || (_hasNewDetonationThisStep && (_lastDetonationMissM <= 22f || _lastDetonation.hitTargets > 0));
                        if (targetHitOrDead)
                        {
                            currentStep = 3;
                            return true;
                        }
                        // Authentic flat RealWorld11km elevation for 400m at active charge (~1.2 deg for Charge 5!)
                        float reqPitch = SolveElevationForCurrentCharge(400f, BallisticScaleMode.RealWorld11km, _ctrl.chargeZone);
                        return Mathf.Abs(_ctrl.CurrentYaw - 3.0f) <= 1.2f && Mathf.Abs(_ctrl.CurrentPitch - reqPitch) <= 0.85f;
                    }
                    if (currentStep == 3)
                    {
                        return (_primaryMissionTarget == null || _primaryMissionTarget.IsDestroyed)
                            || (_hasNewDetonationThisStep && (_lastDetonationMissM <= 22f || _lastDetonation.hitTargets > 0));
                    }
                    break;

                case 5:
                    if (_qualPassed) return false;
                    if (currentStep == 0) return _hasNewDetonationThisStep && (_lastDetonationMissM <= 90f || _lastDetonation.hitTargets > 0);
                    if (currentStep == 1) return (_primaryMissionTarget == null || _primaryMissionTarget.IsDestroyed)
                        || (_hasNewDetonationThisStep && (_lastDetonationMissM <= 24f || _lastDetonation.hitTargets > 0));
                    break;
            }
            return false;
        }

        private static readonly Dictionary<long, float> _chargeElevCache = new Dictionary<long, float>();
        private FiringSolution _cachedCourse3Sol;
        private Vector3 _cachedCourse3Wind = new Vector3(999f, 999f, 999f);

        private FiringSolution GetCachedCourse3Solution(Vector3 wind)
        {
            if ((wind - _cachedCourse3Wind).sqrMagnitude > 0.0001f)
            {
                _cachedCourse3Wind = wind;
                _cachedCourse3Sol = M101Ballistics.SolveForTargetRange(3500f, BallisticScaleMode.RealWorld11km, wind, false);
            }
            return _cachedCourse3Sol;
        }

        /// <summary>
        /// Solves exact low-angle elevation (degrees) for the SPECIFIC active charge & ballistic mode!
        /// Cached in O(1) dictionary so Update() & OnGUI() perform ZERO per-frame RK4 loops!
        /// </summary>
        private static float SolveElevationForCurrentCharge(float rangeM, BallisticScaleMode mode, int charge)
        {
            long key = ((long)Mathf.RoundToInt(rangeM * 10f) << 12) | ((long)((int)mode & 0xF) << 4) | (long)(charge & 0xF);
            if (_chargeElevCache.TryGetValue(key, out float cachedDeg)) return cachedDeg;

            float v0 = M101Ballistics.GetMuzzleVelocity(mode, charge);
            float lo = 0f, hi = 45f;
            for (int iter = 0; iter < 12; iter++)
            {
                float mid = 0.5f * (lo + hi);
                FiringSolution sol = M101Ballistics.SimulateTrajectory(v0, mid, Vector3.zero, mode, 1.4f, 1.2f, charge);
                if (sol.valid && sol.predictedRangeMeters < rangeM) lo = mid;
                else hi = mid;
            }
            float res = 0.5f * (lo + hi);
            _chargeElevCache[key] = res;
            return res;
        }

        private void HandleShellDetonated(DetonationReport rep)
        {
            _lastDetonation = rep;
            _hasNewDetonationThisStep = true;
            if (isTutorialOpen && currentCourse == 5 && !_qualPassed) _qualTotalShots++;

            // Immediate priority alert if a Concrete Command Bunker blocked a PD/VT round!
            if (Time.time - M101Destructible.LastArmorBlockedTime < 0.35f && !string.IsNullOrEmpty(M101Destructible.LastArmorBlockedMessage))
            {
                _lastFoRadioText = $"<color=#FF6B6B><b>{M101Destructible.LastArmorBlockedMessage}</b></color>";
                _lastFoRadioTime = Time.time;
                PlaySquelch();
                return;
            }

            Vector3 refTargetPos;
            string refName;
            if (_hasActiveTarget && _activeMissionTargetRoot != null)
            {
                refTargetPos = _activeTargetPos;
                refName = _activeTargetName;
            }
            else if (TryFindNearestDestructible(rep.impactPos, out Vector3 nearPos, out string nearName))
            {
                refTargetPos = nearPos;
                refName = nearName;
            }
            else
            {
                return;
            }

            Vector3 gunPos = _ctrl != null ? _ctrl.transform.position : Vector3.zero;
            Vector3 toTgt = refTargetPos - gunPos; toTgt.y = 0f;
            Vector3 toImp = rep.impactPos - gunPos; toImp.y = 0f;

            float tgtDist = toTgt.magnitude;
            float impDist = toImp.magnitude;
            float rangeErr = impDist - tgtDist;
            float signedDeg = (tgtDist > 1f && impDist > 1f) ? Vector3.SignedAngle(toTgt, toImp, Vector3.up) : 0f;
            float latMils = signedDeg * (6400f / 360f);
            _lastDetonationMissM = Vector2.Distance(new Vector2(refTargetPos.x, refTargetPos.z), new Vector2(rep.impactPos.x, rep.impactPos.z));

            float lethalThresh = tgtDist > 800f ? 42f : 14f;
            if (_lastDetonationMissM <= lethalThresh || rep.destroyedTargets > 0)
            {
                _lastFoRadioText = $"<color=#7CFC00><b>[FO 관측]</b></color> \"{refName} <b>명중!</b> (오차 {_lastDetonationMissM:0}m · 파괴 {rep.destroyedTargets})\"";
            }
            else
            {
                string latObs = Mathf.Abs(latMils) < 2f ? "방향 일치" : (latMils > 0f ? $"우측 {latMils:0}밀" : $"좌측 {Mathf.Abs(latMils):0}밀");
                string rngObs = Mathf.Abs(rangeErr) < 12f ? "거리 일치" : (rangeErr < 0f ? $"단탄 {Mathf.Abs(rangeErr):0}m" : $"장탄 {rangeErr:0}m");
                string latFix = Mathf.Abs(latMils) < 2f ? "편각 유지" : (latMils > 0f ? $"좌가 +{latMils:0}밀" : $"우감 -{Mathf.Abs(latMils):0}밀");
                string rngFix = Mathf.Abs(rangeErr) < 12f ? "거리 유지" : (rangeErr < 0f ? $"늘려 {Mathf.Abs(rangeErr):0}m" : $"줄여 {rangeErr:0}m");

                _lastFoRadioText = $"<color=#FFD166><b>[FO 관측]</b></color> \"{latObs} · {rngObs} → <b>수정: {latFix}, {rngFix}!</b>\"";
            }
            _lastFoRadioTime = Time.time;
            PlaySquelch();
        }

        private static bool TryFindNearestDestructible(Vector3 fromPos, out Vector3 bestPos, out string bestName)
        {
            bestPos = Vector3.zero;
            bestName = "";
            float bestDist = 450f;
#if UNITY_2023_1_OR_NEWER
            M101Destructible[] all = FindObjectsByType<M101Destructible>(FindObjectsSortMode.None);
#else
            M101Destructible[] all = FindObjectsOfType<M101Destructible>();
#endif
            foreach (M101Destructible d in all)
            {
                if (d == null || d.IsDestroyed) continue;
                float dist = Vector2.Distance(new Vector2(fromPos.x, fromPos.z), new Vector2(d.transform.position.x, d.transform.position.z));
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestPos = d.transform.position;
                    bestName = d.transform.parent != null ? d.transform.parent.name : d.name;
                }
            }
            return bestDist < 450f;
        }

        public void SpawnFreeFireTargetAt(float rangeMeters, float azimuthDegFromForward)
        {
            string lbl = rangeMeters >= 1000f
                ? $"지정 표적 ({rangeMeters / 1000f:0.0}km)"
                : $"지정 표적 ({rangeMeters:0}m)";
            SpawnMissionTargetCompound(rangeMeters, azimuthDegFromForward, MissionTargetPreset.StandardCompound, lbl, lbl);
            _lastFoRadioText = $"<color=#90E0EF><b>[표적 생성]</b></color> \"{lbl} 위치에 적 진지(장갑차·벙커) 생성 완료!\"";
            _lastFoRadioTime = Time.time;
        }

        /// <summary>
        /// Dynamically spawns recognizable 3D enemy armored vehicles, reinforced DELAY-only concrete bunkers,
        /// and fortified trenches right at (rangeMeters, azimuthDegFromForward).
        /// </summary>
        public void SpawnMissionTargetCompound(float rangeMeters, float azimuthDegFromForward, MissionTargetPreset preset, string label, string shortTag = null)
        {
            if (_activeMissionTargetRoot != null)
            {
                Destroy(_activeMissionTargetRoot);
                _activeMissionTargetRoot = null;
            }
            _primaryMissionTarget = null;

            Vector3 gunOrigin = _ctrl != null ? _ctrl.transform.position : Vector3.zero;
            Vector3 gunFwd = _ctrl != null ? _ctrl.transform.forward : Vector3.forward;
            Vector3 dir = Quaternion.AngleAxis(azimuthDegFromForward, Vector3.up) * gunFwd;
            dir.y = 0f;
            dir.Normalize();

            Vector3 targetPos = new Vector3(gunOrigin.x, 0f, gunOrigin.z) + dir * rangeMeters;
            bool isLongRange = rangeMeters >= 900f;

            GameObject root = new GameObject("Mission_AutoTarget_" + label);
            root.transform.position = targetPos;
            root.transform.rotation = Quaternion.LookRotation(-dir, Vector3.up);

            Shader sh = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            Material matRed = MakeMat(sh, new Color(0.88f, 0.22f, 0.12f), 0.08f, 0.35f);
            Material matWhite = MakeMat(sh, new Color(0.95f, 0.95f, 0.92f), 0.05f, 0.30f);
            Material matSmoke = MakeMat(sh, new Color(1.0f, 0.45f, 0.10f), 0.0f, 0.20f);
            Material matBunker = MakeMat(sh, new Color(0.50f, 0.50f, 0.47f), 0.05f, 0.20f);
            Material matDarkSlit = MakeMat(sh, new Color(0.06f, 0.06f, 0.07f), 0.05f, 0.10f);
            Material matBrick = MakeMat(sh, new Color(0.58f, 0.30f, 0.22f), 0.02f, 0.20f);
            Material matCrate = MakeMat(sh, new Color(0.54f, 0.43f, 0.27f), 0.05f, 0.28f);
            Material matArmor = MakeMat(sh, new Color(0.25f, 0.33f, 0.20f), 0.25f, 0.38f);
            Material matTire = MakeMat(sh, new Color(0.08f, 0.08f, 0.09f), 0.02f, 0.14f);
            Material matSteel = MakeMat(sh, new Color(0.32f, 0.35f, 0.34f), 0.72f, 0.52f);
            Material matHeadlight = MakeMat(sh, new Color(1.0f, 0.92f, 0.55f), 0.0f, 0.85f);

            // Tall signal marker pole + orange smoke sphere flanking the compound
            float markerH = isLongRange ? 18f : 5.2f;
            float markerW = isLongRange ? 1.5f : 0.36f;
            GameObject flagPole = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            flagPole.name = "Target_Signal_Marker";
            flagPole.transform.SetParent(root.transform, false);
            flagPole.transform.localPosition = new Vector3(isLongRange ? -12f : -6.2f, markerH * 0.5f, 0f);
            flagPole.transform.localScale = new Vector3(markerW, markerH * 0.5f, markerW);
            flagPole.GetComponent<Renderer>().sharedMaterial = matRed;
            Destroy(flagPole.GetComponent<Collider>());

            GameObject beacon = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            beacon.name = "Target_Orange_SmokeBeacon";
            beacon.transform.SetParent(root.transform, false);
            beacon.transform.localPosition = new Vector3(isLongRange ? -12f : -6.2f, markerH + (isLongRange ? 2.4f : 0.7f), 0f);
            beacon.transform.localScale = Vector3.one * (isLongRange ? 5.0f : 1.25f);
            beacon.GetComponent<Renderer>().sharedMaterial = matSmoke;
            Destroy(beacon.GetComponent<Collider>());

            if (preset == MissionTargetPreset.DirectArmorColumn)
            {
                // Unmistakable 4.0m wide 3D Armored Vehicle (6 wheels + sloped hull + turret + cannon barrel + headlights + red/white stripe!)
                _primaryMissionTarget = BuildRecognizableArmoredVehicle(
                    root.transform, Vector3.zero, 1.0f, matArmor, matTire, matSteel, matRed, matWhite, matHeadlight);
                _activeTargetTagHeight = 3.8f;

                // Flanking sandbag/brick walls
                for (int s = -1; s <= 1; s += 2)
                {
                    GameObject wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    wall.name = s < 0 ? "Flank_Wall_L" : "Flank_Wall_R";
                    wall.transform.SetParent(root.transform, false);
                    wall.transform.localPosition = new Vector3(s * 4.4f, 0.9f, 1.5f);
                    wall.transform.localScale = new Vector3(2.6f, 1.8f, 0.7f);
                    wall.GetComponent<Renderer>().sharedMaterial = matBrick;
                    AttachDestructible(wall, StructureArmorClass.BrickWall, 130f, 20f, false, 8, new Color(0.58f, 0.30f, 0.22f));
                }
            }
            else if (preset == MissionTargetPreset.TrenchCoverVT)
            {
                GameObject frontWall = GameObject.CreatePrimitive(PrimitiveType.Cube);
                frontWall.name = "Trench_Front_Revetment";
                frontWall.transform.SetParent(root.transform, false);
                frontWall.transform.localPosition = new Vector3(0f, 1.9f, 3.0f);
                frontWall.transform.localScale = new Vector3(11.0f, 3.8f, 1.1f);
                frontWall.GetComponent<Renderer>().sharedMaterial = matBrick;
                AttachDestructible(frontWall, StructureArmorClass.BrickWall, 260f, 35f, false, 10, new Color(0.58f, 0.30f, 0.22f));

                for (int i = -2; i <= 2; i++)
                {
                    GameObject crate = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    crate.name = $"Trench_Crate_{i + 3}";
                    crate.transform.SetParent(root.transform, false);
                    crate.transform.localPosition = new Vector3(i * 1.9f, 0.85f, -0.4f);
                    crate.transform.localScale = new Vector3(1.5f, 1.5f, 1.5f);
                    crate.GetComponent<Renderer>().sharedMaterial = (i == 0) ? matRed : matCrate;
                    M101Destructible cd = AttachDestructible(crate, StructureArmorClass.WoodCrate, 55f, 0f, false, 6, new Color(0.54f, 0.43f, 0.27f));
                    if (i == 0) _primaryMissionTarget = cd;
                    Rigidbody rb = crate.AddComponent<Rigidbody>();
                    rb.mass = 30f;
                }
                _activeTargetTagHeight = 4.6f;
            }
            else if (preset == MissionTargetPreset.BunkerDelay)
            {
                // Heavy Reinforced Concrete Command Bunker — STRICTLY DELAY-FUZE ONLY!
                _primaryMissionTarget = BuildRecognizableConcreteBunker(
                    root.transform, Vector3.zero, 1.15f, true, matBunker, matDarkSlit, matRed, matSteel);
                _activeTargetTagHeight = 5.4f;
            }
            else
            {
                float sc = isLongRange ? 1.55f : 1.0f;
                // Compound includes both a DELAY-capable/standard bunker + recognizable 3D armored vehicle + trench + crates!
                BuildRecognizableConcreteBunker(root.transform, Vector3.zero, sc, false, matBunker, matDarkSlit, matRed, matSteel);
                _primaryMissionTarget = BuildRecognizableArmoredVehicle(
                    root.transform, new Vector3(6.4f * sc, 0f, 1.8f * sc), sc, matArmor, matTire, matSteel, matRed, matWhite, matHeadlight);

                GameObject wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
                wall.name = "Enemy_Brick_Wall";
                wall.transform.SetParent(root.transform, false);
                wall.transform.localPosition = new Vector3(-5.6f * sc, 1.3f * sc, 2.2f * sc);
                wall.transform.localScale = new Vector3(5.6f * sc, 2.6f * sc, 0.8f * sc);
                wall.GetComponent<Renderer>().sharedMaterial = matBrick;
                AttachDestructible(wall, StructureArmorClass.BrickWall, 150f, 20f, false, 9, new Color(0.58f, 0.30f, 0.22f));

                for (int i = -1; i <= 1; i++)
                {
                    GameObject crate = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    crate.name = $"Enemy_Ammo_Crate_{i + 2}";
                    crate.transform.SetParent(root.transform, false);
                    crate.transform.localPosition = new Vector3((-5.6f + i * 1.8f) * sc, 0.8f * sc, -0.5f * sc);
                    crate.transform.localScale = Vector3.one * (1.5f * sc);
                    crate.GetComponent<Renderer>().sharedMaterial = (i == 0) ? matRed : matCrate;
                    AttachDestructible(crate, StructureArmorClass.WoodCrate, 65f, 0f, false, 7, new Color(0.54f, 0.43f, 0.27f));
                    Rigidbody rb = crate.AddComponent<Rigidbody>();
                    rb.mass = 35f;
                }
                _activeTargetTagHeight = isLongRange ? 9.0f : 4.8f;
            }

            _activeMissionTargetRoot = root;
            _hasActiveTarget = true;
            _activeTargetPos = targetPos;
            _activeTargetRangeM = rangeMeters;
            _activeTargetAzDeg = azimuthDegFromForward;
            _activeTargetName = label;
            _activeTargetTag = string.IsNullOrEmpty(shortTag) ? label : shortTag;
        }

        private static void SafeDestroyCollider(GameObject go)
        {
            Collider c = go.GetComponent<Collider>();
            if (c == null) return;
            if (Application.isPlaying) Destroy(c);
            else DestroyImmediate(c);
        }

        /// <summary>
        /// Builds an unmistakable 3D 6-wheeled Armored Fighting Vehicle / Tank silhouette
        /// (sloped hull, 6 rubber road wheels with hubs, track skirts, turret + long cannon barrel, headlights, tactical stripe).
        /// Width = 4.0m * scale (matches M16A1D 4m stadia bars!).
        /// </summary>
        public static M101Destructible BuildRecognizableArmoredVehicle(
            Transform parent, Vector3 localPos, float scale,
            Material armorMat, Material tireMat, Material steelMat, Material redMat, Material whiteMat, Material lightMat)
        {
            GameObject veh = new GameObject("Enemy_Armored_Vehicle");
            veh.transform.SetParent(parent, false);
            veh.transform.localPosition = localPos;
            veh.transform.localScale = Vector3.one * scale;

            // Main armored hull (3.6m wide + wheel track skirts = 4.0m total width!)
            GameObject hull = GameObject.CreatePrimitive(PrimitiveType.Cube);
            hull.name = "Vehicle_Hull";
            hull.transform.SetParent(veh.transform, false);
            hull.transform.localPosition = new Vector3(0f, 1.15f, 0f);
            hull.transform.localScale = new Vector3(3.3f, 1.05f, 6.0f);
            hull.GetComponent<Renderer>().sharedMaterial = armorMat;

            // Sloped front armor glacis
            GameObject glacis = GameObject.CreatePrimitive(PrimitiveType.Cube);
            glacis.name = "Vehicle_Front_Glacis";
            glacis.transform.SetParent(veh.transform, false);
            glacis.transform.localPosition = new Vector3(0f, 1.08f, 3.05f);
            glacis.transform.localRotation = Quaternion.Euler(28f, 0f, 0f);
            glacis.transform.localScale = new Vector3(3.25f, 0.65f, 1.25f);
            glacis.GetComponent<Renderer>().sharedMaterial = armorMat;
            SafeDestroyCollider(glacis);

            // 6 Large Military Tires / Armored Road Wheels (3 per side, horizontal axle!) + steel hubcaps
            float[] wheelZ = { -2.05f, 0.0f, 2.05f };
            for (int side = -1; side <= 1; side += 2)
            {
                // Side track/fender skirt (total vehicle width = 4.0m!)
                GameObject fender = GameObject.CreatePrimitive(PrimitiveType.Cube);
                fender.name = side < 0 ? "Fender_L" : "Fender_R";
                fender.transform.SetParent(veh.transform, false);
                fender.transform.localPosition = new Vector3(side * 1.82f, 1.12f, 0f);
                fender.transform.localScale = new Vector3(0.36f, 0.24f, 6.2f);
                fender.GetComponent<Renderer>().sharedMaterial = steelMat;
                SafeDestroyCollider(fender);

                foreach (float wz in wheelZ)
                {
                    GameObject wheel = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                    wheel.name = "RoadWheel";
                    wheel.transform.SetParent(veh.transform, false);
                    wheel.transform.localPosition = new Vector3(side * 1.72f, 0.56f, wz);
                    wheel.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
                    wheel.transform.localScale = new Vector3(1.12f, 0.28f, 1.12f);
                    wheel.GetComponent<Renderer>().sharedMaterial = tireMat;
                    SafeDestroyCollider(wheel);

                    GameObject hub = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                    hub.name = "WheelHub";
                    hub.transform.SetParent(veh.transform, false);
                    hub.transform.localPosition = new Vector3(side * 1.86f, 0.56f, wz);
                    hub.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
                    hub.transform.localScale = new Vector3(0.52f, 0.16f, 0.52f);
                    hub.GetComponent<Renderer>().sharedMaterial = steelMat;
                    SafeDestroyCollider(hub);
                }

                // Twin bright front headlights
                GameObject hl = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                hl.name = "Headlight";
                hl.transform.SetParent(veh.transform, false);
                hl.transform.localPosition = new Vector3(side * 1.28f, 1.25f, 3.35f);
                hl.transform.localScale = Vector3.one * 0.30f;
                hl.GetComponent<Renderer>().sharedMaterial = lightMat;
                SafeDestroyCollider(hl);
            }

            // Armored Turret + Commander Cupola
            GameObject turret = GameObject.CreatePrimitive(PrimitiveType.Cube);
            turret.name = "Vehicle_Turret";
            turret.transform.SetParent(veh.transform, false);
            turret.transform.localPosition = new Vector3(0f, 2.05f, 0.25f);
            turret.transform.localScale = new Vector3(2.25f, 0.85f, 2.7f);
            turret.GetComponent<Renderer>().sharedMaterial = armorMat;

            GameObject cupola = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            cupola.name = "Turret_Cupola";
            cupola.transform.SetParent(veh.transform, false);
            cupola.transform.localPosition = new Vector3(-0.45f, 2.58f, -0.2f);
            cupola.transform.localScale = new Vector3(0.85f, 0.18f, 0.85f);
            cupola.GetComponent<Renderer>().sharedMaterial = steelMat;
            SafeDestroyCollider(cupola);

            // Long forward 90mm/105mm Tank Cannon Barrel (+Z toward player!)
            GameObject gun = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            gun.name = "Turret_Cannon_Barrel";
            gun.transform.SetParent(veh.transform, false);
            gun.transform.localPosition = new Vector3(0f, 2.08f, 3.15f);
            gun.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            gun.transform.localScale = new Vector3(0.24f, 1.95f, 0.24f);
            gun.GetComponent<Renderer>().sharedMaterial = steelMat;
            SafeDestroyCollider(gun);

            // High-visibility Enemy Red/White Recognition Panel on turret front & sides so it's unmistakable through 3x scope!
            GameObject frontBadge = GameObject.CreatePrimitive(PrimitiveType.Cube);
            frontBadge.name = "Enemy_ID_Panel";
            frontBadge.transform.SetParent(veh.transform, false);
            frontBadge.transform.localPosition = new Vector3(0f, 2.05f, 1.63f);
            frontBadge.transform.localScale = new Vector3(1.55f, 0.42f, 0.08f);
            frontBadge.GetComponent<Renderer>().sharedMaterial = redMat;
            SafeDestroyCollider(frontBadge);

            GameObject roofStripe = GameObject.CreatePrimitive(PrimitiveType.Cube);
            roofStripe.name = "Enemy_White_Stripe";
            roofStripe.transform.SetParent(veh.transform, false);
            roofStripe.transform.localPosition = new Vector3(0f, 2.49f, 0.55f);
            roofStripe.transform.localScale = new Vector3(1.9f, 0.06f, 0.55f);
            roofStripe.GetComponent<Renderer>().sharedMaterial = whiteMat;
            SafeDestroyCollider(roofStripe);

            return AttachDestructible(veh, StructureArmorClass.Vehicle, 180f, 30f, false, 12, new Color(0.25f, 0.33f, 0.20f));
        }

        /// <summary>
        /// Builds a recognizable Reinforced Concrete Command Bunker (pillbox body, overhanging roof slab,
        /// dark recessed firing slit, antenna mast, hazard stripe). When requiresDelay is true, ONLY DELAY fuze can destroy it!
        /// </summary>
        public static M101Destructible BuildRecognizableConcreteBunker(
            Transform parent, Vector3 localPos, float scale, bool requiresDelay,
            Material concreteMat, Material darkSlitMat, Material redMat, Material steelMat)
        {
            GameObject bnk = new GameObject(requiresDelay ? "Heavy_Command_Bunker_DELAY_ONLY" : "Enemy_Concrete_Bunker");
            bnk.transform.SetParent(parent, false);
            bnk.transform.localPosition = localPos;
            bnk.transform.localScale = Vector3.one * scale;

            GameObject body = GameObject.CreatePrimitive(PrimitiveType.Cube);
            body.name = "Bunker_MainBody";
            body.transform.SetParent(bnk.transform, false);
            body.transform.localPosition = new Vector3(0f, 1.65f, 0f);
            body.transform.localScale = new Vector3(6.6f, 3.3f, 4.8f);
            body.GetComponent<Renderer>().sharedMaterial = concreteMat;

            // Thick overhanging reinforced roof slab
            GameObject roof = GameObject.CreatePrimitive(PrimitiveType.Cube);
            roof.name = "Bunker_ReinforcedRoof";
            roof.transform.SetParent(bnk.transform, false);
            roof.transform.localPosition = new Vector3(0f, 3.55f, 0f);
            roof.transform.localScale = new Vector3(7.4f, 0.65f, 5.6f);
            roof.GetComponent<Renderer>().sharedMaterial = concreteMat;
            SafeDestroyCollider(roof);

            // Iconic wide dark horizontal firing embrasure slit on front face
            GameObject slit = GameObject.CreatePrimitive(PrimitiveType.Cube);
            slit.name = "Bunker_FiringSlit";
            slit.transform.SetParent(bnk.transform, false);
            slit.transform.localPosition = new Vector3(0f, 2.35f, 2.42f);
            slit.transform.localScale = new Vector3(4.6f, 0.55f, 0.14f);
            slit.GetComponent<Renderer>().sharedMaterial = darkSlitMat;
            SafeDestroyCollider(slit);

            // Command radio antenna mast on roof
            GameObject ant = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            ant.name = "Bunker_Antenna";
            ant.transform.SetParent(bnk.transform, false);
            ant.transform.localPosition = new Vector3(2.4f, 5.4f, -1.2f);
            ant.transform.localScale = new Vector3(0.08f, 1.6f, 0.08f);
            ant.GetComponent<Renderer>().sharedMaterial = steelMat;
            SafeDestroyCollider(ant);

            // Bold red target identification stripe across roof edge
            GameObject stripe = GameObject.CreatePrimitive(PrimitiveType.Cube);
            stripe.name = "Bunker_RoofBadge";
            stripe.transform.SetParent(bnk.transform, false);
            stripe.transform.localPosition = new Vector3(0f, 3.90f, 0f);
            stripe.transform.localScale = new Vector3(4.8f, 0.12f, 2.2f);
            stripe.GetComponent<Renderer>().sharedMaterial = redMat;
            SafeDestroyCollider(stripe);

            return AttachDestructible(bnk, StructureArmorClass.ConcreteBunker, 420f, 95f, requiresDelay, 14, new Color(0.50f, 0.50f, 0.47f));
        }

        private static M101Destructible AttachDestructible(GameObject go, StructureArmorClass cls, float hp, float armor, bool requiresDelay, int debris, Color col)
        {
            M101Destructible d = go.AddComponent<M101Destructible>();
            d.armorClass = cls;
            d.maxHealth = hp;
            d.armorThreshold = armor;
            d.requiresDelayFuze = requiresDelay;
            d.debrisPieceCount = debris;
            d.debrisColor = col;
            return d;
        }

        private static Material MakeMat(Shader sh, Color col, float metallic, float smoothness)
        {
            Material m = new Material(sh);
            m.SetColor("_BaseColor", col);
            m.color = col;
            m.SetFloat("_Metallic", metallic);
            m.SetFloat("_Smoothness", smoothness);
            return m;
        }

        private void EnsureGuiStyles()
        {
            if (_cardBgTex == null) _cardBgTex = MakeSolidTex(new Color(0.05f, 0.07f, 0.06f, 0.94f));
            if (_cardBorderTex == null) _cardBorderTex = MakeSolidTex(new Color(0.76f, 0.68f, 0.34f, 0.96f));
            if (_actionBoxTex == null) _actionBoxTex = MakeSolidTex(new Color(0.11f, 0.18f, 0.10f, 0.96f));
            if (_actionBorderTex == null) _actionBorderTex = MakeSolidTex(new Color(0.55f, 0.88f, 0.35f, 0.95f));
            if (_foBgTex == null) _foBgTex = MakeSolidTex(new Color(0.08f, 0.11f, 0.07f, 0.92f));
            if (_tabActiveTex == null) _tabActiveTex = MakeSolidTex(new Color(0.32f, 0.44f, 0.18f, 0.98f));
            if (_tabIdleTex == null) _tabIdleTex = MakeSolidTex(new Color(0.14f, 0.16f, 0.14f, 0.92f));
            if (_progBgTex == null) _progBgTex = MakeSolidTex(new Color(0.16f, 0.18f, 0.15f, 0.95f));
            if (_progFillTex == null) _progFillTex = MakeSolidTex(new Color(0.48f, 0.86f, 0.30f, 0.98f));
            if (_markerBgTex == null) _markerBgTex = MakeSolidTex(new Color(0.08f, 0.05f, 0.04f, 0.82f));

            if (_titleStyle == null)
            {
                _titleStyle = new GUIStyle(GUI.skin.label) { fontSize = 15, fontStyle = FontStyle.Bold, richText = true };
                _titleStyle.normal.textColor = new Color(0.96f, 0.89f, 0.56f);
            }
            if (_actionStyle == null)
            {
                _actionStyle = new GUIStyle(GUI.skin.label)
                {
                    fontSize = 16,
                    fontStyle = FontStyle.Bold,
                    wordWrap = true,
                    richText = true,
                    padding = new RectOffset(10, 10, 8, 8)
                };
                _actionStyle.normal.background = _actionBoxTex;
                _actionStyle.normal.textColor = Color.white;
            }
            if (_checklistStyle == null)
            {
                _checklistStyle = new GUIStyle(GUI.skin.label) { fontSize = 14, fontStyle = FontStyle.Bold, wordWrap = true, richText = true };
                _checklistStyle.normal.textColor = new Color(0.92f, 0.96f, 0.92f);
            }
            if (_tipStyle == null)
            {
                _tipStyle = new GUIStyle(GUI.skin.label) { fontSize = 12, wordWrap = true, richText = true };
                _tipStyle.normal.textColor = new Color(0.80f, 0.84f, 0.78f);
            }
            if (_radioStyle == null)
            {
                _radioStyle = new GUIStyle(GUI.skin.label) { fontSize = 13, alignment = TextAnchor.MiddleCenter, wordWrap = true, richText = true };
                _radioStyle.normal.textColor = Color.white;
            }
            if (_btnStyle == null)
            {
                _btnStyle = new GUIStyle(GUI.skin.button) { fontSize = 12, fontStyle = FontStyle.Bold };
                _btnStyle.normal.textColor = new Color(0.96f, 0.95f, 0.86f);
            }
            if (_tabBtnStyle == null)
            {
                _tabBtnStyle = new GUIStyle(GUI.skin.button) { fontSize = 12, fontStyle = FontStyle.Bold };
                _tabBtnStyle.normal.textColor = Color.white;
            }
            if (_markerStyle == null)
            {
                _markerStyle = new GUIStyle(GUI.skin.label)
                {
                    fontSize = 12,
                    fontStyle = FontStyle.Bold,
                    alignment = TextAnchor.MiddleCenter,
                    richText = true,
                    padding = new RectOffset(6, 6, 2, 2)
                };
                _markerStyle.normal.background = _markerBgTex;
                _markerStyle.normal.textColor = new Color(1.0f, 0.86f, 0.35f);
            }
        }

        private static Texture2D MakeSolidTex(Color c)
        {
            Texture2D t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            t.SetPixels(new[] { c, c, c, c });
            t.Apply();
            return t;
        }

        private void OnGUI()
        {
            EnsureGuiStyles();

            // 1. Floating World-Space Tactical Target Label (unscaled Screen coordinates — hidden in Course 6 Final Exam!)
            if (_hasActiveTarget && _activeMissionTargetRoot != null && !(isTutorialOpen && currentCourse == 5 && !_qualPassed))
            {
                DrawMissionTargetWorldMarker();
            }

            float uiScale = Mathf.Clamp(Screen.width / 1600f, 0.78f, 1.25f);
            Matrix4x4 prevMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(uiScale, uiScale, 1f));
            float virtualW = Screen.width / uiScale;
            float virtualH = Screen.height / uiScale;

            // 2. Always-On FO Spotter Radio Banner when tutorial is closed
            if (!isTutorialOpen && !string.IsNullOrEmpty(_lastFoRadioText) && Time.time - _lastFoRadioTime < 14f)
            {
                float foW = 680f;
                float foH = 44f;
                Rect fr = new Rect((virtualW - foW) * 0.5f, 56f, foW, foH);
                GUI.DrawTexture(new Rect(fr.x - 2f, fr.y - 2f, fr.width + 4f, fr.height + 4f), _cardBorderTex);
                GUI.DrawTexture(fr, _foBgTex);
                GUI.Label(fr, _lastFoRadioText, _radioStyle);
            }

            // 3. Clean, Ultra-Readable [F11] Tutorial Instructor Card
            if (isTutorialOpen && _ctrl != null)
            {
                DrawTutorialInstructorCard(virtualW, virtualH);
            }

            GUI.matrix = prevMatrix;
        }

        private void DrawMissionTargetWorldMarker()
        {
            Camera mc = (_cam != null && _cam.CachedCamera != null) ? _cam.CachedCamera : Camera.main;
            if (mc == null) return;

            Vector3 labelWorld = _activeTargetPos + Vector3.up * _activeTargetTagHeight;
            Vector3 sp = mc.WorldToScreenPoint(labelWorld);
            if (sp.z <= 2f) return;

            float gx = sp.x;
            float gy = Screen.height - sp.y;
            if (gx < 40f || gx > Screen.width - 40f || gy < 30f || gy > Screen.height - 60f) return;

            // Keep inside circular scope aperture when looking through M16A1D / M12A7
            if (_cam != null && (_cam.currentMode == M101OrbitCamera.CamMode.ElbowDirectSight || _cam.currentMode == M101OrbitCamera.CamMode.PanoramicSight))
            {
                float scopeR = Mathf.Min(Screen.width, Screen.height) * 0.42f;
                float dx = gx - Screen.width * 0.5f;
                float dy = gy - Screen.height * 0.5f;
                if (dx * dx + dy * dy > scopeR * scopeR) return;
            }

            bool destroyed = _primaryMissionTarget != null && _primaryMissionTarget.IsDestroyed;
            string txt = destroyed
                ? $"<color=#7CFC00>✓ [{_activeTargetTag} 파괴 완료]</color>"
                : $"<color=#FF6B6B>▼</color> <color=#FFD166>[{_activeTargetTag}]</color>";
            GUI.Label(new Rect(gx - 125f, gy - 24f, 250f, 24f), txt, _markerStyle);
        }

        private void DrawTutorialInstructorCard(float virtualW, float virtualH)
        {
            bool tallDoctrineCard = (currentCourse == 0 && currentStep == 0 && !_stepCompletedFlash);
            float cardW = tallDoctrineCard ? 670f : 610f;
            float cardH = tallDoctrineCard ? 365f : 262f;
            float x = Mathf.Clamp((virtualW - cardW) * 0.5f, 16f, Mathf.Max(16f, virtualW - cardW - 16f));
            float y = (_ctrl.hudMode == HudDisplayMode.CompactMini) ? 58f : 14f;
            if (_ctrl.hudMode == HudDisplayMode.Full && virtualW < 1560f)
            {
                y = virtualH - cardH - 70f;
            }

            Rect r = new Rect(x, y, cardW, cardH);
            GUI.DrawTexture(new Rect(r.x - 2f, r.y - 2f, r.width + 4f, r.height + 4f), _cardBorderTex);
            GUI.DrawTexture(r, _cardBgTex);

            GUILayout.BeginArea(new Rect(r.x + 12f, r.y + 8f, r.width - 24f, r.height - 16f));

            int stepCount = GetStepCountForCourse(currentCourse);

            // 1. Clean Header + Close Button
            GUILayout.BeginHorizontal();
            GUILayout.Label($"📻 포병 교범 [F11]  —  <color=#7CFC00>{CourseShortNames[currentCourse]}</color>  <color=#A8B5A2>({currentStep + 1} / {stepCount}단계)</color>", _titleStyle);
            if (GUILayout.Button("닫기 [F11]", _btnStyle, GUILayout.Width(76f), GUILayout.Height(22f)))
            {
                ToggleTutorial();
            }
            GUILayout.EndHorizontal();

            // 2. 6-Course Tabs
            GUILayout.BeginHorizontal();
            for (int i = 0; i < CourseShortNames.Length; i++)
            {
                _tabBtnStyle.normal.background = (i == currentCourse) ? _tabActiveTex : _tabIdleTex;
                if (GUILayout.Button(CourseShortNames[i], _tabBtnStyle, GUILayout.Height(23f)))
                {
                    StartCourse(i, 0);
                }
            }
            GUILayout.EndHorizontal();

            // 3. Visual Step Progress Bar
            Rect progRect = GUILayoutUtility.GetRect(cardW - 24f, 6f);
            GUI.DrawTexture(progRect, _progBgTex);
            float fillRatio = _qualPassed ? 1f : Mathf.Clamp01((float)(currentStep + (_stepCompletedFlash ? 1 : 0)) / Mathf.Max(1, stepCount));
            GUI.DrawTexture(new Rect(progRect.x, progRect.y, progRect.width * fillRatio, progRect.height), _progFillTex);

            GUILayout.Space(5f);

            // 4. Giant Highlighted Action Box ("👉 지금 할 일") + Crisp Visual Checklist + 1-Line Tip!
            GetCleanStepContent(out string bigAction, out string checklist, out string shortTip);

            if (_qualPassed && currentCourse == 5)
            {
                GUILayout.Label($"<color=#7CFC00>{_qualGradeText}</color>", _actionStyle);
                GUILayout.Label("무보조 간접 곡사(좌가·우감)와 M16A1D 순수 광학 직사를 모두 통과하셨습니다!", _checklistStyle);
            }
            else if (_stepCompletedFlash)
            {
                GUILayout.Label("<color=#7CFC00>✓ 완료! 다음 단계로 넘어갑니다...</color>", _actionStyle);
                GUILayout.Label(checklist, _checklistStyle);
            }
            else
            {
                GUILayout.Label($"<color=#FFD166>👉 지금 할 일:</color> {bigAction}", _actionStyle);
                GUILayout.Space(3f);
                GUILayout.Label(checklist, _checklistStyle);
                GUILayout.Label($"<color=#B7C4B1>💡 {shortTip}</color>", _tipStyle);
            }

            // Recent FO Radio or Concrete Bunker Armor Block Alert
            if (!string.IsNullOrEmpty(_lastFoRadioText) && Time.time - _lastFoRadioTime < 14f)
            {
                GUILayout.Label(_lastFoRadioText, _tipStyle);
            }

            GUILayout.FlexibleSpace();

            // 5. Bottom Control Row
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("◀ 이전", _btnStyle, GUILayout.Width(68f), GUILayout.Height(24f)))
            {
                if (currentStep > 0) StartCourse(currentCourse, currentStep - 1);
                else if (currentCourse > 0) StartCourse(currentCourse - 1, 0);
            }
            if (GUILayout.Button("건너뛰기 ▶", _btnStyle, GUILayout.Width(86f), GUILayout.Height(24f)))
            {
                AdvanceToNextStep();
            }
            if (_hasActiveTarget && GUILayout.Button("🎯 표적 재생성", _btnStyle, GUILayout.Width(104f), GUILayout.Height(24f)))
            {
                MissionTargetPreset preset = MissionTargetPreset.StandardCompound;
                if (currentCourse == 3 && currentStep == 1) preset = MissionTargetPreset.TrenchCoverVT;
                else if (currentCourse == 3 && currentStep == 2) preset = MissionTargetPreset.BunkerDelay;
                else if (currentCourse == 4 || (currentCourse == 5 && currentStep == 1)) preset = MissionTargetPreset.DirectArmorColumn;
                SpawnMissionTargetCompound(_activeTargetRangeM, _activeTargetAzDeg, preset, _activeTargetName, _activeTargetTag);
                PlaySquelch();
            }
            if (currentCourse == 5 && GUILayout.Button("🎲 새 무작위 문제", _btnStyle, GUILayout.Width(116f), GUILayout.Height(24f)))
            {
                StartCourse(5, 0);
            }
            GUILayout.FlexibleSpace();
            if (_hasActiveTarget) GUILayout.Label($"<color=#FFD166>표적: {_activeTargetTag}</color>", _tipStyle);
            GUILayout.EndHorizontal();

            GUILayout.EndArea();
        }

        private static string FormatCamKorean(M101OrbitCamera.CamMode m)
        {
            switch (m)
            {
                case M101OrbitCamera.CamMode.HeroOrbit: return "자유 시점";
                case M101OrbitCamera.CamMode.BreechLoader: return "폐쇄기 시점";
                case M101OrbitCamera.CamMode.PanoramicSight: return "방향포경(M12A7)";
                case M101OrbitCamera.CamMode.ElbowDirectSight: return "직사경(M16A1D)";
                case M101OrbitCamera.CamMode.ShellFollow: return "포탄 추적";
                default: return "기본";
            }
        }

        private static string FormatFuzeKorean(ArtilleryFuzeType f)
        {
            switch (f)
            {
                case ArtilleryFuzeType.PointDetonating_PD: return "순발(PD)";
                case ArtilleryFuzeType.Delay_005s: return "지연(DELAY)";
                case ArtilleryFuzeType.Proximity_VT: return "공중폭발(VT)";
                default: return "순발(PD)";
            }
        }

        private static string CheckMark(bool ok, string label)
        {
            return ok ? $"<color=#7CFC00>☑ {label}</color>" : $"<color=#FFD166>☐ {label}</color>";
        }

        private void GetCleanStepContent(out string bigAction, out string checklist, out string shortTip)
        {
            bigAction = "";
            checklist = "";
            shortTip = "";
            float defl = _ctrl.CurrentDeflectionMils;
            float pitchMils = _ctrl.CurrentPitchMils;
            string camName = _cam != null ? FormatCamKorean(_cam.currentMode) : "자유 시점";
            string fuzeName = FormatFuzeKorean(_ctrl.fuzeType);

            switch (currentCourse)
            {
                case 0: // 1. 방열
                    if (currentStep == 0)
                    {
                        bigAction = "<b>[T]</b>로 가신(포다리)을 V자로 전개하고, <b>[P]</b>로 좌후방 겨냥대 2개를 박으세요";
                        checklist = $"{CheckMark(_ctrl.trailFold01 < 0.08f, "가신 V자 전개 [T]")}    {CheckMark(_ctrl.aimingPosts01 > 0.92f, "좌후방 겨냥대 2개 설치 [P]")}";
                        shortTip =
                            "<b>[설치 위치·거리]</b> 방향포경 기준 <b>좌후방 202.5°(뒤에서 좌측 22.5°)</b> 일직선상에 <b>1:2 등간격</b>으로 2개 설치\n" +
                            "  · 실전 교범: <b>근거리 50m / 원거리 100m</b> (서로 50m 간격, 좁은 지형 시 25m/50m 등 1:2 비율)\n" +
                            "  · 본 시뮬레이터: 시인성을 위해 1:2 비율인 <b>근거리 18m / 원거리 36m</b> (서로 18m 간격) 배치\n" +
                            "<b>[2개를 1:2 거리로 띄워 박는 이유]</b>\n" +
                            "  1) 반동으로 포가 옆으로 밀렸을 때(변위) 1개만 있으면 회전과 구분 못하지만, 2개는 서로 벌어져 즉시 감지됩니다.\n" +
                            "  2) 1:2 거리면 벌어진 폭만큼 반대편으로 조준선을 옮기는 <b>등분 보정법</b>으로 원래 사격선과 정확히 평행 복구됩니다.\n" +
                            "  3) 좌후방에 박아야 포구 후폭풍·탄피·장전수·가신에 가려지지 않고 좌측 방향포경 시야가 항상 확보됩니다.";
                    }
                    else if (currentStep == 1)
                    {
                        bigAction = "<b>[C]</b> 키를 여러 번 눌러 <b>방향포경(M12A7)</b> 시점으로 들어가세요";
                        checklist = $"현재 시점: <color=#90E0EF>{camName}</color>  →  목표: <color=#7CFC00>방향포경(M12A7)</color> · 편각 {defl:0}밀";
                        shortTip = "좌후방 18m(근거리)·36m(원거리) 겨냥대 2개가 수직선 중앙에 하나로 겹쳐 보이면 포 변위 없이 기준 편각 '3200밀'에 정확히 정렬된 것입니다.";
                    }
                    else
                    {
                        bigAction = _course1ShiftedDeflection
                            ? "<b>[Q]</b> 키로 방향포경 편각을 다시 <b>3200밀</b> 영점에 맞추세요"
                            : "<b>[E]</b> 키로 방향포경 편각을 <b>3220밀 이상</b> 돌려보세요";
                        checklist = $"{CheckMark(_course1ShiftedDeflection, "3220밀 이상 회전 [E]")}    {CheckMark(_course1ShiftedDeflection && Mathf.Abs(defl - 3200f) <= 5f, "3200밀 복귀 [Q]")}   (현재 <b>{defl:0}밀</b>)";
                        shortTip = "방향포경 머리만 따로 돌아가는 슬립링 구조 덕분에 포를 안 보고도 정확한 각도를 맞춥니다.";
                    }
                    break;

                case 1: // 2. 장전·사각
                    if (currentStep == 0)
                    {
                        bigAction = "<b>[B]</b> 키를 눌러 포 뒤쪽 <b>폐쇄기</b>를 여세요";
                        checklist = $"{CheckMark(_ctrl.BreechOpen01 > 0.88f, $"폐쇄기 개방 ({_ctrl.BreechOpen01 * 100f:0}%)")}";
                        shortTip = "200m 정면에 기초 훈련 표적이 자동 생성되었습니다. 탄을 넣기 전 폐쇄기를 열어야 합니다.";
                    }
                    else if (currentStep == 1)
                    {
                        bigAction = "<b>[4]</b>(4호 장약) → <b>[U]</b>(순발 PD) → <b>[R]</b>(포탄 장전) 순서로 누르세요";
                        checklist = $"{CheckMark(_ctrl.chargeZone == 4, $"장약 4호 (현재 {_ctrl.chargeZone}호)")}   {CheckMark(_ctrl.fuzeType == ArtilleryFuzeType.PointDetonating_PD, $"순발 PD (현재 {fuzeName})")}   {CheckMark(_ctrl.IsLoaded, "약실 장전 [R]")}";
                        shortTip = "장약 호수가 높을수록 포탄이 더 빠르고 멀리 날아갑니다.";
                    }
                    else if (currentStep == 2)
                    {
                        float reqDeg = SolveElevationForCurrentCharge(200f, BallisticScaleMode.CompactRange, _ctrl.chargeZone);
                        float reqMil = reqDeg * (6400f / 360f);
                        string dirHint = _ctrl.CurrentPitch < reqDeg ? "▲ [W]로 올리세요" : "▼ [S]로 내리세요";
                        bigAction = $"<b>[W/S]</b>(Shift 고속)로 고각을 <b>{reqDeg:F1}° (사각 {reqMil:0}밀)</b>에 맞추세요";
                        checklist = $"현재 <b>{_ctrl.CurrentPitch:F1}° ({pitchMils:0}밀)</b>  →  목표 <b>{reqDeg:F1}° ({reqMil:0}밀)</b>   <color=#FFD166>{dirHint}</color>";
                        shortTip = "포병은 고각을 도(°) 대신 '사각(밀)'으로 부릅니다. 현재 장약(4호) 기준 200m 사각에 맞추세요.";
                    }
                    else if (currentStep == 3)
                    {
                        bigAction = "<b>[Space]</b> 키를 눌러 격발(발사)하세요!";
                        checklist = $"{CheckMark(_ctrl.IsLoaded, "장전 완료")}   →   <color=#7CFC00>지금 [Space] 발사!</color>";
                        shortTip = "격발끈을 당기면 포신이 뒤로 밀렸다 돌아오는 '주퇴복좌'와 함께 200m 표적으로 발사됩니다.";
                    }
                    else
                    {
                        bigAction = "<b>[R]</b> 키를 눌러 빈 탄피를 배출하고 차탄을 장전하세요";
                        checklist = $"{CheckMark(_ctrl.IsLoaded, "탄피 배출 & 차탄 장전 [R]")}";
                        shortTip = "실제 M101A1은 폐쇄기를 열면 빈 황동 약협이 튕겨 나가고 곧바로 다음 포탄을 밀어 넣습니다.";
                    }
                    break;

                case 2: // 3. 간접곡사
                    if (currentStep == 0)
                    {
                        FiringSolution s = GetCachedCourse3Solution(_ctrl.windVelocity);
                        float reqDeg = s.valid ? s.pitchDegrees : 16f;
                        bigAction = "우측 사표 목표 거리에 <b>3500</b> 입력 → <b>장약 & 고각 자동 조준</b> 클릭!";
                        checklist = $"{CheckMark(Mathf.Abs(_ctrl.FiringTableTargetRange - 3500f) <= 60f, $"사표 3500m (현재 {_ctrl.FiringTableTargetRange:0}m)")}   {CheckMark(Mathf.Abs(_ctrl.CurrentPitch - reqDeg) <= 1.2f, $"고각 {reqDeg:F1}° (현재 {_ctrl.CurrentPitch:F1}°)")}";
                        shortTip = "3,500m 좌측(편각 3245밀) 산 너머에 적 포진지가 자동 생성되었습니다. 먼저 거리(사각)를 맞춥니다.";
                    }
                    else if (currentStep == 1)
                    {
                        bigAction = "<b>[C]</b> 키를 눌러 <b>방향포경(M12A7)</b> 시점으로 들어가세요";
                        checklist = $"현재 시점: <color=#90E0EF>{camName}</color>  →  목표: <color=#7CFC00>방향포경(M12A7)</color>";
                        shortTip = "표적이 안 보이므로 좌후방 겨냥대를 보면서 좌우 각도(편각)를 맞춥니다.";
                    }
                    else if (currentStep == 2)
                    {
                        bigAction = "<b>[E]</b> 키로 방향포경 편각을 <b>3245밀 (좌가 +45)</b>에 맞추세요";
                        checklist = $"현재 편각 <b>{defl:0}밀</b>  →  목표 <b>3245 ± 6밀</b>   <color=#FFD166>({(defl < 3245f ? "[E] 증가" : "[Q] 감소")})</color>";
                        shortTip = "편각을 늘리면(좌가) 십자선이 겨냥대에서 오른쪽으로 벗어납니다. 다음 단계에서 포를 돌려 맞춥니다!";
                    }
                    else if (currentStep == 3)
                    {
                        float tgtYaw = -45f * (360f / 6400f);
                        bigAction = "<b>[A]</b> 키로 포를 왼쪽 돌려 <b>십자선을 겨냥대 정중앙에 다시 겹치세요!</b>";
                        checklist = $"현재 선회 <b>{_ctrl.CurrentYaw:F2}°</b>  →  목표 <b>{tgtYaw:F2}°</b> (겨냥대 정중앙 일치!)";
                        shortTip = "이것이 실제 포병의 '좌가(Left Add)'입니다. 겨냥대만 맞췄는데 포신은 정확히 좌측 45밀 돌아갑니다!";
                    }
                    else
                    {
                        bigAction = "<b>[V]</b>(포탄 추적 ON) 누른 뒤 <b>[Space]</b>로 발사해 3.5km 명중 확인!";
                        checklist = $"{CheckMark(_ctrl.IsLoaded, "장전 [R]")}   {CheckMark(_ctrl.autoFollowFiredShell, "포탄 자동추적 [V]")}   →   <color=#7CFC00>[Space] 격발!</color>";
                        shortTip = "발사 후 카메라가 포탄을 따라가며 한 번도 보지 못한 3.5km 적 포진지가 날아가는 장면을 보여줍니다.";
                    }
                    break;

                case 3: // 4. 협차·신관
                    if (currentStep == 0)
                    {
                        bigAction = _course4BracketShotFired
                            ? "아래 FO 무전대로 <b>편각(3165밀) · 거리(2400m)</b> 수정 후 <b>[R]→[Space]</b>!"
                            : "먼저 <b>[Space]</b>로 초탄을 쏴서 <b>전방관측병(FO) 수정 무전</b>을 받으세요!";
                        checklist = $"현재 편각 <b>{defl:0}밀</b> (정답 부근 3165)   |   사표 <b>{_ctrl.FiringTableTargetRange:0}m</b> (정답 2400m)";
                        shortTip = "초탄은 일부러 200m 짧고 좌측으로 빗나가게 세팅되어 있습니다. FO 무전을 보고 수정해 맞추는 것이 '협차'입니다.";
                    }
                    else if (currentStep == 1)
                    {
                        bigAction = "<b>[U]</b>로 신관을 <b>공중폭발(VT)</b>로 바꾸고 <b>[R]→[Space]</b>로 참호를 제압하세요!";
                        checklist = $"{CheckMark(_ctrl.fuzeType == ArtilleryFuzeType.Proximity_VT, $"신관 공중폭발(VT) [U] (현재 {fuzeName})")}   {CheckMark(_ctrl.IsLoaded, "장전 [R]")}";
                        shortTip = "높은 벽돌 담장 뒤 보급품은 지상폭발(PD)이 막히지만, VT 신관은 상공 12m에서 터져 위에서 파편을 쏟아붓습니다.";
                    }
                    else
                    {
                        bigAction = "<b>[U]</b>로 신관을 <b>지연(DELAY)</b>으로 바꾸고 <b>[R]→[Space]</b>로 벙커를 직격 파괴하세요!";
                        checklist = $"{CheckMark(_ctrl.fuzeType == ArtilleryFuzeType.Delay_005s, $"신관 지연(DELAY) [U] (현재 {fuzeName})")}   {CheckMark(_ctrl.IsLoaded, "장전 [R]")}";
                        shortTip = "철근 콘크리트 지휘벙커는 PD·VT로는 파괴되지 않으며, DELAY(0.05초 지연) 신관으로 관통 폭발시켜야 무너집니다!";
                    }
                    break;

                case 4: // 5. 광학직사 (실전 11km 고속 탄도 · 400m 평탄 직사!)
                    if (currentStep == 0)
                    {
                        bigAction = "<b>[O]</b> 키를 눌러 포방패 좌측 <b>조준창 셔터</b>를 여세요!";
                        checklist = $"{CheckMark(_ctrl.sightDoor01 > 0.85f, $"조준창 개방 ({_ctrl.sightDoor01 * 100f:0}%)")}";
                        shortTip = "실전 탄도 모드! 400m 전방 우측에 폭 4m 적 장갑차가 출현했습니다. 직사경 시야를 확보하세요.";
                    }
                    else if (currentStep == 1)
                    {
                        bigAction = "<b>[X]</b>(3배율 직사경 진입) + <b>[5]</b>(5호 장약 311m/s) 키를 누르세요!";
                        checklist = $"{CheckMark(_cam != null && _cam.currentMode == M101OrbitCamera.CamMode.ElbowDirectSight, $"직사경(M16A1D) [X] (현재 {camName})")}   {CheckMark(_ctrl.chargeZone == 5, $"5호 장약 [5] (현재 {_ctrl.chargeZone}호)")}";
                        shortTip = "실전 5호 장약(311m/s)은 400m에서 고각 +1.2° 수준의 평탄한 직사 탄도로 날아갑니다!";
                    }
                    else if (currentStep == 2)
                    {
                        float reqDeg = SolveElevationForCurrentCharge(400f, BallisticScaleMode.RealWorld11km, _ctrl.chargeZone);
                        bigAction = "<b>[W/S · A/D]</b>로 직사경의 <b>유리 각인 '4' (400m) 눈금선</b>을 적 장갑차 중앙에 맞추세요!";
                        checklist = $"선회 <b>{_ctrl.CurrentYaw:+0.0;-0.0;0.0}°</b> (표적 +3.0°)  |  고각 <b>{_ctrl.CurrentPitch:+0.0;-0.0;0.0}°</b> (목표 약 {reqDeg:+0.0}°)";
                        shortTip = "4m 장갑차 너비가 400m에서 정확히 10밀(각인선 '4'의 가로 폭)과 일치합니다! 그 선을 맞추고 바로 쏴도 됩니다.";
                    }
                    else
                    {
                        bigAction = "<b>[Space]</b> 키로 실전 고속 직사탄을 발사해 400m 적 장갑차를 격파하세요!";
                        checklist = $"{CheckMark(_ctrl.IsLoaded, "장전 [R]")}   →   <color=#7CFC00>[Space] 직사 발사!</color>";
                        shortTip = "311m/s 고속 포탄이 1.3초 만에 평탄하게 날아가 적 장갑차를 일격에 관통 파괴합니다!";
                    }
                    break;

                case 5: // 6. 최종검정
                    if (currentStep == 0)
                    {
                        int dMil = _qualIndirectDeflMils - 3200;
                        string lars = dMil >= 0 ? $"좌가 +{dMil}" : $"우감 {dMil}";
                        bigAction = $"[무보조 곡사] 거리 <b>{_qualIndirectRangeM:0}m</b> · 편각 <b>{_qualIndirectDeflMils}밀({lars})</b> 수동 조준·명중!";
                        checklist = $"현재 편각 <b>{defl:0}밀</b> · 고각 <b>{_ctrl.CurrentPitch:F1}° ({pitchMils:0}밀)</b> · 사격 {_qualTotalShots}발";
                        shortTip = "자동조준 잠금! 사표에서 추천 장약·필요 고각만 읽고 수동 [W/S] + 방향포경 [Q/E]·[A/D]로 직접 맞추세요.";
                    }
                    else
                    {
                        bigAction = $"[무보조 실전 직사] <b>{_qualDirectRangeM:0}m</b> 적 장갑차(방위 {_qualDirectAzDeg:+0.0;-0.0;0.0}°) 광학 눈금만으로 명중!";
                        checklist = $"실전 모드 · 장약 <b>{_ctrl.chargeZone}호</b> · 고각 <b>{_ctrl.CurrentPitch:F1}°</b> · 누적 사격 {_qualTotalShots}발";
                        shortTip = "실전 고속 탄도! [O]→[X] 3배율 직사경에서 유리 각인(×100m, 예: 4=400m, 6=600m)으로 직접 격파하세요!";
                    }
                    break;
            }
        }

        private void CreateRadioAudio()
        {
            _radioAudio = gameObject.AddComponent<AudioSource>();
            _radioAudio.spatialBlend = 0f;
            _radioAudio.volume = 0.28f;
            _radioAudio.playOnAwake = false;

            const int sr = 22050;
            int len1 = (int)(sr * 0.14f);
            float[] d1 = new float[len1];
            System.Random rng = new System.Random(105);
            for (int i = 0; i < len1; i++)
            {
                float t = (float)i / sr;
                float env = t < 0.09f ? Mathf.Exp(-t * 14f) * 0.45f : Mathf.Exp(-(t - 0.09f) * 40f) * 0.5f;
                float noise = (float)(rng.NextDouble() * 2.0 - 1.0);
                float beep = t >= 0.085f ? Mathf.Sin(2f * Mathf.PI * 1240f * t) : 0f;
                d1[i] = Mathf.Clamp((noise * 0.45f + beep * 0.65f) * env, -1f, 1f);
            }
            _squelchClip = AudioClip.Create("RadioSquelch", len1, 1, sr, false);
            _squelchClip.SetData(d1, 0);

            int len2 = (int)(sr * 0.24f);
            float[] d2 = new float[len2];
            for (int i = 0; i < len2; i++)
            {
                float t = (float)i / sr;
                float freq = t < 0.10f ? 660f : 990f;
                float env = Mathf.Exp(-t * 10f);
                d2[i] = Mathf.Sin(2f * Mathf.PI * freq * t) * env * 0.55f;
            }
            _completeClip = AudioClip.Create("TutorialComplete", len2, 1, sr, false);
            _completeClip.SetData(d2, 0);
        }

        private void PlaySquelch()
        {
            if (_radioAudio != null && _squelchClip != null) _radioAudio.PlayOneShot(_squelchClip, 0.42f);
        }

        private void PlayCompleteChime()
        {
            if (_radioAudio != null && _completeClip != null) _radioAudio.PlayOneShot(_completeClip, 0.55f);
        }

        private static bool WasKeyPressed_F11()
        {
#if ENABLE_INPUT_SYSTEM
            return Keyboard.current != null && Keyboard.current.f11Key.wasPressedThisFrame;
#else
            return Input.GetKeyDown(KeyCode.F11);
#endif
        }
    }
}
