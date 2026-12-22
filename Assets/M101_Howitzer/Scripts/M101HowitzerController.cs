using System.Collections;
using System.Collections.Generic;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace M101Howitzer
{
    public enum GunShieldMode
    {
        NewRivetedTM91325 = 0,
        OriginalVarcoIntact = 1,
        None_Shieldless = 2
    }

    public enum HudDisplayMode
    {
        Full = 0,        // 전체 조작 설명표 + 상세 HUD
        CompactMini = 1, // 좌상단 1줄 미니 제원바 (고각·사각·선회·편각·장약)
        Hidden = 2       // 좌측 HUD 완전 숨김 (스크린샷용 — [Tab] 사표 계산기는 독립 작동!)
    }

    public enum GearRatioMode
    {
        RealTM91325_10m_21m = 0,    // [안 B] 실차 교범 TM 9-1325: 고저 10밀(0.5625°)/회전 (640:1) · 선회 21밀(1.18125°)/회전 (304.76:1)
        Direct1to1Mesh_31m_21m = 1, // [안 A] 우측 고저 핸드휠–웜 1:1 직결 31밀(1.75°)/회전 (205.33:1) · 좌측 선회 21밀/회전 (304.76:1)
        LegacyFast = 2              // 이전 버전 고속 핸드휠 복원용
    }

    public enum ModelQualityMode
    {
        High_Detail = 0,      // 고사양 모드 (1단계: 화포 47.2K / 전체 53.2K — 원본급 실루엣·나사·바퀴 디테일)
        Low_Performance = 1   // 저사양 모드 (2단계 바퀴/볼트 개선판: 화포 35.4K / 전체 40.2K — 경량 최적화)
    }

    /// <summary>
    /// Full Interactive Controller for the U.S. M101A1 105mm Towed Howitzer (Hybrid AAA Asset).
    /// Supports Traverse (-23..+23 deg), Elevation (-5..+65 deg), M2A1 Variable Recoil,
    /// Right-Sliding Wedge Breech + Top Operating Lever + Firing Lever, Loading, Firing & Spent Casing Ejection,
    /// PLUS Live Inspector Customization (Gun Shield Mode, Apron, Sight, Gear, Trails, Wheels).
    /// </summary>
    public class M101HowitzerController : MonoBehaviour
    {
        [Header("Gun Shield & Part Options (Live Inspector / [G] Key)")]
        [Tooltip("포방패 스타일 선택: 새 정밀 리벳 강판(TM 9-1325) / 원본 VARCO 4K 무손상 / 포방패 제거")]
        public GunShieldMode shieldMode = GunShieldMode.NewRivetedTM91325;
        [Tooltip("TM 9-1325 포방패 하단 접이식 장갑판(Apron) 표시")]
        public bool showLowerShieldApron = true;
        [Tooltip("포방패 후면 지지대 브래킷 표시")]
        public bool showShieldMountBrackets = true;
        [Tooltip("좌측 파노라마 조준경 표시")]
        public bool showPanoramicSight = true;
        [Tooltip("우측 고저장치 (치차호·기어·핸드휠) 표시")]
        public bool showElevationGear = true;
        [Tooltip("좌측 선회장치 (핸드휠·보조휠) 표시")]
        public bool showTraverseGear = true;
        [Tooltip("V자 가신(Trail L/R + 힌지 핀) 표시")]
        public bool showSplitTrails = true;
        [Tooltip("좌/우 바퀴 표시")]
        public bool showWheels = true;

        [Header("Articulated Rig References (Auto-Wired by Name)")]
        public Transform traverseMount;
        public Transform elevationCradle;
        public Transform recoilAssembly;
        public Transform breechBlock;
        public Transform breechOperatingLever;
        public Transform firingLever;
        public Transform shellSocket;
        public Transform barrelMesh;

        [Header("Camera Helper Anchors")]
        public Transform breechAnchor;
        public Transform sightAnchor;
        public Transform panoramicSightHead;
        public Transform panoramicOpticPoint;
        public Transform elbowOpticPoint;
        public Transform sightDoorPivot;

        [Header("105mm Ammo Prefabs")]
        public GameObject completeAmmoPrefab;
        public GameObject projectilePrefab;
        public GameObject emptyCasingPrefab;

        [Header("Model Quality / LOD Tier ([F9] Key — 고사양 53K ↔ 저사양 40K)")]
        [Tooltip("화포·포탄 메시 품질 모드: High_Detail(고사양 53K) ↔ Low_Performance(저사양 40K, 바퀴/볼트 개선판)")]
        public ModelQualityMode modelQuality = ModelQualityMode.High_Detail;
        public GameObject highQualityHowitzerFbx;
        public GameObject lowQualityHowitzerFbx;
        public GameObject completeAmmoPrefabLow;
        public GameObject projectilePrefabLow;
        public GameObject emptyCasingPrefabLow;

        public GameObject ActiveCompleteAmmoPrefab =>
            (modelQuality == ModelQualityMode.Low_Performance && completeAmmoPrefabLow != null) ? completeAmmoPrefabLow : completeAmmoPrefab;
        public GameObject ActiveProjectilePrefab =>
            (modelQuality == ModelQualityMode.Low_Performance && projectilePrefabLow != null) ? projectilePrefabLow : projectilePrefab;
        public GameObject ActiveEmptyCasingPrefab =>
            (modelQuality == ModelQualityMode.Low_Performance && emptyCasingPrefabLow != null) ? emptyCasingPrefabLow : emptyCasingPrefab;
        private struct MeshSwapEntry
        {
            public Mesh mesh;
            public Material[] materials;
        }
        public int ActiveHowitzerTriangles { get; private set; }
        private Dictionary<string, MeshSwapEntry> _highMeshMap;
        private Dictionary<string, MeshSwapEntry> _lowMeshMap;

        [Header("HUD & Mechanical Interactions (Sight Port / Panoramic 360 / Trail Fold)")]
        [Tooltip("화면 좌상단 HUD 표시 모드: Full(전체) -> CompactMini(1줄 미니 제원바) -> Hidden(완전 숨김) ([F12] 키 순환, [Tab] 사표와 완전 분리!)")]
        public HudDisplayMode hudMode = HudDisplayMode.Full;
        [HideInInspector] public bool showHud = true;
        [Tooltip("포방패 좌측 직사 조준창 셔터 개폐 상태 ([O] 키로 전환)")]
        public bool isSightDoorOpen = false;
        [Range(0f, 1f)]
        public float sightDoor01 = 0f;
        [Tooltip("방향포경(M12A7) 상단 헤드 회전 속도 ([Q/E] 키로 360도 조준, 초기값 한국군 기준편각 3200밀 = 180도 후방 겨냥대 일치)")]
        public float sightAzimuthSpeed = 36f;
        [Tooltip("가신(포다리) 접기 비율: 0 = 방열(사격) 상태, 1 = 견인(이동) 접힘 상태 ([T] 키로 전환)")]
        [Range(0f, 1f)]
        public float trailFold01 = 1f;
        [Tooltip("가신 접기/펴기 애니메이션 속도")]
        public float trailFoldSpeed = 0.85f;
        [Tooltip("사격용(0) ↔ 견인 접힘(1) 목표 상태 (시작 시 견인 접힘 상태 -> [T]로 방열 전개!)")]
        public bool isTrailFolded = true;
        [Tooltip("좌후방 기준 겨냥대(1:2 비율: 근거리 18m / 원거리 36m, 실전 50m / 100m) 설치 여부 ([P] 키로 박기/철수 전환)")]
        public bool isAimingPostsPlanted = false;
        [Range(0f, 1f)]
        public float aimingPosts01 = 0f;

        [Header("Mechanical Limits & Realistic Human Crank Speeds (Authentic M101A1 TM 9-1325 Spec)")]
        [Tooltip("기어비 모드: 실차 교범(고저 10밀 / 선회 21밀) vs 1:1 직결 vs 이전 버전")]
        public GearRatioMode gearRatioMode = GearRatioMode.RealTM91325_10m_21m;

        public float minYaw = -23f;
        public float maxYaw = 23f;
        [Tooltip("선회 기본 속도 (WASD 기본 = 사람 한 손 ~1.8회전/초 ≈ 2.2°/s)")]
        public float yawSpeed = 8.0f;

        public float minPitch = -5f;
        public float maxPitch = 65f;
        [Tooltip("고저 기본 속도 (WASD 기본 = 사람 한 손 ~2회전/초 ≈ 1.1~1.6°/s)")]
        public float pitchSpeed = 7.5f;

        [Tooltip("기본 [WASD / Q·E] 정밀 조준 배율 (사람이 한 손으로 편안히 돌리는 속도 ~1.8~2.5바퀴/초)")]
        public float fineAimMultiplier = 0.24f;
        [Tooltip("[Shift] 누른 채 [WASD / Q·E] 고속 선회/고저 배율 (사람이 전력으로 돌리는 ~7.5~8°/s)")]
        public float fastAimMultiplier = 1.0f;

        [Header("M2A1 Variable Recoil & Real-World 105mm Ballistics")]
        [Tooltip("탄도 스케일 모드: CompactRange(축소 사격장 60~500m) ↔ RealWorld11km(실전 198~472 m/s, 최대 11.27km) ([M] 키 전환)")]
        public BallisticScaleMode ballisticMode = BallisticScaleMode.CompactRange;
        [Tooltip("추진 장약 호수 (1~7호 장약, [1]~[7] 숫자키로 즉시 선택)")]
        [Range(1, 7)]
        public int chargeZone = 4;
        [Tooltip("신관 종류: 순발(PD) / 지연(DELAY 0.05s) / 근접 공중폭발(VT 12m) ([U] 키 순환)")]
        public ArtilleryFuzeType fuzeType = ArtilleryFuzeType.PointDetonating_PD;
        [Tooltip("3D 횡풍 벡터 (m/s, 예: X=+5 우측 횡풍)")]
        public Vector3 windVelocity = Vector3.zero;
        [Tooltip("발사 시 자동으로 포탄 추적 카메라(ShellCam)로 전환 ([V] 키 전환)")]
        public bool autoFollowFiredShell = false;
        [Tooltip("사격 시 포탄 뒤에 따라붙는 노란 비행 꼬리 궤적(Trail) 표시 여부 (사표 계산기에서 ON/OFF)")]
        public bool showShellTrail = true;
        [Tooltip("우측 사표 계산기(Firing Table) 패널 표시 여부 ([Tab] 키 전환)")]
        public bool showFiringTable = true;

        public float recoilLowAngleMeters = 0.48f;
        public float recoilHighAngleMeters = 0.24f;
        public float muzzleVelocity = 66f; // Automatically synced from ballisticMode & chargeZone!
        public float breechSlideMeters = 0.18f;
        public float leverOpenDegrees = 110f;

        // Firing Table Calculator UI state
        private float _ftTargetRange = 200f;
        private string _ftRangeInputStr = "200";
        private bool _isTypingRangeInput;
        public bool IsTypingUI => _isTypingRangeInput;
        private bool _ftHighAngle = false;
        private float _autoAimTargetPitch = -999f;
        private float _cachedLiveRangeM;
        private float _cachedLiveFlightT;
        private float _lastSimPitch = -999f;
        private int _lastSimCharge = -1;
        private BallisticScaleMode _lastSimMode = (BallisticScaleMode)(-1);
        private Vector3 _lastSimWind = new Vector3(999f, 999f, 999f);
        // Cached Firing Table RK4 solution (eliminates ~120-240 full binary searches/sec inside OnGUI!)
        private FiringSolution _cachedFtSol;
        private float _cachedFtRange = -1f;
        private BallisticScaleMode _cachedFtMode = (BallisticScaleMode)(-1);
        private Vector3 _cachedFtWind = new Vector3(999f, 999f, 999f);
        private bool _cachedFtHighAngle;
        // Static shared runtime FX materials (eliminates new Material / Shader.Find leaks on every shot!)
        private static Material _sharedTrailMat;
        private static Material _sharedMuzzleBlastMat;
        private static Material _sharedRammerWoodMat;
        private static Material _sharedRammerBrassMat;
        private static Material _sharedRammerSteelMat;
        // Cached main camera reference (eliminates per-frame Camera.main FindGameObjectWithTag calls!)
        private Camera _cachedMainCam;
        private M101OrbitCamera _cachedOrbitCam;
        private GUIStyle _ftButtonStyle;
        private GUIStyle _ftTextFieldStyle;

        private M101OrbitCamera GetCachedOrbitCamera()
        {
            if (_cachedOrbitCam != null) return _cachedOrbitCam;
            _cachedOrbitCam = M101OrbitCamera.Instance;
            if (_cachedOrbitCam != null)
            {
                _cachedMainCam = _cachedOrbitCam.CachedCamera;
                return _cachedOrbitCam;
            }
            if (_cachedMainCam == null) _cachedMainCam = Camera.main;
            if (_cachedMainCam != null) _cachedOrbitCam = _cachedMainCam.GetComponent<M101OrbitCamera>();
            return _cachedOrbitCam;
        }

        private Camera GetCachedMainCamera()
        {
            if (_cachedMainCam != null) return _cachedMainCam;
            M101OrbitCamera orb = GetCachedOrbitCamera();
            if (orb != null && orb.CachedCamera != null) _cachedMainCam = orb.CachedCamera;
            else _cachedMainCam = Camera.main;
            return _cachedMainCam;
        }

        // Live runtime state
        public float CurrentYaw { get; private set; }
        public float CurrentPitch { get; private set; } = 12f;
        // Real-world ROK Army M101A1/KM101A1 doctrinal lay:
        // Aiming posts planted at Left-Rear 22.5 deg (202.5 deg clockwise from muzzle = clear of crew, breech & trails),
        // with M12A7 panoramic sight slip-ring zeroed to Common Deflection 3200 mils!
        public const float AimingPostAzimuthDeg = 202.5f;
        public float CurrentSightAzimuth { get; private set; } = AimingPostAzimuthDeg;
        public float CurrentDeflectionMils => Mathf.Repeat(3200f + Mathf.DeltaAngle(AimingPostAzimuthDeg, CurrentSightAzimuth) * (6400f / 360f), 6400f);
        public float CurrentPitchMils => CurrentPitch * (6400f / 360f);
        public float FiringTableTargetRange => _ftTargetRange;
        public int TotalShotsFired { get; private set; }
        public int TotalReloadsCompleted { get; private set; }
        [HideInInspector] public bool tutorialLocksAutoAim = false;
        public Transform MuzzlePoint => _muzzlePoint;
        public float BreechOpen01 { get; private set; }
        public bool IsBreechTargetOpen { get; private set; }
        public bool IsLoaded { get; private set; } = true;
        public bool HasSpentCasing { get; private set; }
        public bool IsRecoiling { get; private set; }
        public bool IsUnloading { get; private set; }
        public const float UnloadMinPitchDeg = 0f;
        public const float UnloadMaxPitchDeg = 5f;
        public bool IsPitchValidForUnload => CurrentPitch >= UnloadMinPitchDeg - 0.05f && CurrentPitch <= UnloadMaxPitchDeg + 0.05f;
        private string _unloadAlertMsg = "";
        private float _unloadAlertUntil = -1f;
        private GUIStyle _alertBannerStyle;

        // Initial local poses & FBX-axis-safe local directions
        private Quaternion _trInitRot, _crInitRot, _lvInitRot, _flInitRot;
        private Quaternion _panHeadInitRot, _sightDoorInitRot;
        private Vector3 _panHeadLocalUp = Vector3.up;
        private Vector3 _sightDoorLocalAxis = Vector3.forward;
        private Transform _shieldSightDoorMesh;
        private Vector3 _rcInitPos, _blkInitPos;
        private Vector3 _yawLocalAxis = Vector3.up;
        private Vector3 _pitchLocalAxis = Vector3.right;
        private Vector3 _recoilLocalDir = Vector3.back;
        private Vector3 _breechSlideLocalDir = Vector3.right;
        private Vector3 _leverLocalAxis = Vector3.up;
        private Vector3 _firingLeverLocalAxis = Vector3.right;

        private float _recoilOffset;
        private float _firingLeverPull01;
        private GameObject _chamberedShellVisual;
        private Transform _muzzlePoint;
        private AudioSource _audioSource;
        private AudioClip _boomClip;
        private AudioClip _clankClip;
        private bool _autoReloadBusy;
        private bool _firingSequenceBusy;
        private bool _hasBreechResidualSmoke;

        // Cached part references for live Inspector customization & full mechanical kinematics
        private Transform _shieldNewRiveted;
        private Transform _shieldLowerApron;
        private Transform _shieldOriginalVarco;
        private Transform _shieldBrackets;
        private Transform _elevGearVarco;
        private Transform _elevGearPedestal;
        private Transform _elevToothedArc;
        private Transform _elevDriveAsm;
        private Transform _elevHandwheel;
        private Transform _elevWormShaft;
        private Transform _elevSpurGear;
        private Transform _travGearAsm;
        private Transform _travHandwheel;
        private Transform _travWormShaft;
        private Transform _travHorizArc;
        private Quaternion _ehwInitRot, _wormInitRot, _spurInitRot;
        private Quaternion _thwInitRot, _twInitRot;
        private Vector3 _ehwLocalAxis = Vector3.right;
        private Vector3 _spurLocalAxis = Vector3.right;
        private Vector3 _thwLocalAxis = Vector3.back;
        private Vector3 _twLocalAxis = Vector3.back;

        // Articulated Split Trail Folding state
        private Transform _trailL;
        private Transform _trailR;
        private Transform _trailPins;
        private Quaternion _trailLInitRot, _trailRInitRot;
        private Vector3 _trailLLocalUp = Vector3.up, _trailRLocalUp = Vector3.up;
        private float _trailLFoldSign = 1f, _trailRFoldSign = -1f;

        // Articulated Telescoping Front Equilibrator Springs (FL / FR) & Rear Recoil Spring
        private readonly Transform[] _eqBase = new Transform[2];
        private readonly Transform[] _eqTarget = new Transform[2];
        private readonly Transform[] _eqCoil = new Transform[2];
        private readonly float[] _eqRestDist = new float[2];
        private readonly Vector3[] _eqBaseInitDirInTr = new Vector3[2];
        private readonly Quaternion[] _eqBaseInitRotInTr = new Quaternion[2];
        private readonly Vector3[] _eqTgtInitDirInCr = new Vector3[2];
        private readonly Quaternion[] _eqTgtInitRotInCr = new Quaternion[2];
        private readonly Vector3[] _eqCoilInitScale = new Vector3[2];
        private readonly int[] _eqCoilAxisIdx = new int[2];

        private Transform _rearSpringCoil;
        private Transform _rearSpringPusher;
        private Vector3 _rearPusherInitPos;
        private Vector3 _rearSlideLocalDir = Vector3.back;
        private Vector3 _rearCoilInitScale = Vector3.one;
        private int _rearCoilAxisIdx = 1;
        private bool _axesCached;

        private Transform _wheelL;
        private Transform _wheelR;
        private Transform _aimingPostNear;
        private Transform _aimingPostFar;
        private Vector3 _aimingPostNearBasePos;
        private Vector3 _aimingPostFarBasePos;

        private void Awake()
        {
            AutoBindHierarchy();
            ApplyVisualOptions();
            ApplyModelQuality();
            CacheInitialAxes();
            CreateMuzzlePointAndAnchors();
            CreateSynthesizedAudio();
            SpawnChamberVisual(ActiveCompleteAmmoPrefab);
            ApplyJointTransforms();
            if (GetComponent<M101TutorialManager>() == null)
            {
                gameObject.AddComponent<M101TutorialManager>();
            }
        }

        public void SetFiringTableTarget(float rangeM, bool highAngle = false)
        {
            float minR = ballisticMode == BallisticScaleMode.RealWorld11km ? 200f : 50f;
            float maxR = ballisticMode == BallisticScaleMode.RealWorld11km ? 11100f : 900f;
            _ftTargetRange = Mathf.Clamp(rangeM, minR, maxR);
            _ftRangeInputStr = Mathf.RoundToInt(_ftTargetRange).ToString();
            _ftHighAngle = highAngle;
        }

        public void SetGunLayAngles(float yawDeg, float pitchDeg, float sightAzimuthDeg)
        {
            CurrentYaw = Mathf.Clamp(yawDeg, minYaw, maxYaw);
            CurrentPitch = Mathf.Clamp(pitchDeg, minPitch, maxPitch);
            CurrentSightAzimuth = Mathf.Repeat(sightAzimuthDeg, 360f);
            _autoAimTargetPitch = -999f;
        }

        public void UnloadChamberForDrill()
        {
            if (_chamberedShellVisual != null)
            {
                Destroy(_chamberedShellVisual);
                _chamberedShellVisual = null;
            }
            IsLoaded = false;
            HasSpentCasing = false;
            IsBreechTargetOpen = false;
        }

        private void OnValidate()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.delayCall += () =>
            {
                if (this == null || gameObject == null) return;
                AutoBindHierarchy();
                ApplyVisualOptions();
                ApplyModelQuality();
            };
#else
            AutoBindHierarchy();
            ApplyVisualOptions();
            ApplyModelQuality();
#endif
        }

        [ContextMenu("Model Quality: Toggle High (53K) / Low (40K)")]
        public void ToggleModelQuality()
        {
            modelQuality = modelQuality == ModelQualityMode.High_Detail
                ? ModelQualityMode.Low_Performance
                : ModelQualityMode.High_Detail;
            ApplyModelQuality();
        }

        private static Dictionary<string, MeshSwapEntry> BuildMeshMapFromPrefab(GameObject fbxPrefab)
        {
            var map = new Dictionary<string, MeshSwapEntry>();
            if (fbxPrefab == null) return map;
            MeshFilter[] mfs = fbxPrefab.GetComponentsInChildren<MeshFilter>(true);
            for (int i = 0; i < mfs.Length; i++)
            {
                MeshFilter mf = mfs[i];
                if (mf != null && mf.sharedMesh != null && !map.ContainsKey(mf.gameObject.name))
                {
                    MeshRenderer mr = mf.GetComponent<MeshRenderer>();
                    map[mf.gameObject.name] = new MeshSwapEntry
                    {
                        mesh = mf.sharedMesh,
                        materials = mr != null ? mr.sharedMaterials : null
                    };
                }
            }
            return map;
        }

        private static int CountMeshTriangles(Mesh m)
        {
            if (m == null) return 0;
            int tris = 0;
            int sc = m.subMeshCount;
            for (int i = 0; i < sc; i++)
            {
                tris += (int)(m.GetIndexCount(i) / 3);
            }
            return tris;
        }

        private static MeshSwapEntry GetFirstMeshEntryFromPrefab(GameObject prefab)
        {
            if (prefab == null) return default;
            MeshFilter mf = prefab.GetComponentInChildren<MeshFilter>(true);
            if (mf == null || mf.sharedMesh == null) return default;
            MeshRenderer mr = mf.GetComponent<MeshRenderer>();
            return new MeshSwapEntry
            {
                mesh = mf.sharedMesh,
                materials = mr != null ? mr.sharedMaterials : null
            };
        }

        private static void ApplyMeshEntry(GameObject targetRoot, MeshSwapEntry entry)
        {
            if (targetRoot == null || entry.mesh == null) return;
            MeshFilter mf = targetRoot.GetComponentInChildren<MeshFilter>(true);
            if (mf == null) return;
            mf.sharedMesh = entry.mesh;
            if (entry.materials != null && entry.materials.Length > 0)
            {
                MeshRenderer mr = mf.GetComponent<MeshRenderer>();
                if (mr != null) mr.sharedMaterials = entry.materials;
            }
        }

        public void ApplyModelQuality()
        {
            if (_highMeshMap == null)
            {
                _highMeshMap = BuildMeshMapFromPrefab(highQualityHowitzerFbx);
                // Fallback: capture current scene instance meshes + materials as High if highQualityHowitzerFbx was not assigned
                if (_highMeshMap.Count == 0)
                {
                    MeshFilter[] curMfs = GetComponentsInChildren<MeshFilter>(true);
                    for (int i = 0; i < curMfs.Length; i++)
                    {
                        MeshFilter mf = curMfs[i];
                        if (mf != null && mf.sharedMesh != null && (_chamberedShellVisual == null || !mf.transform.IsChildOf(_chamberedShellVisual.transform)))
                        {
                            if (!_highMeshMap.ContainsKey(mf.gameObject.name))
                            {
                                MeshRenderer mr = mf.GetComponent<MeshRenderer>();
                                _highMeshMap[mf.gameObject.name] = new MeshSwapEntry
                                {
                                    mesh = mf.sharedMesh,
                                    materials = mr != null ? mr.sharedMaterials : null
                                };
                            }
                        }
                    }
                }
            }
            if (_lowMeshMap == null && lowQualityHowitzerFbx != null)
            {
                _lowMeshMap = BuildMeshMapFromPrefab(lowQualityHowitzerFbx);
            }

            Dictionary<string, MeshSwapEntry> targetMap = (modelQuality == ModelQualityMode.Low_Performance && _lowMeshMap != null && _lowMeshMap.Count > 0)
                ? _lowMeshMap
                : _highMeshMap;

            int totalTris = 0;
            MeshFilter[] allMfs = GetComponentsInChildren<MeshFilter>(true);
            for (int i = 0; i < allMfs.Length; i++)
            {
                MeshFilter mf = allMfs[i];
                if (mf == null) continue;
                if (_chamberedShellVisual != null && mf.transform.IsChildOf(_chamberedShellVisual.transform))
                    continue;

                if (targetMap != null && targetMap.TryGetValue(mf.gameObject.name, out MeshSwapEntry swap) && swap.mesh != null)
                {
                    mf.sharedMesh = swap.mesh;
                    if (swap.materials != null && swap.materials.Length > 0)
                    {
                        MeshRenderer mr = mf.GetComponent<MeshRenderer>();
                        if (mr != null) mr.sharedMaterials = swap.materials;
                    }
                }
                if (mf.gameObject.activeInHierarchy)
                {
                    totalTris += CountMeshTriangles(mf.sharedMesh);
                }
            }
            ActiveHowitzerTriangles = totalTris;

            // Swap active chambered shell visual (both mesh AND submesh material slots) in-place
            if (_chamberedShellVisual != null)
            {
                MeshSwapEntry ammoEntry = GetFirstMeshEntryFromPrefab(IsLoaded ? ActiveCompleteAmmoPrefab : ActiveEmptyCasingPrefab);
                ApplyMeshEntry(_chamberedShellVisual, ammoEntry);
            }

            // Swap ground display ammo props on firing pad if present
            GameObject rangeGo = GameObject.Find("Artillery_Firing_Range");
            if (rangeGo != null)
            {
                MeshSwapEntry liveEntry = GetFirstMeshEntryFromPrefab(ActiveCompleteAmmoPrefab);
                MeshSwapEntry spentEntry = GetFirstMeshEntryFromPrefab(ActiveEmptyCasingPrefab);
                if (liveEntry.mesh != null)
                {
                    foreach (string n in new[] { "Ammo_Live_Display_1", "Ammo_Live_Display_2" })
                    {
                        Transform t = FindDeepChild(rangeGo.transform, n);
                        if (t != null) ApplyMeshEntry(t.gameObject, liveEntry);
                    }
                }
                if (spentEntry.mesh != null)
                {
                    Transform t = FindDeepChild(rangeGo.transform, "Ammo_Spent_Display_1");
                    if (t != null) ApplyMeshEntry(t.gameObject, spentEntry);
                }
            }

            // Immediately refresh HUD text on quality switch
            _lastFullHudRefresh = -999f;
            _lastMiniHudRefresh = -999f;
        }

        [ContextMenu("Shield: 1. New Riveted TM 9-1325")]
        public void SetShieldNewRiveted() { shieldMode = GunShieldMode.NewRivetedTM91325; ApplyVisualOptions(); }

        [ContextMenu("Shield: 2. Original VARCO 4K (Intact)")]
        public void SetShieldOriginalVarco() { shieldMode = GunShieldMode.OriginalVarcoIntact; ApplyVisualOptions(); }

        [ContextMenu("Shield: 3. Remove (Shieldless)")]
        public void SetShieldNone() { shieldMode = GunShieldMode.None_Shieldless; ApplyVisualOptions(); }

        [ContextMenu("Apply All Visual Options")]
        public void ApplyVisualOptions()
        {
            AutoBindHierarchy();

            bool useNew = shieldMode == GunShieldMode.NewRivetedTM91325;
            bool useOrig = shieldMode == GunShieldMode.OriginalVarcoIntact;
            bool hasShield = useNew || useOrig;

            SetObjActive(_shieldNewRiveted, useNew);
            SetObjActive(_shieldSightDoorMesh, useNew);
            SetObjActive(_shieldLowerApron, useNew && showLowerShieldApron);
            SetObjActive(_shieldOriginalVarco, useOrig);
            SetObjActive(_shieldBrackets, hasShield && showShieldMountBrackets);

            SetObjActive(sightAnchor, showPanoramicSight);
            SetObjActive(panoramicSightHead, showPanoramicSight);
            SetObjActive(_elevGearVarco, showElevationGear);
            SetObjActive(_elevGearPedestal, showElevationGear);
            SetObjActive(_elevToothedArc, showElevationGear);
            SetObjActive(_elevDriveAsm, showElevationGear);
            SetObjActive(_elevHandwheel, showElevationGear);
            SetObjActive(_elevWormShaft, showElevationGear);
            SetObjActive(_elevSpurGear, showElevationGear);
            SetObjActive(_travGearAsm, showTraverseGear);
            SetObjActive(_travHandwheel, showTraverseGear);
            SetObjActive(_travWormShaft, showTraverseGear);
            SetObjActive(_travHorizArc, showTraverseGear);
            SetObjActive(_trailL, showSplitTrails);
            SetObjActive(_trailR, showSplitTrails);
            SetObjActive(_trailPins, showSplitTrails);
            SetObjActive(_wheelL, showWheels);
            SetObjActive(_wheelR, showWheels);

            if (Application.isPlaying && _axesCached)
            {
                ApplyJointTransforms();
            }
        }

        private static void SetObjActive(Transform t, bool active)
        {
            if (t != null && t.gameObject.activeSelf != active)
                t.gameObject.SetActive(active);
        }

        private void AutoBindHierarchy()
        {
            if (traverseMount == null) traverseMount = FindDeepChild(transform, "Traverse_Mount");
            if (elevationCradle == null) elevationCradle = FindDeepChild(transform, "Elevation_Cradle");
            if (recoilAssembly == null) recoilAssembly = FindDeepChild(transform, "Recoil_Assembly");
            if (breechBlock == null) breechBlock = FindDeepChild(transform, "Breech_Block");
            if (breechOperatingLever == null) breechOperatingLever = FindDeepChild(transform, "Breech_OperatingLever");
            if (firingLever == null) firingLever = FindDeepChild(transform, "Firing_Lever");
            if (shellSocket == null) shellSocket = FindDeepChild(transform, "Shell_Socket");
            if (barrelMesh == null) barrelMesh = FindDeepChild(transform, "Recoil_Barrel_Sleigh");
            if (sightAnchor == null) sightAnchor = FindDeepChild(transform, "Panoramic_Sight");
            if (panoramicSightHead == null) panoramicSightHead = FindDeepChild(transform, "Panoramic_Sight_Head");
            if (panoramicOpticPoint == null) panoramicOpticPoint = FindDeepChild(transform, "Panoramic_Optic_Point");
            if (elbowOpticPoint == null) elbowOpticPoint = FindDeepChild(transform, "Elbow_Optic_Point");
            if (sightDoorPivot == null) sightDoorPivot = FindDeepChild(transform, "Sight_Door_Pivot");
            if (_shieldSightDoorMesh == null) _shieldSightDoorMesh = FindDeepChild(transform, "Gun_Shield_SightDoor");

            if (_shieldNewRiveted == null) _shieldNewRiveted = FindDeepChild(transform, "Gun_Shield");
            if (_shieldLowerApron == null) _shieldLowerApron = FindDeepChild(transform, "Gun_Shield_LowerApron");
            if (_shieldOriginalVarco == null) _shieldOriginalVarco = FindDeepChild(transform, "Gun_Shield_Original_VARCO");
            if (_shieldBrackets == null) _shieldBrackets = FindDeepChild(transform, "Gun_Shield_MountBrackets");
            if (_elevGearVarco == null) _elevGearVarco = FindDeepChild(transform, "Elevation_Gear_VARCO");
            if (_elevGearPedestal == null) _elevGearPedestal = FindDeepChild(transform, "Elevation_Gear_Pedestal");
            if (_elevToothedArc == null) _elevToothedArc = FindDeepChild(transform, "Elevation_Toothed_Arc");
            if (_elevDriveAsm == null) _elevDriveAsm = FindDeepChild(transform, "Elevation_Drive_Assembly");
            if (_elevHandwheel == null) _elevHandwheel = FindDeepChild(transform, "Elevation_Handwheel");
            if (_elevWormShaft == null) _elevWormShaft = FindDeepChild(transform, "Elevation_Worm_Shaft");
            if (_elevSpurGear == null) _elevSpurGear = FindDeepChild(transform, "Elevation_Spur_Gear");
            if (_travGearAsm == null) _travGearAsm = FindDeepChild(transform, "Traverse_Handwheel_Assembly");
            if (_travHandwheel == null) _travHandwheel = FindDeepChild(transform, "Traverse_Handwheel");
            if (_travWormShaft == null) _travWormShaft = FindDeepChild(transform, "Traverse_Worm_Shaft");
            if (_travHorizArc == null) _travHorizArc = FindDeepChild(transform, "Traverse_Horizontal_Arc");
            if (_trailL == null) _trailL = FindDeepChild(transform, "Trail_L");
            if (_trailR == null) _trailR = FindDeepChild(transform, "Trail_R");
            if (_trailPins == null) _trailPins = FindDeepChild(transform, "Trail_Clevis_HingePins");
            if (_wheelL == null) _wheelL = FindDeepChild(transform, "Wheel_L");
            if (_wheelR == null) _wheelR = FindDeepChild(transform, "Wheel_R");

            string[] eqTags = { "FL", "FR" };
            for (int i = 0; i < 2; i++)
            {
                if (_eqBase[i] == null) _eqBase[i] = FindDeepChild(transform, "Equilibrator_Base_" + eqTags[i]);
                if (_eqTarget[i] == null) _eqTarget[i] = FindDeepChild(transform, "Equilibrator_Target_" + eqTags[i]);
                if (_eqCoil[i] == null) _eqCoil[i] = FindDeepChild(transform, "Equilibrator_Coil_" + eqTags[i]);
            }
            if (_rearSpringCoil == null) _rearSpringCoil = FindDeepChild(transform, "Rear_Spring_Coil");
            if (_rearSpringPusher == null) _rearSpringPusher = FindDeepChild(transform, "Rear_Spring_Pusher");

            BindAimingPosts();
            trailFold01 = isTrailFolded ? 1f : 0f;
            aimingPosts01 = isAimingPostsPlanted ? 1f : 0f;
            UpdateAimingPostsVisual();
        }

        private void BindAimingPosts()
        {
            if (_aimingPostNear != null && _aimingPostFar != null) return;

            // Traverse scene hierarchy (finds BOTH active and inactive GameObjects — unlike GameObject.Find!)
            Transform rangeRoot = null;
            GameObject rangeGo = GameObject.Find("Artillery_Firing_Range");
            if (rangeGo != null) rangeRoot = rangeGo.transform;

            if (_aimingPostNear == null)
            {
                Transform t = rangeRoot != null ? FindDeepChild(rangeRoot, "AimingPost_Near_18m") : null;
                if (t == null) t = FindInLoadedScene("AimingPost_Near_18m");
                if (t != null)
                {
                    _aimingPostNear = t;
                    _aimingPostNearBasePos = new Vector3(t.position.x, 0f, t.position.z);
                }
            }
            if (_aimingPostFar == null)
            {
                Transform t = rangeRoot != null ? FindDeepChild(rangeRoot, "AimingPost_Far_36m") : null;
                if (t == null) t = FindInLoadedScene("AimingPost_Far_36m");
                if (t != null)
                {
                    _aimingPostFar = t;
                    _aimingPostFarBasePos = new Vector3(t.position.x, 0f, t.position.z);
                }
            }
        }

        private static Transform FindInLoadedScene(string targetName)
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            if (!scene.IsValid()) return null;
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (root.name == targetName) return root.transform;
                Transform found = FindDeepChild(root.transform, targetName);
                if (found != null) return found;
            }
            return null;
        }

        public void SetEmplacementState(bool trailFolded, bool aimingPostsPlanted)
        {
            isTrailFolded = trailFolded;
            trailFold01 = trailFolded ? 1f : 0f;
            isAimingPostsPlanted = aimingPostsPlanted;
            aimingPosts01 = aimingPostsPlanted ? 1f : 0f;
            UpdateAimingPostsVisual();
            ApplyJointTransforms();
        }

        private void CacheInitialAxes()
        {
            Vector3 gunUp = transform.up;
            Vector3 gunRight = transform.right;
            Vector3 gunForward = transform.forward;

            if (traverseMount != null)
            {
                _trInitRot = traverseMount.localRotation;
                _yawLocalAxis = traverseMount.InverseTransformDirection(gunUp).normalized;
            }
            if (panoramicSightHead != null)
            {
                _panHeadInitRot = panoramicSightHead.localRotation;
                _panHeadLocalUp = panoramicSightHead.InverseTransformDirection(gunUp).normalized;
            }
            if (sightDoorPivot != null)
            {
                _sightDoorInitRot = sightDoorPivot.localRotation;
                // Sight_Door_Pivot local Z in Blender (hinge pin axis along sloped shield) maps to local Z in Unity FBX!
                _sightDoorLocalAxis = Vector3.forward;
            }
            if (elevationCradle != null)
            {
                _crInitRot = elevationCradle.localRotation;
                _pitchLocalAxis = elevationCradle.InverseTransformDirection(gunRight).normalized;
            }
            if (recoilAssembly != null)
            {
                _rcInitPos = recoilAssembly.localPosition;
                _recoilLocalDir = recoilAssembly.parent != null
                    ? recoilAssembly.parent.InverseTransformDirection(-gunForward).normalized
                    : Vector3.back;
            }
            if (breechBlock != null)
            {
                _blkInitPos = breechBlock.localPosition;
                _breechSlideLocalDir = breechBlock.parent != null
                    ? breechBlock.parent.InverseTransformDirection(gunRight).normalized
                    : Vector3.right;
            }
            if (breechOperatingLever != null)
            {
                _lvInitRot = breechOperatingLever.localRotation;
                _leverLocalAxis = breechOperatingLever.InverseTransformDirection(gunUp).normalized;
            }
            if (firingLever != null)
            {
                _flInitRot = firingLever.localRotation;
                _firingLeverLocalAxis = firingLever.InverseTransformDirection(gunRight).normalized;
            }
            if (_elevHandwheel != null)
            {
                _ehwInitRot = _elevHandwheel.localRotation;
                _ehwLocalAxis = _elevHandwheel.InverseTransformDirection(gunRight).normalized;
            }
            if (_elevWormShaft != null) _wormInitRot = _elevWormShaft.localRotation;
            if (_elevSpurGear != null)
            {
                _spurInitRot = _elevSpurGear.localRotation;
                _spurLocalAxis = _elevSpurGear.InverseTransformDirection(gunRight).normalized;
            }
            if (_travHandwheel != null)
            {
                _thwInitRot = _travHandwheel.localRotation;
                _thwLocalAxis = _travHandwheel.InverseTransformDirection(-gunForward).normalized;
            }
            if (_travWormShaft != null)
            {
                _twInitRot = _travWormShaft.localRotation;
                _twLocalAxis = _travWormShaft.InverseTransformDirection(-gunForward).normalized;
            }

            // Cache Split Trail folding axes & automatic inward swing signs (immune to FBX mirroring!)
            CacheTrailFoldAxis(_trailL, gunUp, out _trailLInitRot, out _trailLLocalUp, out _trailLFoldSign);
            CacheTrailFoldAxis(_trailR, gunUp, out _trailRInitRot, out _trailRLocalUp, out _trailRFoldSign);

            // Cache Front Telescoping Equilibrators (rest distance, reference orientations & spring scale axis)
            for (int i = 0; i < 2; i++)
            {
                if (_eqBase[i] != null && _eqTarget[i] != null && traverseMount != null && elevationCradle != null)
                {
                    Vector3 v = _eqTarget[i].position - _eqBase[i].position;
                    _eqRestDist[i] = Mathf.Max(0.15f, v.magnitude);
                    Vector3 dirW = v.normalized;
                    _eqBaseInitDirInTr[i] = Quaternion.Inverse(traverseMount.rotation) * dirW;
                    _eqBaseInitRotInTr[i] = Quaternion.Inverse(traverseMount.rotation) * _eqBase[i].rotation;
                    _eqTgtInitDirInCr[i] = Quaternion.Inverse(elevationCradle.rotation) * (-dirW);
                    _eqTgtInitRotInCr[i] = Quaternion.Inverse(elevationCradle.rotation) * _eqTarget[i].rotation;
                    if (_eqCoil[i] != null)
                    {
                        _eqCoilInitScale[i] = _eqCoil[i].localScale;
                        _eqCoilAxisIdx[i] = GetAlignedLocalAxisIndex(_eqCoil[i], dirW);
                    }
                }
            }

            // Cache Rear Recoil/Balancing Spring
            if (_rearSpringCoil != null && _rearSpringPusher != null)
            {
                _rearPusherInitPos = _rearSpringPusher.localPosition;
                Vector3 dirToStopW = (_rearSpringCoil.position - _rearSpringPusher.position).normalized;
                _rearSlideLocalDir = _rearSpringPusher.parent != null
                    ? _rearSpringPusher.parent.InverseTransformDirection(dirToStopW).normalized
                    : Vector3.back;
                _rearCoilInitScale = _rearSpringCoil.localScale;
                _rearCoilAxisIdx = GetAlignedLocalAxisIndex(_rearSpringCoil, dirToStopW);
            }
            _axesCached = true;
        }

        private void CacheTrailFoldAxis(Transform trail, Vector3 gunUp, out Quaternion initRot, out Vector3 localUp, out float foldSign)
        {
            initRot = Quaternion.identity;
            localUp = Vector3.up;
            foldSign = 1f;
            if (trail == null) return;
            initRot = trail.localRotation;
            localUp = trail.InverseTransformDirection(gunUp).normalized;
            Renderer r = trail.GetComponentInChildren<Renderer>();
            Vector3 trailDir = r != null
                ? Vector3.ProjectOnPlane(r.bounds.center - trail.position, gunUp).normalized
                : Vector3.ProjectOnPlane(-transform.forward, gunUp).normalized;
            Vector3 toCenter = Vector3.ProjectOnPlane(transform.position - trail.position, gunUp).normalized;
            float crossUp = Vector3.Dot(Vector3.Cross(trailDir, toCenter), gunUp);
            foldSign = crossUp >= 0f ? 1f : -1f;
        }

        private static int GetAlignedLocalAxisIndex(Transform t, Vector3 worldDir)
        {
            float ax = Mathf.Abs(Vector3.Dot(t.right, worldDir));
            float ay = Mathf.Abs(Vector3.Dot(t.up, worldDir));
            float az = Mathf.Abs(Vector3.Dot(t.forward, worldDir));
            if (ax >= ay && ax >= az) return 0;
            if (ay >= ax && ay >= az) return 1;
            return 2;
        }

        private void CreateMuzzlePointAndAnchors()
        {
            // Place exact MuzzlePoint at front tip of barrel bore (coaxial with Shell_Socket)
            if (recoilAssembly != null)
            {
                GameObject mp = new GameObject("Muzzle_Point");
                mp.transform.SetParent(recoilAssembly, false);

                Vector3 boreOrigin = shellSocket != null ? shellSocket.position : recoilAssembly.position + transform.up * 0.32f;
                float frontDist = 2.62f;
                if (barrelMesh != null)
                {
                    Renderer r = barrelMesh.GetComponentInChildren<Renderer>();
                    if (r != null)
                    {
                        // Project all 8 corners of barrel bounds onto transform.forward so Muzzle_Point sits 0.000mm FLUSH on the exact 105mm muzzle face!
                        Bounds b = r.bounds;
                        Vector3 fwd = transform.forward.normalized;
                        float best = -999f;
                        for (int ix = -1; ix <= 1; ix += 2)
                        for (int iy = -1; iy <= 1; iy += 2)
                        for (int iz = -1; iz <= 1; iz += 2)
                        {
                            Vector3 corner = b.center + Vector3.Scale(b.extents, new Vector3(ix, iy, iz));
                            float d = Vector3.Dot(corner - boreOrigin, fwd);
                            if (d > best) best = d;
                        }
                        if (best > 1.5f) frontDist = best - 0.004f; // 4mm flush inside steel muzzle lip
                    }
                }
                mp.transform.position = boreOrigin + transform.forward * frontDist;
                mp.transform.rotation = Quaternion.LookRotation(transform.forward, transform.up);
                _muzzlePoint = mp.transform;
            }

            if (breechAnchor == null && recoilAssembly != null)
            {
                GameObject ba = new GameObject("Breech_CameraAnchor");
                ba.transform.SetParent(recoilAssembly, false);
                ba.transform.position = shellSocket != null ? shellSocket.position : recoilAssembly.position - transform.forward * 0.6f + transform.up * 0.3f;
                ba.transform.rotation = Quaternion.LookRotation(transform.forward, transform.up);
                breechAnchor = ba.transform;
            }
        }

        private void Update()
        {
            HandleAimInput();
            HandleActionInput();

            // Smooth breech open/close animation
            float targetBreech = IsBreechTargetOpen ? 1f : 0f;
            float prevBreech = BreechOpen01;
            BreechOpen01 = Mathf.MoveTowards(BreechOpen01, targetBreech, Time.deltaTime * 3.8f);

            // Chimney-effect residual "sigh" smoke curling gently out of the freshly opened 105mm chamber!
            if (_hasBreechResidualSmoke && prevBreech < 0.35f && BreechOpen01 >= 0.35f)
            {
                _hasBreechResidualSmoke = false;
                Transform breechSrc = shellSocket != null ? shellSocket : breechAnchor;
                Vector3 rearDir = _muzzlePoint != null ? -_muzzlePoint.forward : -transform.forward;
                M101RealisticFX.SpawnBreechExhale(breechSrc, rearDir);
            }

            // Eject spent brass casing as breech reaches 85% open!
            if (HasSpentCasing && prevBreech < 0.85f && BreechOpen01 >= 0.85f)
            {
                EjectSpentCasing();
            }

            // Smooth firing lever return only when NOT actively in the trigger-pull phase
            if (!_firingSequenceBusy)
            {
                _firingLeverPull01 = Mathf.MoveTowards(_firingLeverPull01, 0f, Time.deltaTime * 5.5f);
            }

            // Smooth Gun Shield Sight Shutter Door open/close ([O] key -> 0..112 deg)
            float targetDoor = isSightDoorOpen ? 1f : 0f;
            sightDoor01 = Mathf.MoveTowards(sightDoor01, targetDoor, Time.deltaTime * 3.2f);

            // Smooth Split Trail folding (0 = Firing V-Split, 1 = Folded Travel Lock)
            float targetFold = isTrailFolded ? 1f : 0f;
            trailFold01 = Mathf.MoveTowards(trailFold01, targetFold, Time.deltaTime * trailFoldSpeed);
            if (isTrailFolded && Mathf.Abs(CurrentYaw) > 0.05f)
            {
                CurrentYaw = Mathf.MoveTowards(CurrentYaw, 0f, yawSpeed * Time.deltaTime * 1.4f);
            }

            // Smooth Aiming Posts stake/pull animation ([P] key -> drives poles cleanly into ground!)
            float targetPosts = isAimingPostsPlanted ? 1f : 0f;
            if (!Mathf.Approximately(aimingPosts01, targetPosts))
            {
                aimingPosts01 = Mathf.MoveTowards(aimingPosts01, targetPosts, Time.deltaTime * 2.6f);
                UpdateAimingPostsVisual();
            }

            // Smooth automatic elevation slewing when user clicks [자동 조준 적용] in Firing Table!
            if (_autoAimTargetPitch > -900f)
            {
                CurrentPitch = Mathf.MoveTowards(CurrentPitch, _autoAimTargetPitch, pitchSpeed * 1.8f * Time.deltaTime);
                if (Mathf.Abs(CurrentPitch - _autoAimTargetPitch) < 0.02f)
                {
                    CurrentPitch = _autoAimTargetPitch;
                    _autoAimTargetPitch = -999f;
                }
            }

            muzzleVelocity = M101Ballistics.GetMuzzleVelocity(ballisticMode, chargeZone);
            RefreshCachedTrajectoryPreview();

            ApplyJointTransforms();
        }

        private void RefreshCachedTrajectoryPreview()
        {
            if (Mathf.Abs(_lastSimPitch - CurrentPitch) < 0.08f &&
                _lastSimCharge == chargeZone &&
                _lastSimMode == ballisticMode &&
                (_lastSimWind - windVelocity).sqrMagnitude < 0.01f)
            {
                return;
            }
            _lastSimPitch = CurrentPitch;
            _lastSimCharge = chargeZone;
            _lastSimMode = ballisticMode;
            _lastSimWind = windVelocity;

            FiringSolution liveSol = M101Ballistics.SimulateTrajectory(
                muzzleVelocity, Mathf.Max(0.5f, CurrentPitch), windVelocity, ballisticMode, 1.4f, 0f, chargeZone);
            _cachedLiveRangeM = liveSol.valid ? liveSol.predictedRangeMeters : 0f;
            _cachedLiveFlightT = liveSol.valid ? liveSol.flightTimeSeconds : 0f;
        }

        private void HandleAimInput()
        {
            if (_isTypingRangeInput || IsUnloading) return;

            float yawInput = 0f;
            float pitchInput = 0f;
            float sightAzInput = 0f;
            bool shiftHeld = false;

#if ENABLE_INPUT_SYSTEM
            var kb = Keyboard.current;
            if (kb != null)
            {
                if (kb.dKey.isPressed || kb.rightArrowKey.isPressed) yawInput += 1f;
                if (kb.aKey.isPressed || kb.leftArrowKey.isPressed) yawInput -= 1f;
                if (kb.wKey.isPressed || kb.upArrowKey.isPressed) pitchInput += 1f;
                if (kb.sKey.isPressed || kb.downArrowKey.isPressed) pitchInput -= 1f;
                if (kb.eKey.isPressed) sightAzInput += 1f;
                if (kb.qKey.isPressed) sightAzInput -= 1f;
                shiftHeld = kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed;
            }
#else
            if (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow)) yawInput += 1f;
            if (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow)) yawInput -= 1f;
            if (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow)) pitchInput += 1f;
            if (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow)) pitchInput -= 1f;
            if (Input.GetKey(KeyCode.E)) sightAzInput += 1f;
            if (Input.GetKey(KeyCode.Q)) sightAzInput -= 1f;
            shiftHeld = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
#endif

            // Default WASD = slow fine handwheel aiming (further scaled cleanly by optic zoom!).
            // Hold [Shift] = fast coarse slew!
            float speedMul = shiftHeld ? fastAimMultiplier : fineAimMultiplier;
            if (!shiftHeld)
            {
                Camera mainCam = GetCachedMainCamera();
                if (mainCam != null && mainCam.fieldOfView < 35f)
                {
                    // Inside 3x..6x telescopic sights, scale fine-aim rate proportionally to optical magnification!
                    speedMul *= Mathf.Clamp(mainCam.fieldOfView / 44f, 0.16f, 0.85f);
                }
            }

            if (Mathf.Abs(pitchInput) > 0.01f) _autoAimTargetPitch = -999f;
            CurrentYaw = Mathf.Clamp(CurrentYaw + yawInput * yawSpeed * speedMul * Time.deltaTime, minYaw, maxYaw);
            CurrentPitch = Mathf.Clamp(CurrentPitch + pitchInput * pitchSpeed * speedMul * Time.deltaTime, minPitch, maxPitch);
            CurrentSightAzimuth = Mathf.Repeat(CurrentSightAzimuth + sightAzInput * sightAzimuthSpeed * speedMul * Time.deltaTime, 360f);
        }

        private void HandleActionInput()
        {
            if (_isTypingRangeInput) return;

            bool pressB = false, pressR = false, pressY = false, pressSpace = false, pressG = false, pressT = false, pressO = false, pressP = false, pressF9 = false, pressF12 = false;
            bool pressM = false, pressU = false, pressV = false, pressTab = false;
            int pressCharge = 0;

#if ENABLE_INPUT_SYSTEM
            var kb = Keyboard.current;
            if (kb != null)
            {
                pressB = kb.bKey.wasPressedThisFrame;
                pressR = kb.rKey.wasPressedThisFrame;
                pressY = kb.yKey.wasPressedThisFrame;
                pressSpace = kb.spaceKey.wasPressedThisFrame;
                pressG = kb.gKey.wasPressedThisFrame;
                pressT = kb.tKey.wasPressedThisFrame;
                pressO = kb.oKey.wasPressedThisFrame;
                pressP = kb.pKey.wasPressedThisFrame;
                pressM = kb.mKey.wasPressedThisFrame;
                pressU = kb.uKey.wasPressedThisFrame;
                pressV = kb.vKey.wasPressedThisFrame;
                pressTab = kb.tabKey.wasPressedThisFrame;
                pressF9 = kb.f9Key.wasPressedThisFrame;
                pressF12 = kb.f12Key.wasPressedThisFrame;

                if (kb.digit1Key.wasPressedThisFrame || kb.numpad1Key.wasPressedThisFrame) pressCharge = 1;
                else if (kb.digit2Key.wasPressedThisFrame || kb.numpad2Key.wasPressedThisFrame) pressCharge = 2;
                else if (kb.digit3Key.wasPressedThisFrame || kb.numpad3Key.wasPressedThisFrame) pressCharge = 3;
                else if (kb.digit4Key.wasPressedThisFrame || kb.numpad4Key.wasPressedThisFrame) pressCharge = 4;
                else if (kb.digit5Key.wasPressedThisFrame || kb.numpad5Key.wasPressedThisFrame) pressCharge = 5;
                else if (kb.digit6Key.wasPressedThisFrame || kb.numpad6Key.wasPressedThisFrame) pressCharge = 6;
                else if (kb.digit7Key.wasPressedThisFrame || kb.numpad7Key.wasPressedThisFrame) pressCharge = 7;
            }
#else
            pressB = Input.GetKeyDown(KeyCode.B);
            pressR = Input.GetKeyDown(KeyCode.R);
            pressY = Input.GetKeyDown(KeyCode.Y);
            pressSpace = Input.GetKeyDown(KeyCode.Space);
            pressG = Input.GetKeyDown(KeyCode.G);
            pressT = Input.GetKeyDown(KeyCode.T);
            pressO = Input.GetKeyDown(KeyCode.O);
            pressP = Input.GetKeyDown(KeyCode.P);
            pressM = Input.GetKeyDown(KeyCode.M);
            pressU = Input.GetKeyDown(KeyCode.U);
            pressV = Input.GetKeyDown(KeyCode.V);
            pressTab = Input.GetKeyDown(KeyCode.Tab);
            pressF9 = Input.GetKeyDown(KeyCode.F9);
            pressF12 = Input.GetKeyDown(KeyCode.F12);

            for (int c = 1; c <= 7; c++)
            {
                if (Input.GetKeyDown(KeyCode.Alpha0 + c) || Input.GetKeyDown(KeyCode.Keypad0 + c)) pressCharge = c;
            }
#endif

            if (pressF9)
            {
                ToggleModelQuality();
                PlayClank();
            }

            if (pressF12)
            {
                hudMode = (HudDisplayMode)(((int)hudMode + 1) % 3);
                showHud = (hudMode == HudDisplayMode.Full);
            }

            if (pressTab)
            {
                showFiringTable = !showFiringTable;
            }

            if (pressM)
            {
                ballisticMode = ballisticMode == BallisticScaleMode.CompactRange
                    ? BallisticScaleMode.RealWorld11km
                    : BallisticScaleMode.CompactRange;
                _ftTargetRange = ballisticMode == BallisticScaleMode.RealWorld11km ? 3500f : 200f;
                _ftRangeInputStr = Mathf.RoundToInt(_ftTargetRange).ToString();
                PlayClank();
            }

            if (pressCharge >= 1 && pressCharge <= 7)
            {
                chargeZone = pressCharge;
                PlayClank();
            }

            if (pressU)
            {
                fuzeType = (ArtilleryFuzeType)(((int)fuzeType + 1) % 3);
                PlayClank();
            }

            if (pressV)
            {
                autoFollowFiredShell = !autoFollowFiredShell;
                PlayClank();
            }

            if (pressO)
            {
                isSightDoorOpen = !isSightDoorOpen;
                PlayClank();
            }

            if (pressP)
            {
                isAimingPostsPlanted = !isAimingPostsPlanted;
                PlayClank();
            }

            if (pressT && !IsRecoiling)
            {
                isTrailFolded = !isTrailFolded;
                PlayClank();
            }

            if (pressG)
            {
                if (_shieldOriginalVarco == null)
                {
                    shieldMode = shieldMode == GunShieldMode.NewRivetedTM91325
                        ? GunShieldMode.None_Shieldless
                        : GunShieldMode.NewRivetedTM91325;
                }
                else
                {
                    shieldMode = (GunShieldMode)(((int)shieldMode + 1) % 3);
                }
                ApplyVisualOptions();
                PlayClank();
            }

            if (pressB && !_autoReloadBusy && !IsRecoiling)
            {
                IsBreechTargetOpen = !IsBreechTargetOpen;
                PlayClank();
            }

            if (pressR && !_autoReloadBusy && !IsRecoiling && !_firingSequenceBusy)
            {
                StartCoroutine(ReloadSequence());
            }

            if (pressY && !_autoReloadBusy && !IsRecoiling && !_firingSequenceBusy)
            {
                TryUnloadWithRammer();
            }

            if (pressSpace && !_autoReloadBusy && !IsRecoiling)
            {
                TryFire();
            }
        }

        public void TryUnloadWithRammer()
        {
            if (_autoReloadBusy || IsRecoiling || _firingSequenceBusy || IsUnloading) return;
            if (!IsLoaded && !HasSpentCasing) return;

            // Authentic M101A1 / KM101A1 manual unloading interlock: live round muzzle-rammer unloading requires 0..+5 deg (0..89 mils)!
            if (IsLoaded && !IsPitchValidForUnload)
            {
                string dirGuide = CurrentPitch > UnloadMaxPitchDeg
                    ? "<b>[S]</b> 키로 포신을 <b>0°~+5° (0~89밀)</b> 수평 자세로 내린 뒤 <b>[Y]</b>를 누르세요!"
                    : "<b>[W]</b> 키로 포신을 <b>0°~+5° (0~89밀)</b> 수평 자세로 올린 뒤 <b>[Y]</b>를 누르세요!";
                _unloadAlertMsg = $"<color=#FFD166>⚠️ 퇴탄 불가 (현재 고각 {CurrentPitch:+0.0;-0.0;0.0}° · {CurrentPitchMils:0}밀)</color> — {dirGuide}";
                _unloadAlertUntil = Time.time + 5.0f;
                PlayClank();
                return;
            }

            _unloadAlertUntil = -1f;
            StartCoroutine(UnloadWithRammerSequence());
        }

        private GameObject CreateUnloadingRammerStaff()
        {
            if (_sharedRammerWoodMat == null || _sharedRammerBrassMat == null || _sharedRammerSteelMat == null)
            {
                Shader urpLit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
                if (urpLit != null)
                {
                    if (_sharedRammerWoodMat == null)
                    {
                        _sharedRammerWoodMat = new Material(urpLit);
                        _sharedRammerWoodMat.SetColor("_BaseColor", new Color(0.42f, 0.28f, 0.14f));
                        _sharedRammerWoodMat.SetFloat("_Smoothness", 0.28f);
                    }
                    if (_sharedRammerBrassMat == null)
                    {
                        _sharedRammerBrassMat = new Material(urpLit);
                        _sharedRammerBrassMat.SetColor("_BaseColor", new Color(0.84f, 0.66f, 0.26f));
                        _sharedRammerBrassMat.SetFloat("_Metallic", 0.90f);
                        _sharedRammerBrassMat.SetFloat("_Smoothness", 0.65f);
                    }
                    if (_sharedRammerSteelMat == null)
                    {
                        _sharedRammerSteelMat = new Material(urpLit);
                        _sharedRammerSteelMat.SetColor("_BaseColor", new Color(0.24f, 0.25f, 0.27f));
                        _sharedRammerSteelMat.SetFloat("_Metallic", 0.85f);
                        _sharedRammerSteelMat.SetFloat("_Smoothness", 0.50f);
                    }
                }
            }

            // Local +Z = forward (out of muzzle), Local -Z = deeper into barrel toward breech!
            GameObject root = new GameObject("M101_Unloading_Rammer_Staff");

            // 1. 2.70m oiled hardwood rammer shaft (z = 0.00 -> +2.70m, tip at z = 0.00)
            GameObject pole = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            pole.name = "Hardwood_Shaft";
            pole.transform.SetParent(root.transform, false);
            pole.transform.localPosition = new Vector3(0f, 0f, 1.38f);
            pole.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            pole.transform.localScale = new Vector3(0.042f, 1.34f, 0.042f);
            Destroy(pole.GetComponent<Collider>());
            if (_sharedRammerWoodMat != null) pole.GetComponent<Renderer>().sharedMaterial = _sharedRammerWoodMat;

            // 2. Machined brass fuze-protector bell cup at tip (z = -0.05..+0.05m, clears 105mm bore cleanly without striking PD fuze nose!)
            GameObject bell = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            bell.name = "Brass_Fuze_Protector_Bell";
            bell.transform.SetParent(root.transform, false);
            bell.transform.localPosition = new Vector3(0f, 0f, 0.01f);
            bell.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            bell.transform.localScale = new Vector3(0.086f, 0.055f, 0.086f);
            Destroy(bell.GetComponent<Collider>());
            if (_sharedRammerBrassMat != null) bell.GetComponent<Renderer>().sharedMaterial = _sharedRammerBrassMat;

            // 3. Brass mid-staff joint ferrule collar
            GameObject ferrule = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            ferrule.name = "Joint_Ferrule";
            ferrule.transform.SetParent(root.transform, false);
            ferrule.transform.localPosition = new Vector3(0f, 0f, 1.38f);
            ferrule.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            ferrule.transform.localScale = new Vector3(0.050f, 0.06f, 0.050f);
            Destroy(ferrule.GetComponent<Collider>());
            if (_sharedRammerBrassMat != null) ferrule.GetComponent<Renderer>().sharedMaterial = _sharedRammerBrassMat;

            // 4. Outer steel T-handle cross grip protruding cleanly outside muzzle for crew push/pull
            GameObject handle = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            handle.name = "Steel_THandle";
            handle.transform.SetParent(root.transform, false);
            handle.transform.localPosition = new Vector3(0f, 0f, 2.74f);
            handle.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
            handle.transform.localScale = new Vector3(0.030f, 0.14f, 0.030f);
            Destroy(handle.GetComponent<Collider>());
            if (_sharedRammerSteelMat != null) handle.GetComponent<Renderer>().sharedMaterial = _sharedRammerSteelMat;

            return root;
        }

        private IEnumerator UnloadWithRammerSequence()
        {
            _autoReloadBusy = true;
            IsUnloading = true;

            // If only a spent brass casing remains, simply open the breech to eject it cleanly (no muzzle rammer needed)
            if (!IsLoaded && HasSpentCasing)
            {
                IsBreechTargetOpen = true;
                PlayClank();
                yield return new WaitUntil(() => BreechOpen01 >= 0.98f);
                yield return new WaitForSeconds(0.18f);
                IsUnloading = false;
                _autoReloadBusy = false;
                yield break;
            }

            // Stage 1: Open breech block so loader can safely catch the intact 105mm round behind the chamber
            if (!IsBreechTargetOpen || BreechOpen01 < 0.95f)
            {
                IsBreechTargetOpen = true;
                PlayClank();
                yield return new WaitUntil(() => BreechOpen01 >= 0.98f);
                yield return new WaitForSeconds(0.14f);
            }

            // Stage 2: Insert real 3D muzzle unloading rammer staff (포구 퇴탄봉) coaxially down the 105mm barrel!
            GameObject staff = null;
            float zEnter = 0.35f;
            float zContact = -1.70f;   // 2.48m barrel - 0.78m round = 1.70m from muzzle to projectile nose!
            float zPushEnd = -2.36f;   // Pushes intact 105mm round 0.66m rearward out onto the open steel U-trough!
            if (_muzzlePoint != null)
            {
                staff = CreateUnloadingRammerStaff();
                staff.transform.SetParent(_muzzlePoint, false);
                staff.transform.localRotation = Quaternion.identity;
                staff.transform.localPosition = new Vector3(0f, 0f, zEnter);

                float t = 0f;
                const float insertDur = 0.48f;
                while (t < insertDur)
                {
                    t += Time.deltaTime;
                    float u = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / insertDur));
                    staff.transform.localPosition = new Vector3(0f, 0f, Mathf.Lerp(zEnter, zContact, u));
                    yield return null;
                }
                staff.transform.localPosition = new Vector3(0f, 0f, zContact);
                PlayClank(); // Brass protector bell seats gently over projectile ogive
                yield return new WaitForSeconds(0.10f);
            }

            // Stage 3: Push live 105mm round gently rearward out of barrel rifling onto open U-trough loading tray!
            if (_chamberedShellVisual != null && shellSocket != null)
            {
                Vector3 seatedLocalPos = _chamberedShellVisual.transform.localPosition;
                Vector3 rearLocalDir = shellSocket.InverseTransformDirection(
                    _muzzlePoint != null ? -_muzzlePoint.forward : -transform.forward).normalized;
                Vector3 trayOutPos = seatedLocalPos + rearLocalDir * 0.66f;

                float t = 0f;
                const float pushDur = 0.72f;
                while (t < pushDur)
                {
                    t += Time.deltaTime;
                    float u = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / pushDur));
                    _chamberedShellVisual.transform.localPosition = Vector3.Lerp(seatedLocalPos, trayOutPos, u);
                    if (staff != null)
                    {
                        staff.transform.localPosition = new Vector3(0f, 0f, Mathf.Lerp(zContact, zPushEnd, u));
                    }
                    yield return null;
                }
                _chamberedShellVisual.transform.localPosition = trayOutPos;
                if (staff != null) staff.transform.localPosition = new Vector3(0f, 0f, zPushEnd);
            }

            // Stage 4: Loader catches intact live round & clears chamber -> withdraw unloading rammer staff from muzzle!
            yield return new WaitForSeconds(0.16f);
            if (_chamberedShellVisual != null)
            {
                Destroy(_chamberedShellVisual);
                _chamberedShellVisual = null;
            }
            IsLoaded = false;
            HasSpentCasing = false;
            PlayClank();

            if (staff != null)
            {
                float t = 0f;
                const float pullDur = 0.44f;
                while (t < pullDur)
                {
                    t += Time.deltaTime;
                    float u = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / pullDur));
                    staff.transform.localPosition = new Vector3(0f, 0f, Mathf.Lerp(zPushEnd, zEnter + 0.25f, u));
                    yield return null;
                }
                Destroy(staff);
            }

            IsUnloading = false;
            _autoReloadBusy = false;
        }

        public void TryFire()
        {
            if (!IsLoaded || BreechOpen01 > 0.05f || IsRecoiling || _firingSequenceBusy) return;
            StartCoroutine(FiringSequenceRoutine());
        }

        private IEnumerator FiringSequenceRoutine()
        {
            _firingSequenceBusy = true;

            // Stage 1: Gunner pulls Firing_Lever lanyard rearward (+44 deg) with metallic sear click (0.14s)
            PlayClank();
            float t = 0f;
            const float pullDur = 0.14f;
            while (t < pullDur)
            {
                t += Time.deltaTime;
                float u = Mathf.Clamp01(t / pullDur);
                _firingLeverPull01 = Mathf.SmoothStep(0f, 1f, u);
                yield return null;
            }
            _firingLeverPull01 = 1f;

            // Stage 2: Firing pin strike dwell (0.05s) so trigger pull is clearly visible before detonation
            yield return new WaitForSeconds(0.05f);

            // Stage 3: Primer ignites -> 105mm HE launch, muzzle blast & M2A1 variable recoil + rear spring compression!
            IsLoaded = false;
            HasSpentCasing = true;
            _hasBreechResidualSmoke = true;
            TotalShotsFired++;
            SpawnChamberVisual(ActiveEmptyCasingPrefab);
            SpawnAndLaunchProjectile();
            SpawnMuzzleBlast();
            PlayBoom();
            StartCoroutine(VariableRecoilRoutine());

            // Stage 4: Firing lever springs cleanly back to rest (0.16s)
            t = 0f;
            const float relDur = 0.16f;
            while (t < relDur)
            {
                t += Time.deltaTime;
                _firingLeverPull01 = 1f - Mathf.Clamp01(t / relDur);
                yield return null;
            }
            _firingLeverPull01 = 0f;
            _firingSequenceBusy = false;
        }

        private IEnumerator ReloadSequence()
        {
            _autoReloadBusy = true;

            // 1. Open breech if closed
            if (!IsBreechTargetOpen || BreechOpen01 < 0.95f)
            {
                IsBreechTargetOpen = true;
                PlayClank();
                yield return new WaitUntil(() => BreechOpen01 >= 0.98f);
                yield return new WaitForSeconds(0.18f);
            }

            // 2. Smoothly ram a fresh 105mm round from the open steel U-trough DEEP into the 105mm chamber counterbore!
            if (!IsLoaded)
            {
                SpawnChamberVisual(ActiveCompleteAmmoPrefab);
                if (_chamberedShellVisual != null && shellSocket != null)
                {
                    Vector3 seatedLocalPos = _chamberedShellVisual.transform.localPosition;
                    Vector3 rearLocalDir = shellSocket.InverseTransformDirection(
                        _muzzlePoint != null ? -_muzzlePoint.forward : -transform.forward).normalized;
                    Vector3 trayStartPos = seatedLocalPos + rearLocalDir * 0.62f;
                    _chamberedShellVisual.transform.localPosition = trayStartPos;

                    // Slide shell deeply forward along U-trough into counterbored 105mm chamber (0.38s)
                    float rt = 0f;
                    const float ramDur = 0.38f;
                    while (rt < ramDur)
                    {
                        rt += Time.deltaTime;
                        float u = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(rt / ramDur));
                        _chamberedShellVisual.transform.localPosition = Vector3.Lerp(trayStartPos, seatedLocalPos, u);
                        yield return null;
                    }
                    _chamberedShellVisual.transform.localPosition = seatedLocalPos;
                }
                IsLoaded = true;
                HasSpentCasing = false;
                PlayClank();
                yield return new WaitForSeconds(0.18f);
            }

            // 3. Close breech block ready to fire
            IsBreechTargetOpen = false;
            PlayClank();
            yield return new WaitUntil(() => BreechOpen01 <= 0.02f);

            TotalReloadsCompleted++;
            _autoReloadBusy = false;
        }

        private IEnumerator VariableRecoilRoutine()
        {
            IsRecoiling = true;
            // Authentic M2A1 variable recoil: shorter stroke at high elevation (+45..+65 deg)
            float elev01 = Mathf.InverseLerp(10f, 65f, CurrentPitch);
            float maxStroke = Mathf.Lerp(recoilLowAngleMeters, recoilHighAngleMeters, elev01);

            // Fast kickback (0.075s)
            float t = 0f;
            const float kickDur = 0.075f;
            while (t < kickDur)
            {
                t += Time.deltaTime;
                float u = Mathf.Clamp01(t / kickDur);
                _recoilOffset = Mathf.Sin(u * Mathf.PI * 0.5f) * maxStroke;
                yield return null;
            }

            // Smooth hydraulic recuperator counter-recoil return (0.58s)
            t = 0f;
            const float retDur = 0.58f;
            while (t < retDur)
            {
                t += Time.deltaTime;
                float u = Mathf.Clamp01(t / retDur);
                float ease = 1f - (1f - u) * (1f - u);
                _recoilOffset = Mathf.Lerp(maxStroke, 0f, ease);
                yield return null;
            }

            _recoilOffset = 0f;
            IsRecoiling = false;
        }

        private void ApplyJointTransforms()
        {
            if (traverseMount != null)
            {
                traverseMount.localRotation = _trInitRot * Quaternion.AngleAxis(CurrentYaw, _yawLocalAxis);
            }
            if (elevationCradle != null)
            {
                // Negative angle around Right axis elevates Forward (+Z) muzzle UP (+Y)
                elevationCradle.localRotation = _crInitRot * Quaternion.AngleAxis(-CurrentPitch, _pitchLocalAxis);
            }
            if (recoilAssembly != null)
            {
                recoilAssembly.localPosition = _rcInitPos + _recoilLocalDir * _recoilOffset;
            }
            if (breechBlock != null)
            {
                breechBlock.localPosition = _blkInitPos + _breechSlideLocalDir * (breechSlideMeters * BreechOpen01);
            }
            if (breechOperatingLever != null)
            {
                breechOperatingLever.localRotation = _lvInitRot * Quaternion.AngleAxis(-leverOpenDegrees * BreechOpen01, _leverLocalAxis);
            }
            if (firingLever != null)
            {
                // Positive angle around gunRight pulls downward lanyard ring cleanly REARWARD & UPWARD (+44 deg!)
                firingLever.localRotation = _flInitRot * Quaternion.AngleAxis(44f * _firingLeverPull01, _firingLeverLocalAxis);
            }
            // 1. Meshing Right Elevation Gear Train (Handwheel -> Gearbox -> Deeply-Meshed Worm -> 28T Concave Wheel & Twin 18T Pinions <-> Twin 132T Arcs!)
            const float elevSpurRatio = 132f / 18f;          // 7.3333x exact pitch-circle match to twin 132T arcs
            const float elevWormRatio = elevSpurRatio * 28f; // 205.3333x exact helical mesh to 28T concave worm wheel
            float elevHwRatio = gearRatioMode == GearRatioMode.RealTM91325_10m_21m ? 640f         // TM 9-1325: 1 turn = 10 mils (0.5625 deg)!
                              : gearRatioMode == GearRatioMode.Direct1to1Mesh_31m_21m ? elevWormRatio // 1:1 direct shaft to worm (31 mils/turn)
                              : 18f;                                                               // Legacy
            if (_elevHandwheel != null)
            {
                _elevHandwheel.localRotation = _ehwInitRot * Quaternion.AngleAxis(CurrentPitch * elevHwRatio, _ehwLocalAxis);
            }
            if (_elevWormShaft != null)
            {
                // EXACT kinematic worm ratio: 28 worm turns per 1 spur revolution (keeps helical thread dead-center in 28T wheel valleys!)
                _elevWormShaft.localRotation = _wormInitRot * Quaternion.AngleAxis(-CurrentPitch * elevWormRatio, Vector3.forward);
            }
            if (_elevSpurGear != null)
            {
                // EXACT pitch-circle tooth ratio (Z_arc/Z_pinion = 132/18 = 7.333x) driving TWIN vertical arcs!
                _elevSpurGear.localRotation = _spurInitRot * Quaternion.AngleAxis(CurrentPitch * elevSpurRatio, _spurLocalAxis);
            }

            // 2. Left Traverse Horizontal Worm-on-Fan-Arc Gear Train (EXACT TM 9-1325: 21 mils = 1.18125 deg/tooth -> 304.7619x 1:1 solid shaft!)
            const float travWormRatio = 360f / 1.18125f; // 304.7619x (1 turn = 1 tooth = 21 mils!)
            float travHwRatio = gearRatioMode == GearRatioMode.LegacyFast ? 24f : travWormRatio;
            if (_travHandwheel != null)
            {
                _travHandwheel.localRotation = _thwInitRot * Quaternion.AngleAxis(CurrentYaw * travHwRatio, _thwLocalAxis);
            }
            if (_travWormShaft != null)
            {
                _travWormShaft.localRotation = _twInitRot * Quaternion.AngleAxis(CurrentYaw * travWormRatio, _twLocalAxis);
            }

            // 3. Split Trail Folding around Vertical Pintle Hinges (25.85 deg inward swing: +/-23 deg Firing V <-> +/-2.85 deg Travel Lock!)
            float foldDeg = 25.85f * trailFold01;
            if (_trailL != null)
            {
                _trailL.localRotation = _trailLInitRot * Quaternion.AngleAxis(foldDeg * _trailLFoldSign, _trailLLocalUp);
            }
            if (_trailR != null)
            {
                _trailR.localRotation = _trailRInitRot * Quaternion.AngleAxis(foldDeg * _trailRFoldSign, _trailRLocalUp);
            }

            // 4. Real-Time Telescoping & Compressing/Extending Front Twin Equilibrator Springs (FL / FR)
            for (int i = 0; i < 2; i++)
            {
                if (_eqBase[i] != null && _eqTarget[i] != null && traverseMount != null && elevationCradle != null)
                {
                    Vector3 v = _eqTarget[i].position - _eqBase[i].position;
                    float dist = v.magnitude;
                    if (dist > 0.05f)
                    {
                        Vector3 dirW = v / dist;
                        Vector3 refBaseDirW = traverseMount.rotation * _eqBaseInitDirInTr[i];
                        _eqBase[i].rotation = Quaternion.FromToRotation(refBaseDirW, dirW) * (traverseMount.rotation * _eqBaseInitRotInTr[i]);

                        Vector3 refTgtDirW = elevationCradle.rotation * _eqTgtInitDirInCr[i];
                        _eqTarget[i].rotation = Quaternion.FromToRotation(refTgtDirW, -dirW) * (elevationCradle.rotation * _eqTgtInitRotInCr[i]);

                        if (_eqCoil[i] != null)
                        {
                            float scaleFactor = Mathf.Clamp((dist - 0.120f) / (_eqRestDist[i] - 0.120f), 0.35f, 2.0f);
                            Vector3 sc = _eqCoilInitScale[i];
                            if (_eqCoilAxisIdx[i] == 0) sc.x *= scaleFactor;
                            else if (_eqCoilAxisIdx[i] == 1) sc.y *= scaleFactor;
                            else sc.z *= scaleFactor;
                            _eqCoil[i].localScale = sc;
                        }
                    }
                }
            }

            // 5. Real-Time Rear Under-Trough Spring: COMPRESSES at LOW Pitch (-5 deg) & EXTENDS at HIGH Pitch (+65 deg) + Recoil Compression!
            if (_rearSpringCoil != null && _rearSpringPusher != null)
            {
                float pitchComp = Mathf.InverseLerp(maxPitch, minPitch, CurrentPitch) * 0.15f;
                float recoilComp = _recoilOffset * 0.65f;
                float comp = Mathf.Clamp(pitchComp + recoilComp, 0f, 0.30f);
                _rearSpringPusher.localPosition = _rearPusherInitPos + _rearSlideLocalDir * comp;
                float rScale = Mathf.Clamp((0.468f - comp) / 0.468f, 0.32f, 1.15f);
                Vector3 rsc = _rearCoilInitScale;
                if (_rearCoilAxisIdx == 0) rsc.x *= rScale;
                else if (_rearCoilAxisIdx == 1) rsc.y *= rScale;
                else rsc.z *= rScale;
                _rearSpringCoil.localScale = rsc;
            }

            // 6. Elevated 360-deg Panoramic Sight Head ([Q/E]) & Hinged Armored Gun Shield Sight Shutter Door ([O] 0..112 deg)
            if (panoramicSightHead != null)
            {
                panoramicSightHead.localRotation = _panHeadInitRot * Quaternion.AngleAxis(CurrentSightAzimuth, _panHeadLocalUp);
            }
            if (sightDoorPivot != null)
            {
                // Swings shutter door cleanly OUTWARD (+112 deg in Blender Z -> -112 deg in Unity left-handed Z!)
                sightDoorPivot.localRotation = _sightDoorInitRot * Quaternion.AngleAxis(-112f * sightDoor01, _sightDoorLocalAxis);
            }
        }

        private void AlignAmmoVisualToDirection(GameObject visual, Vector3 worldOrigin, Vector3 desiredForward, Vector3 desiredUp)
        {
            if (visual == null) return;
            visual.transform.position = worldOrigin;
            visual.transform.rotation = Quaternion.LookRotation(desiredForward, desiredUp);

            // Auto-verify nose direction from Renderer bounds center (shell extends from 0 -> +0.785m along nose axis)
            Renderer r = visual.GetComponentInChildren<Renderer>();
            if (r != null)
            {
                Vector3 toCenter = r.bounds.center - worldOrigin;
                if (toCenter.sqrMagnitude > 1e-5f)
                {
                    Quaternion fix = Quaternion.FromToRotation(toCenter.normalized, desiredForward.normalized);
                    visual.transform.rotation = fix * visual.transform.rotation;
                }
            }
        }

        private void SpawnChamberVisual(GameObject prefab)
        {
            if (_chamberedShellVisual != null)
            {
                Destroy(_chamberedShellVisual);
                _chamberedShellVisual = null;
            }
            if (prefab == null || shellSocket == null) return;

            Vector3 fwd = _muzzlePoint != null ? _muzzlePoint.forward : transform.forward;
            Vector3 up = _muzzlePoint != null ? _muzzlePoint.up : transform.up;

            _chamberedShellVisual = Instantiate(prefab);
            AlignAmmoVisualToDirection(_chamberedShellVisual, shellSocket.position, fwd, up);
            _chamberedShellVisual.transform.SetParent(shellSocket, true);
            _chamberedShellVisual.name = "Chambered_105mm_Round";
        }

        private void EjectSpentCasing()
        {
            HasSpentCasing = false;
            if (_chamberedShellVisual != null)
            {
                Destroy(_chamberedShellVisual);
                _chamberedShellVisual = null;
            }
            GameObject ejectPrefab = ActiveEmptyCasingPrefab;
            if (ejectPrefab == null || shellSocket == null) return;

            Vector3 fwdDir = _muzzlePoint != null ? _muzzlePoint.forward : transform.forward;
            Vector3 upDir = _muzzlePoint != null ? _muzzlePoint.up : transform.up;
            Vector3 rearDir = -fwdDir;
            GameObject casing = Instantiate(ejectPrefab);
            AlignAmmoVisualToDirection(casing, shellSocket.position + rearDir * 0.25f, fwdDir, upDir);
            casing.name = "Ejected_105mm_BrassCasing";

            CapsuleCollider col = casing.AddComponent<CapsuleCollider>();
            col.direction = 2;
            col.radius = 0.055f;
            col.height = 0.37f;

            Rigidbody rb = casing.AddComponent<Rigidbody>();
            rb.mass = 2.4f;
            Vector3 ejectVel = rearDir * 2.8f + Vector3.up * 0.8f + transform.right * Random.Range(-0.25f, 0.25f);
#if UNITY_6000_0_OR_NEWER
            rb.linearVelocity = ejectVel;
#else
            rb.velocity = ejectVel;
#endif
            rb.angularVelocity = Random.insideUnitSphere * 6f;
            PlayClank();
            Destroy(casing, 18f);
        }

        private void SpawnAndLaunchProjectile()
        {
            if (_muzzlePoint == null) return;

            GameObject shellRoot = new GameObject("M101_Live_105mm_Shell");
            shellRoot.transform.position = _muzzlePoint.position;
            shellRoot.transform.rotation = _muzzlePoint.rotation;

            // Launch SEPARATED 105mm M1 HE Projectile Warhead (약협 분리 탄두 단독 발사! Empty brass casing stays in chamber!)
            GameObject flyPrefab = ActiveProjectilePrefab != null ? ActiveProjectilePrefab : ActiveCompleteAmmoPrefab;
            if (flyPrefab != null)
            {
                GameObject visual = Instantiate(flyPrefab);
                AlignAmmoVisualToDirection(visual, _muzzlePoint.position, _muzzlePoint.forward, _muzzlePoint.up);
                visual.transform.SetParent(shellRoot.transform, true);
            }
            else
            {
                GameObject visual = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                visual.transform.SetParent(shellRoot.transform, false);
                visual.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
                visual.transform.localScale = new Vector3(0.11f, 0.35f, 0.11f);
                Destroy(visual.GetComponent<Collider>());
            }

            SphereCollider sc = shellRoot.AddComponent<SphereCollider>();
            sc.radius = 0.06f;

            TrailRenderer tr = shellRoot.AddComponent<TrailRenderer>();
            tr.time = 1.6f;
            tr.minVertexDistance = 0.25f;
            tr.startWidth = 0.14f;
            tr.endWidth = 0.02f;
            tr.emitting = showShellTrail;
            tr.enabled = showShellTrail;
            if (_sharedTrailMat == null)
            {
                Shader trailShader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");
                if (trailShader != null)
                {
                    _sharedTrailMat = new Material(trailShader);
                    _sharedTrailMat.SetColor("_BaseColor", new Color(1f, 0.82f, 0.45f, 0.7f));
                    _sharedTrailMat.color = new Color(1f, 0.82f, 0.45f, 0.7f);
                }
            }
            if (_sharedTrailMat != null) tr.sharedMaterial = _sharedTrailMat;

            M101Projectile proj = shellRoot.AddComponent<M101Projectile>();
            float launchSpeed = M101Ballistics.GetMuzzleVelocity(ballisticMode, chargeZone);
            proj.Launch(_muzzlePoint.forward * launchSpeed, windVelocity, ballisticMode, fuzeType);

            // Subtle muzzle-blast camera kick & optional auto ShellCam follow!
            M101OrbitCamera orb = GetCachedOrbitCamera();
            if (orb != null)
            {
                orb.AddCameraShake(0.08f + chargeZone * 0.025f, 0.28f);
                if (autoFollowFiredShell)
                {
                    orb.currentMode = M101OrbitCamera.CamMode.ShellFollow;
                }
            }
        }

        private void SpawnMuzzleBlast()
        {
            // Photo-matched K105A1 / KM101A1 multi-layer 3D volumetric muzzle blast with toroidal smoke-ring & live wind drift
            M101RealisticFX.SpawnMuzzleBlast(_muzzlePoint, chargeZone, windVelocity);
        }

        private void CreateSynthesizedAudio()
        {
            _audioSource = gameObject.AddComponent<AudioSource>();
            _audioSource.spatialBlend = 0f;
            _audioSource.volume = 0.65f;

            // Procedural 105mm artillery boom
            int sr = 44100;
            int boomLen = (int)(sr * 1.1f);
            float[] boomData = new float[boomLen];
            System.Random rng = new System.Random(105);
            for (int i = 0; i < boomLen; i++)
            {
                float t = (float)i / sr;
                float env = Mathf.Exp(-t * 4.8f);
                float sub = Mathf.Sin(2f * Mathf.PI * Mathf.Lerp(92f, 28f, t) * t);
                float noise = (float)(rng.NextDouble() * 2.0 - 1.0);
                boomData[i] = Mathf.Clamp((sub * 0.65f + noise * 0.45f * Mathf.Exp(-t * 8f)) * env, -1f, 1f);
            }
            _boomClip = AudioClip.Create("M101_105mm_Boom", boomLen, 1, sr, false);
            _boomClip.SetData(boomData, 0);

            // Procedural steel breech clank
            int clankLen = (int)(sr * 0.16f);
            float[] clankData = new float[clankLen];
            for (int i = 0; i < clankLen; i++)
            {
                float t = (float)i / sr;
                float env = Mathf.Exp(-t * 28f);
                float metallic = Mathf.Sin(2f * Mathf.PI * 640f * t) * 0.45f
                               + Mathf.Sin(2f * Mathf.PI * 1180f * t) * 0.35f
                               + (float)(rng.NextDouble() * 2.0 - 1.0) * 0.2f;
                clankData[i] = Mathf.Clamp(metallic * env * 0.55f, -1f, 1f);
            }
            _clankClip = AudioClip.Create("M101_Breech_Clank", clankLen, 1, sr, false);
            _clankClip.SetData(clankData, 0);
        }

        private void PlayBoom() { if (_audioSource != null && _boomClip != null) _audioSource.PlayOneShot(_boomClip, 0.9f); }
        private void PlayClank() { if (_audioSource != null && _clankClip != null) _audioSource.PlayOneShot(_clankClip, 0.5f); }

        private Texture2D _hudBgTex;
        private Texture2D _hudBorderTex;
        private Texture2D _hudSubBoxTex;
        private GUIStyle _hudTextStyle;
        private GUIStyle _miniHudStyle;
        private GUIStyle _ftGaugeStyle;
        private string _cachedMiniHudStr = "";
        private float _lastMiniHudRefresh = -999f;
        private string _cachedFullHudStr = "";
        private float _cachedFullHudHeight = 350f;
        private float _lastFullHudRefresh = -999f;
        private readonly GUIContent _hudMeasureContent = new GUIContent();

        private void EnsureHudResources()
        {
            if (_hudBgTex == null)
            {
                _hudBgTex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                Color bg = new Color(0.05f, 0.07f, 0.09f, 0.90f);
                _hudBgTex.SetPixels(new[] { bg, bg, bg, bg });
                _hudBgTex.Apply();
            }
            if (_hudBorderTex == null)
            {
                _hudBorderTex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                Color bd = new Color(0.76f, 0.72f, 0.44f, 0.95f);
                _hudBorderTex.SetPixels(new[] { bd, bd, bd, bd });
                _hudBorderTex.Apply();
            }
            if (_hudSubBoxTex == null)
            {
                _hudSubBoxTex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                Color sb = new Color(0.10f, 0.13f, 0.10f, 0.95f);
                _hudSubBoxTex.SetPixels(new[] { sb, sb, sb, sb });
                _hudSubBoxTex.Apply();
            }
            if (_hudTextStyle == null)
            {
                _hudTextStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.UpperLeft,
                    fontSize = 15,
                    richText = true,
                    wordWrap = true,
                    padding = new RectOffset(16, 16, 12, 12)
                };
                _hudTextStyle.normal.textColor = new Color(0.96f, 0.97f, 0.95f, 1f);
            }
            if (_miniHudStyle == null)
            {
                _miniHudStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleLeft,
                    fontSize = 13,
                    richText = true,
                    padding = new RectOffset(12, 12, 4, 4)
                };
                _miniHudStyle.normal.textColor = new Color(0.96f, 0.97f, 0.95f, 1f);
            }
            if (_ftGaugeStyle == null)
            {
                _ftGaugeStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.UpperLeft,
                    fontSize = 13,
                    richText = true,
                    wordWrap = true,
                    padding = new RectOffset(8, 8, 5, 5)
                };
                _ftGaugeStyle.normal.background = _hudSubBoxTex;
                _ftGaugeStyle.normal.textColor = new Color(0.96f, 0.97f, 0.95f, 1f);
            }
        }

        private void OnGUI()
        {
            showHud = (hudMode == HudDisplayMode.Full);
            bool hasAlert = Time.time < _unloadAlertUntil && !string.IsNullOrEmpty(_unloadAlertMsg);
            if (hudMode == HudDisplayMode.Hidden && !showFiringTable && !hasAlert)
            {
                _isTypingRangeInput = false;
                return;
            }
            EnsureHudResources();

            // Auto-scale cleanly for any Game View resolution (720p / 1080p / 1440p / 4K)
            float uiScale = Mathf.Clamp(Screen.height / 900f, 0.82f, 1.35f);
            Matrix4x4 prevMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(uiScale, uiScale, 1f));

            if (hudMode == HudDisplayMode.Full)
            {
                DrawFullLeftHud();
            }
            else if (hudMode == HudDisplayMode.CompactMini)
            {
                DrawCompactMiniHud();
            }

            if (showFiringTable)
            {
                DrawFiringTablePanel(uiScale);
            }
            else
            {
                _isTypingRangeInput = false;
            }

            if (hasAlert)
            {
                DrawUnloadAlertBanner(uiScale);
            }

            GUI.matrix = prevMatrix;
        }

        private void DrawUnloadAlertBanner(float uiScale)
        {
            if (_alertBannerStyle == null)
            {
                _alertBannerStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 14,
                    richText = true,
                    wordWrap = true,
                    padding = new RectOffset(14, 14, 6, 6)
                };
                _alertBannerStyle.normal.textColor = new Color(0.98f, 0.98f, 0.96f, 1f);
            }

            float virtualW = Screen.width / uiScale;
            float virtualH = Screen.height / uiScale;
            float bw = 720f;
            float bh = 44f;
            Rect br = new Rect((virtualW - bw) * 0.5f, virtualH - bh - 26f, bw, bh);

            string liveMsg = (IsLoaded && IsPitchValidForUnload)
                ? $"<color=#7CFC00>✓ 퇴탄 가능 고각 도달 ({CurrentPitch:+0.0;-0.0;0.0}° · {CurrentPitchMils:0}밀) — 지금 <b>[Y]</b> 키를 눌러 포구 퇴탄봉으로 배출하세요!</color>"
                : _unloadAlertMsg;

            GUI.DrawTexture(new Rect(br.x - 2f, br.y - 2f, br.width + 4f, br.height + 4f), _hudBorderTex);
            GUI.DrawTexture(br, _hudBgTex);
            GUI.Label(br, liveMsg, _alertBannerStyle);
        }

        private void DrawCompactMiniHud()
        {
            // Auto-hide mini bar inside circular optical sights so the circular aperture stays 100% unobstructed
            M101OrbitCamera orb = GetCachedOrbitCamera();
            if (orb != null && (orb.currentMode == M101OrbitCamera.CamMode.ElbowDirectSight || orb.currentMode == M101OrbitCamera.CamMode.PanoramicSight))
                return;

            // Rebuild formatted string at 10Hz on Layout pass only (eliminates ~92% of per-frame OnGUI GC allocs!)
            if (string.IsNullOrEmpty(_cachedMiniHudStr) || (Event.current.type == EventType.Layout && Time.unscaledTime - _lastMiniHudRefresh >= 0.10f))
            {
                _lastMiniHudRefresh = Time.unscaledTime;
                string fuzeShort = fuzeType == ArtilleryFuzeType.PointDetonating_PD ? "PD"
                                 : fuzeType == ArtilleryFuzeType.Delay_005s ? "DELAY" : "VT";
                string loadShort = IsLoaded ? "<color=#7CFC00>장전됨</color>" : (HasSpentCasing ? "<color=#FF9F1C>빈탄피</color>" : "<color=#FF6B6B>비어있음</color>");
                float mils = CurrentDeflectionMils;

                string qualShort = modelQuality == ModelQualityMode.High_Detail ? "고사양" : "저사양";
                _cachedMiniHudStr =
                    $"<b><color=#FFD166>고각 {CurrentPitch:+0.0;-0.0;0.0}° (사각 {CurrentPitchMils:0}밀)</color></b>  |  " +
                    $"<b><color=#FFD166>선회 {CurrentYaw:+0.0;-0.0;0.0}°</color></b>  |  " +
                    $"<b><color=#90E0EF>편각 {mils:0}밀</color></b>  |  " +
                    $"{chargeZone}호 · {fuzeShort} · {loadShort} · {qualShort}   " +
                    "<color=#A8B5A2>[F9]품질 [Tab]사표 [F11]교범 [F12]숨김</color>";
            }

            Rect mini = new Rect(16f, 16f, 790f, 34f);
            GUI.DrawTexture(new Rect(mini.x - 1f, mini.y - 1f, mini.width + 2f, mini.height + 2f), _hudBorderTex);
            GUI.DrawTexture(mini, _hudBgTex);
            GUI.Label(mini, _cachedMiniHudStr, _miniHudStyle);
        }

        private void DrawFullLeftHud()
        {
            const float boxW = 590f;
            // Rebuild heavy rich-text HUD block at 10Hz on Layout pass only (eliminates ~92% of OnGUI string GC allocs!)
            if (string.IsNullOrEmpty(_cachedFullHudStr) || (Event.current.type == EventType.Layout && Time.unscaledTime - _lastFullHudRefresh >= 0.10f))
            {
                _lastFullHudRefresh = Time.unscaledTime;

                string breechText = BreechOpen01 > 0.5f
                    ? "<color=#FFD166>OPEN (개방)</color>"
                    : "<color=#90EE90>CLOSED (폐쇄)</color>";
                string chamberText = IsUnloading
                    ? "<color=#90E0EF>UNLOADING (포구 퇴탄봉 배출 중...)</color>"
                    : IsLoaded
                        ? "<color=#7CFC00>LOADED 105mm HE (장전 완료 · [Y] 퇴탄)</color>"
                        : HasSpentCasing
                            ? "<color=#FFB703>SPENT CASING (탄피 잔류 - B/R 배출)</color>"
                            : "<color=#FF6B6B>EMPTY (공약실 - R키 재장전)</color>";

                string modeText = ballisticMode == BallisticScaleMode.RealWorld11km
                    ? "<color=#FF9F1C><b>실전 11.3km 탄도 (198~472 m/s)</b></color>"
                    : "<color=#90E0EF><b>축소 사격장 (60~500m 테스트)</b></color>";
                string fuzeText = $"<color=#FFD166>{M101Ballistics.GetFuzeKoreanName(fuzeType)}</color>";
                string followText = autoFollowFiredShell ? "<color=#7CFC00>ON</color>" : "<color=#ADB5BD>OFF</color>";

                string shieldText = shieldMode == GunShieldMode.NewRivetedTM91325 ? "광폭 리벳 강판 (M101A1)"
                                  : shieldMode == GunShieldMode.OriginalVarcoIntact ? "원본 VARCO 4K"
                                  : "포방패 제거 (Shieldless)";

                string trailText = trailFold01 > 0.95f ? "<color=#FFD166>견인 접힘 (TRAVEL)</color>"
                                 : trailFold01 < 0.05f ? "<color=#90EE90>방열 전개 (FIRING V)</color>"
                                 : $"<color=#FFD166>변환 중 ({trailFold01 * 100f:0}%)</color>";

                string doorText = sightDoor01 > 0.85f ? "<color=#7CFC00>개방 (OPEN)</color>"
                                : sightDoor01 < 0.15f ? "<color=#FFD166>폐쇄 (CLOSED)</color>"
                                : $"<color=#FFD166>개폐 중 ({sightDoor01 * 100f:0}%)</color>";
                string postsText = aimingPosts01 > 0.85f ? "<color=#7CFC00>설치됨 (3200밀 좌후방)</color>"
                                 : aimingPosts01 < 0.15f ? "<color=#FFD166>미설치 (철수)</color>"
                                 : $"<color=#FFD166>설치/철수 중 ({aimingPosts01 * 100f:0}%)</color>";
                float mils = CurrentDeflectionMils;
                float deltaMils = Mathf.DeltaAngle(AimingPostAzimuthDeg, CurrentSightAzimuth) * (6400f / 360f);
                string deltaStr = Mathf.Abs(deltaMils) < 0.5f ? "기준 3200 · 좌후방" : (deltaMils > 0f ? $"좌가 +{deltaMils:0}" : $"우감 {deltaMils:0}");

                string qualText = modelQuality == ModelQualityMode.High_Detail
                    ? $"<color=#7CFC00><b>고사양 (화포 {ActiveHowitzerTriangles / 1000f:0.1}K · 1단계)</b></color>"
                    : $"<color=#90E0EF><b>저사양 (화포 {ActiveHowitzerTriangles / 1000f:0.1}K · 2단계 경량)</b></color>";

                _cachedFullHudStr =
                    "<size=17><b><color=#E9D8A6>U.S. M101A1 / KM101A1 105mm 견인곡사포 시뮬레이터</color></b></size>\n" +
                    $"탄도 모드 [M]: {modeText}   |   품질 [F9]: {qualText}\n" +
                    $"장약 [1~7]: <b><color=#FFD166>{chargeZone}호 ({muzzleVelocity:0} m/s · 마하 {muzzleVelocity / 343f:0.00})</color></b>   |   신관 [U]: {fuzeText}\n" +
                    $"포신 선회 (Yaw): <b><color=#FFD166>{CurrentYaw:+0.0;-0.0;0.0}°</color></b>   |   고각: <b><color=#FFD166>{CurrentPitch:+0.0;-0.0;0.0}° (사각 {CurrentPitchMils:0} 밀)</color></b>\n" +
                    $"RK4 예상 탄착: <b><color=#90E0EF>~{_cachedLiveRangeM:0} m (비행 {_cachedLiveFlightT:F1}초)</color></b>   |   탄두추적 [V]: {followText}\n" +
                    $"방향포경 [Q/E]: <b><color=#FFD166>편각 {mils:0} 밀 ({deltaStr})</color></b>   |   조준창 [O]: {doorText}\n" +
                    $"가신 [T]: {trailText}   |   겨냥대 [P]: {postsText}\n" +
                    "<size=12><color=#B7C4B1>  ↳ 겨냥대 2개: 좌후방 202.5° · 1:2 간격(18m/36m, 실전 50m/100m) — 반동 변위 감지·등분 보정</color></size>\n" +
                    $"포방패 [G]: <color=#D8E2DC>{shieldText}</color>   |   폐쇄기: {breechText}   |   약실: {chamberText}\n" +
                    "<size=12><color=#B7C4B1>  ↳ 실전 퇴탄 [Y]: 고각 0°~+5°(0~89밀) 수평 자세에서만 가능 — 포구 퇴탄봉으로 강선에 물린 실탄을 밀어 배출</color></size>\n" +
                    "<color=#7D8570>━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━</color>\n" +
                    "<color=#90E0EF><b>[W/S·A/D]</b></color> 정밀 조준(<color=#FFD166>Shift 고속</color>)   <color=#90E0EF><b>[1~7]</b></color> 장약   <color=#90E0EF><b>[U]</b></color> 신관   <color=#90E0EF><b>[M]</b></color> 11km/사격장   <color=#7CFC00><b>[F9]</b></color> 고/저사양\n" +
                    "<color=#90E0EF><b>[Space]</b></color> 격발   <color=#90E0EF><b>[R]</b></color> 장전   <color=#FFD166><b>[Y]</b></color> 퇴탄(퇴탄봉)   <color=#90E0EF><b>[B]</b></color> 폐쇄기   <color=#90E0EF><b>[O]</b></color> 조준창   <color=#90E0EF><b>[Q/E]</b></color> 방향포경   <color=#FFD166><b>[P]</b></color> 겨냥대\n" +
                    "<color=#90E0EF><b>[C]</b></color> 5종 시점   <color=#FFD166><b>[X]</b></color> 직사 1인칭   <color=#FFD166><b>[K]</b></color> 포탄 추적   <color=#90E0EF><b>[V]</b></color> 자동 추적   <color=#FFD166><b>[Z]</b></color> 슬로우모션   <color=#90E0EF><b>[Tab]</b></color> 사표   <color=#7CFC00><b>[F11]</b></color> 교범   <color=#FFD166><b>[F12]</b></color> HUD\n" +
                    "<color=#B7C4B1>[우클릭] 회전 · [휠드래그] 이동 · [휠] 줌/조준경 배율 · [F] 카메라 리셋</color>";

                _hudMeasureContent.text = _cachedFullHudStr;
                _cachedFullHudHeight = Mathf.Max(340f, _hudTextStyle.CalcHeight(_hudMeasureContent, boxW) + 10f);
            }

            Rect outer = new Rect(16f, 16f, boxW, _cachedFullHudHeight);
            Rect borderRect = new Rect(outer.x - 2f, outer.y - 2f, outer.width + 4f, outer.height + 4f);

            GUI.DrawTexture(borderRect, _hudBorderTex);
            GUI.DrawTexture(outer, _hudBgTex);
            GUI.Label(outer, _cachedFullHudStr, _hudTextStyle);
        }

        private void DrawFiringTablePanel(float uiScale)
        {
            if (_ftButtonStyle == null)
            {
                _ftButtonStyle = new GUIStyle(GUI.skin.button)
                {
                    fontSize = 13,
                    fontStyle = FontStyle.Bold
                };
                _ftButtonStyle.normal.textColor = new Color(0.98f, 0.96f, 0.88f);
            }
            if (_ftTextFieldStyle == null)
            {
                _ftTextFieldStyle = new GUIStyle(GUI.skin.textField)
                {
                    fontSize = 14,
                    fontStyle = FontStyle.Bold,
                    alignment = TextAnchor.MiddleRight
                };
                _ftTextFieldStyle.normal.textColor = new Color(1.0f, 0.85f, 0.35f);
                _ftTextFieldStyle.focused.textColor = Color.white;
            }

            float panelW = 382f;
            float panelH = 648f;
            float virtualW = Screen.width / uiScale;
            Rect r = new Rect(virtualW - panelW - 16f, 16f, panelW, panelH);
            GUI.DrawTexture(new Rect(r.x - 2f, r.y - 2f, r.width + 4f, r.height + 4f), _hudBorderTex);
            GUI.DrawTexture(r, _hudBgTex);

            float minR = ballisticMode == BallisticScaleMode.RealWorld11km ? 200f : 50f;
            float maxR = ballisticMode == BallisticScaleMode.RealWorld11km ? 11100f : 900f;
            _ftTargetRange = Mathf.Clamp(_ftTargetRange, minR, maxR);

            // Detect Enter/Escape commit or click outside text box before drawing
            bool commitInput = false;
            Event ev = Event.current;
            if (_isTypingRangeInput && ev != null)
            {
                if (ev.type == EventType.KeyDown && (ev.keyCode == KeyCode.Return || ev.keyCode == KeyCode.KeypadEnter))
                {
                    commitInput = true;
                    ev.Use();
                }
                else if (ev.type == EventType.KeyDown && ev.keyCode == KeyCode.Escape)
                {
                    _ftRangeInputStr = Mathf.RoundToInt(_ftTargetRange).ToString();
                    GUI.FocusControl(null);
                    _isTypingRangeInput = false;
                    ev.Use();
                }
                else if (ev.type == EventType.MouseDown && !r.Contains(ev.mousePosition))
                {
                    commitInput = true;
                }
            }

            GUILayout.BeginArea(new Rect(r.x + 12f, r.y + 10f, r.width - 24f, r.height - 20f));
            GUILayout.Label("<size=15><b><color=#E9D8A6>포병 사표 계산기 (Firing Table [Tab])</color></b></size>", _hudTextStyle);

            // Embedded Live Gun Laying Instrument Box (always visible even when [F12] Left HUD is hidden!)
            string ftFuzeShort = fuzeType == ArtilleryFuzeType.PointDetonating_PD ? "PD"
                               : fuzeType == ArtilleryFuzeType.Delay_005s ? "DELAY" : "VT";
            string ftLoadShort = IsLoaded ? "<color=#7CFC00>장전됨</color>" : (HasSpentCasing ? "<color=#FF9F1C>빈탄피</color>" : "<color=#FF6B6B>비어있음</color>");
            float ftDeflMils = CurrentDeflectionMils;
            float ftDeltaMils = Mathf.DeltaAngle(AimingPostAzimuthDeg, CurrentSightAzimuth) * (6400f / 360f);
            string ftLars = Mathf.Abs(ftDeltaMils) < 0.5f ? "기준" : (ftDeltaMils > 0f ? $"좌가+{ftDeltaMils:0}" : $"우감{ftDeltaMils:0}");
            string liveGauge =
                $"<color=#A8B5A2>[현재 제원]</color> <b><color=#FFD166>고각 {CurrentPitch:+0.0;-0.0;0.0}° (사각 {CurrentPitchMils:0}밀)</color></b>\n" +
                $"선회 <b><color=#FFD166>{CurrentYaw:+0.0;-0.0;0.0}°</color></b> | 편각 <b><color=#90E0EF>{ftDeflMils:0}밀({ftLars})</color></b> | {chargeZone}호·{ftFuzeShort}·{ftLoadShort}";
            GUILayout.Label(liveGauge, _ftGaugeStyle);
            GUILayout.Space(4f);

            // Direct numeric distance input row + instant commit button
            GUILayout.BeginHorizontal();
            GUILayout.Label("목표 거리:", _hudTextStyle, GUILayout.Width(74f));
            GUI.SetNextControlName("FT_RangeInput");
            string edited = GUILayout.TextField(_ftRangeInputStr, 5, _ftTextFieldStyle, GUILayout.Width(86f), GUILayout.Height(24f));
            if (edited != _ftRangeInputStr)
            {
                // Keep digits only
                System.Text.StringBuilder sb = new System.Text.StringBuilder(edited.Length);
                for (int i = 0; i < edited.Length; i++)
                {
                    if (char.IsDigit(edited[i])) sb.Append(edited[i]);
                }
                _ftRangeInputStr = sb.ToString();
                if (float.TryParse(_ftRangeInputStr, out float parsedLive) && parsedLive >= minR && parsedLive <= maxR)
                {
                    _ftTargetRange = parsedLive;
                }
            }
            GUILayout.Label($"m <color=#A8B5A2>({minR:0}~{maxR:0})</color>", _hudTextStyle, GUILayout.Width(96f));
            if (GUILayout.Button("적용", _ftButtonStyle, GUILayout.Height(24f)))
            {
                commitInput = true;
            }
            GUILayout.EndHorizontal();

            if (commitInput)
            {
                if (float.TryParse(_ftRangeInputStr, out float parsed))
                {
                    _ftTargetRange = Mathf.Clamp(parsed, minR, maxR);
                }
                _ftRangeInputStr = Mathf.RoundToInt(_ftTargetRange).ToString();
                GUI.FocusControl(null);
            }

            _isTypingRangeInput = GUI.GetNameOfFocusedControl() == "FT_RangeInput";
            if (!_isTypingRangeInput)
            {
                string synced = Mathf.RoundToInt(_ftTargetRange).ToString();
                if (_ftRangeInputStr != synced) _ftRangeInputStr = synced;
            }

            float prevSlider = _ftTargetRange;
            _ftTargetRange = GUILayout.HorizontalSlider(_ftTargetRange, minR, maxR);
            if (Mathf.Abs(_ftTargetRange - prevSlider) > 0.01f)
            {
                _ftRangeInputStr = Mathf.RoundToInt(_ftTargetRange).ToString();
                GUI.FocusControl(null);
                _isTypingRangeInput = false;
            }

            // Quick target zone preset buttons
            GUILayout.BeginHorizontal();
            float[] presets = ballisticMode == BallisticScaleMode.RealWorld11km
                ? new[] { 1500f, 3500f, 5500f, 8000f, 10500f }
                : new[] { 60f, 120f, 200f, 320f };
            foreach (float p in presets)
            {
                string lbl = p >= 1000f ? $"{p / 1000f:0.#}km" : $"{p:0}m";
                if (GUILayout.Button(lbl, _ftButtonStyle, GUILayout.Height(24f)))
                {
                    _ftTargetRange = p;
                    _ftRangeInputStr = Mathf.RoundToInt(p).ToString();
                    GUI.FocusControl(null);
                    _isTypingRangeInput = false;
                }
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button(_ftHighAngle ? "탄도: 고각(45~65°)" : "탄도: 저각(1~45°)", _ftButtonStyle, GUILayout.Height(24f)))
            {
                _ftHighAngle = !_ftHighAngle;
            }
            if (GUILayout.Button(ballisticMode == BallisticScaleMode.RealWorld11km ? "모드: 실전 11km" : "모드: 사격장", _ftButtonStyle, GUILayout.Height(24f)))
            {
                ballisticMode = ballisticMode == BallisticScaleMode.RealWorld11km
                    ? BallisticScaleMode.CompactRange
                    : BallisticScaleMode.RealWorld11km;
                _ftTargetRange = ballisticMode == BallisticScaleMode.RealWorld11km ? 3500f : 200f;
                _ftRangeInputStr = Mathf.RoundToInt(_ftTargetRange).ToString();
                GUI.FocusControl(null);
                _isTypingRangeInput = false;
            }
            GUILayout.EndHorizontal();

            if (Mathf.Abs(_ftTargetRange - _cachedFtRange) > 0.05f
                || ballisticMode != _cachedFtMode
                || _ftHighAngle != _cachedFtHighAngle
                || (windVelocity - _cachedFtWind).sqrMagnitude > 0.0001f)
            {
                _cachedFtRange = _ftTargetRange;
                _cachedFtMode = ballisticMode;
                _cachedFtHighAngle = _ftHighAngle;
                _cachedFtWind = windVelocity;
                _cachedFtSol = M101Ballistics.SolveForTargetRange(_ftTargetRange, ballisticMode, windVelocity, _ftHighAngle);
            }
            FiringSolution sol = _cachedFtSol;
            if (sol.valid)
            {
                float solMils = sol.pitchDegrees * (6400f / 360f);
                float pitchDiff = sol.pitchDegrees - CurrentPitch;
                string matchTag = Mathf.Abs(pitchDiff) <= 0.30f
                    ? "<color=#7CFC00><b>✓ 고각 일치</b></color>"
                    : (pitchDiff > 0f ? $"<color=#FFD166>▲ +{pitchDiff:F1}° 올림</color>" : $"<color=#90E0EF>▼ {pitchDiff:F1}° 내림</color>");

                string solText =
                    $"추천 장약: <b><color=#7CFC00>{sol.recommendedCharge}호 ({M101Ballistics.GetMuzzleVelocity(ballisticMode, sol.recommendedCharge):0} m/s)</color></b>   |   비행: <b><color=#90E0EF>{sol.flightTimeSeconds:F1}초</color></b>\n" +
                    $"필요 고각: <b><color=#FFD166>{sol.pitchDegrees:F2}° (사각 {solMils:0}밀)</color></b>  {matchTag}\n" +
                    $"최대 고도: {sol.apexHeightMeters:0} m   |   탄속: {sol.impactSpeedMps:0} m/s";
                GUILayout.Label(solText, _hudTextStyle);

                if (tutorialLocksAutoAim)
                {
                    GUILayout.Label("<color=#FF9F1C><b>🔒 실전 검정 모드: 수동으로 장약·사각을 맞추세요!</b></color>", _hudTextStyle);
                }
                else if (GUILayout.Button("▶ 장약 & 고각 자동 조준 적용", _ftButtonStyle, GUILayout.Height(30f)))
                {
                    chargeZone = sol.recommendedCharge;
                    _autoAimTargetPitch = Mathf.Clamp(sol.pitchDegrees, minPitch, maxPitch);
                    PlayClank();
                }
            }
            else
            {
                GUILayout.Label("<color=#FF6B6B>현재 탄도/모드에서 사거리 초과 (저각 또는 실전 모드 전환)</color>", _hudTextStyle);
            }

            GUILayout.Space(4f);
            GUILayout.Label($"<color=#E9D8A6><b>[최근 탄착]</b></color>\n<color=#FFFFFF>{M101Projectile.LastImpactSummary}</color>", _ftGaugeStyle);

            GUILayout.Space(4f);
            GUILayout.BeginHorizontal();
            M101OrbitCamera orb = GetCachedOrbitCamera();
            bool inDirect = orb != null && orb.currentMode == M101OrbitCamera.CamMode.ElbowDirectSight;
            bool inShellCam = orb != null && orb.currentMode == M101OrbitCamera.CamMode.ShellFollow;
            if (GUILayout.Button(inDirect ? "◀ 직사 종료 [X]" : "▶ 직사 1인칭 [X]", _ftButtonStyle, GUILayout.Height(26f)))
            {
                if (orb != null) orb.ToggleDirectSightMode();
            }
            if (GUILayout.Button(inShellCam ? "◀ 포로 복귀 [K]" : "▶ 포탄 추적 [K]", _ftButtonStyle, GUILayout.Height(26f)))
            {
                if (orb != null) orb.ToggleShellFollowMode();
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button(autoFollowFiredShell ? "자동추적 [V]: ON" : "자동추적 [V]: OFF", _ftButtonStyle, GUILayout.Height(25f)))
            {
                autoFollowFiredShell = !autoFollowFiredShell;
                PlayClank();
            }
            if (GUILayout.Button(showShellTrail ? "포탄 꼬리: ON" : "포탄 꼬리: OFF", _ftButtonStyle, GUILayout.Height(25f)))
            {
                showShellTrail = !showShellTrail;
                // Immediately toggle trail on any shell currently in mid-air too!
                if (M101Projectile.ActiveTrackedShell != null)
                {
                    TrailRenderer activeTr = M101Projectile.ActiveTrackedShell.GetComponent<TrailRenderer>();
                    if (activeTr != null)
                    {
                        activeTr.emitting = showShellTrail;
                        activeTr.enabled = showShellTrail;
                    }
                }
                PlayClank();
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button(isAimingPostsPlanted ? "겨냥대 [P]: 설치됨" : "겨냥대 [P]: 철수됨", _ftButtonStyle, GUILayout.Height(25f)))
            {
                isAimingPostsPlanted = !isAimingPostsPlanted;
                PlayClank();
            }
            if (GUILayout.Button("🎯 목표지점 적 진지 생성", _ftButtonStyle, GUILayout.Height(25f)))
            {
                M101TutorialManager tut = GetComponent<M101TutorialManager>();
                if (tut != null)
                {
                    tut.SpawnFreeFireTargetAt(_ftTargetRange, CurrentYaw);
                    PlayClank();
                }
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            string unloadBtnLbl = IsUnloading
                ? "퇴탄 진행 중..."
                : (IsLoaded && !IsPitchValidForUnload)
                    ? "⏏ 퇴탄 [Y] (0°~+5° 필요)"
                    : "⏏ 실전 퇴탄 [Y] (퇴탄봉)";
            if (GUILayout.Button(unloadBtnLbl, _ftButtonStyle, GUILayout.Height(25f)))
            {
                TryUnloadWithRammer();
            }
            if (GUILayout.Button("📻 [F11] 포병 교범", _ftButtonStyle, GUILayout.Height(25f), GUILayout.Width(138f)))
            {
                M101TutorialManager tut = GetComponent<M101TutorialManager>();
                if (tut != null) tut.ToggleTutorial();
            }
            GUILayout.EndHorizontal();

            GUILayout.EndArea();
        }

        private void UpdateAimingPostsVisual()
        {
            if (_aimingPostNear == null || _aimingPostFar == null) BindAimingPosts();
            bool visible = aimingPosts01 > 0.01f;
            float liftY = Mathf.Lerp(1.85f, 0f, Mathf.SmoothStep(0f, 1f, aimingPosts01));
            if (_aimingPostNear != null)
            {
                if (_aimingPostNear.gameObject.activeSelf != visible) _aimingPostNear.gameObject.SetActive(visible);
                if (visible) _aimingPostNear.position = _aimingPostNearBasePos + Vector3.up * liftY;
            }
            if (_aimingPostFar != null)
            {
                if (_aimingPostFar.gameObject.activeSelf != visible) _aimingPostFar.gameObject.SetActive(visible);
                if (visible) _aimingPostFar.position = _aimingPostFarBasePos + Vector3.up * liftY;
            }
        }

        private static Transform FindDeepChild(Transform parent, string targetName)
        {
            foreach (Transform child in parent)
            {
                if (child.name == targetName) return child;
                Transform found = FindDeepChild(child, targetName);
                if (found != null) return found;
            }
            return null;
        }
    }
}
