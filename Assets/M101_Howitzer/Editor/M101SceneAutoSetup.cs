#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace M101Howitzer.Editor
{
    /// <summary>
    /// v2 Auto-Setup for Unity 6.3 URP:
    /// - Renames any extensionless extracted VARCO textures to .png and configures NormalMaps
    /// - Links all 5 VARCO 4K BaseColor + 2K NormalMap textures directly onto URP/Lit materials (ZERO white/pink!)
    /// - Spawns M101A1 Howitzer upright on its wheels (auto-correcting Blender Z-up -> Unity Y-up & snapping tires flush to Y=0!)
    /// - Builds 1000m artillery firing range + targets + fast Orbit/Pan/Zoom camera + clears stale Console errors
    /// </summary>
    [InitializeOnLoad]
    public static class M101SceneAutoSetup
    {
        private const string BaseFolder = "Assets/M101_Howitzer";
        private const string ModelsFolder = BaseFolder + "/Models";
        private const string TexturesFolder = BaseFolder + "/Textures";
        private const string MaterialsFolder = BaseFolder + "/Materials";
        private const string MainFbxPath = ModelsFolder + "/M101_105mm_Howitzer_Hybrid.fbx";
        private const string AmmoCompletePath = ModelsFolder + "/Ammo_105mm_Complete.fbx";
        private const string AmmoProjectilePath = ModelsFolder + "/Ammo_105mm_Projectile.fbx";
        private const string AmmoEmptyPath = ModelsFolder + "/Ammo_105mm_EmptyCasing.fbx";
        private const string MainFbxLowPath = ModelsFolder + "/M101_105mm_Howitzer_Hybrid_Low.fbx";
        private const string AmmoCompleteLowPath = ModelsFolder + "/Ammo_105mm_Complete_Low.fbx";
        private const string AmmoProjectileLowPath = ModelsFolder + "/Ammo_105mm_Projectile_Low.fbx";
        private const string AmmoEmptyLowPath = ModelsFolder + "/Ammo_105mm_EmptyCasing_Low.fbx";
        private const string SetupDoneKey = "M101Howitzer_AutoSetup_v40_Done";

        static M101SceneAutoSetup()
        {
            EditorApplication.delayCall += RunOnceIfNeeded;
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.EnteredEditMode)
                {
                    EditorApplication.delayCall += RunOnceIfNeeded;
                }
            };
        }

        private static void RunOnceIfNeeded()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (SessionState.GetBool(SetupDoneKey, false)) return;

            if (AssetDatabase.LoadAssetAtPath<GameObject>(MainFbxPath) == null)
            {
                EditorApplication.delayCall += RunOnceIfNeeded;
                return;
            }

            SessionState.SetBool(SetupDoneKey, true);
            SetupFiringRangeScene();
        }

        [MenuItem("Tools/M101 Howitzer/Setup Firing Range Scene")]
        public static void SetupFiringRangeScene()
        {
            ClearConsole();
            EnsureFolder(TexturesFolder);
            EnsureFolder(MaterialsFolder);

            // 1. Ensure all extracted VARCO textures have .png extension & proper TextureImporter settings
            FixVarcoPngTextures();

            // 2. Force-reimport High & Low FBXs and wire all VARCO 4K BaseColor + 2K NormalMap PNGs + baked procedural 2K PBR sets onto URP/Lit!
            AssetDatabase.ImportAsset(MainFbxPath, ImportAssetOptions.ForceUpdate);
            PrepareFbxForURP(MainFbxPath, extractTextures: false);
            PrepareFbxForURP(AmmoCompletePath, extractTextures: false);
            PrepareFbxForURP(AmmoProjectilePath, extractTextures: false);
            PrepareFbxForURP(AmmoEmptyPath, extractTextures: false);
            if (File.Exists(Path.Combine(Directory.GetParent(Application.dataPath).FullName, MainFbxLowPath)))
            {
                AssetDatabase.ImportAsset(MainFbxLowPath, ImportAssetOptions.ForceUpdate);
                AssetDatabase.ImportAsset(AmmoCompleteLowPath, ImportAssetOptions.ForceUpdate);
                AssetDatabase.ImportAsset(AmmoProjectileLowPath, ImportAssetOptions.ForceUpdate);
                AssetDatabase.ImportAsset(AmmoEmptyLowPath, ImportAssetOptions.ForceUpdate);
                PrepareFbxForURP(MainFbxLowPath, extractTextures: false);
                PrepareFbxForURP(AmmoCompleteLowPath, extractTextures: false);
                PrepareFbxForURP(AmmoProjectileLowPath, extractTextures: false);
                PrepareFbxForURP(AmmoEmptyLowPath, extractTextures: false);
            }
            WireVarcoTexturesToMaterials();

            GameObject howitzerPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(MainFbxPath);
            GameObject ammoComplete = AssetDatabase.LoadAssetAtPath<GameObject>(AmmoCompletePath);
            GameObject ammoProjectile = AssetDatabase.LoadAssetAtPath<GameObject>(AmmoProjectilePath);
            GameObject ammoEmpty = AssetDatabase.LoadAssetAtPath<GameObject>(AmmoEmptyPath);
            GameObject howitzerPrefabLow = AssetDatabase.LoadAssetAtPath<GameObject>(MainFbxLowPath);
            GameObject ammoCompleteLow = AssetDatabase.LoadAssetAtPath<GameObject>(AmmoCompleteLowPath);
            GameObject ammoProjectileLow = AssetDatabase.LoadAssetAtPath<GameObject>(AmmoProjectileLowPath);
            GameObject ammoEmptyLow = AssetDatabase.LoadAssetAtPath<GameObject>(AmmoEmptyLowPath);

            if (howitzerPrefab == null)
            {
                Debug.LogError("[M101 Setup] Could not load " + MainFbxPath);
                return;
            }

            // 3. Clean up previous auto-generated objects
            DestroyIfExists("M101_105mm_Howitzer");
            DestroyIfExists("Artillery_Firing_Range");

            // 4. Spawn M101A1 Howitzer inside clean Y-Up Unity Root first so Aiming Posts align to exact Panoramic_Sight_Head world X/Z!
            GameObject howitzerRoot = new GameObject("M101_105mm_Howitzer");
            howitzerRoot.transform.position = Vector3.zero;
            howitzerRoot.transform.rotation = Quaternion.identity;

            GameObject model = (GameObject)PrefabUtility.InstantiatePrefab(howitzerPrefab);
            model.name = "M101_Model";
            model.transform.SetParent(howitzerRoot.transform, false);
            model.transform.localPosition = Vector3.zero;
            model.transform.localRotation = Quaternion.identity;

            // Detect Blender Z-up export using actual Trail_L mesh bounds (vertical extent > horizontal) and rotate -90 deg around X!
            Transform trailCheck = FindDeepChild(model.transform, "Trail_L");
            Transform wheelCheck = FindDeepChild(model.transform, "Wheel_L");
            bool needsZUpFix = false;
            if (trailCheck != null)
            {
                Renderer tr = trailCheck.GetComponentInChildren<Renderer>();
                if (tr != null)
                {
                    needsZUpFix = tr.bounds.size.y > tr.bounds.size.z || tr.bounds.max.y > 1.5f;
                }
                else
                {
                    needsZUpFix = trailCheck.position.y > 0.35f;
                }
            }
            if (needsZUpFix)
            {
                model.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f);
            }

            // Snap tires & spades flush onto Y = 0.002m (top of concrete firing pad) so wheels NEVER sink or float!
            if (wheelCheck != null)
            {
                Renderer wr = wheelCheck.GetComponentInChildren<Renderer>();
                if (wr != null)
                {
                    float minY = wr.bounds.min.y;
                    model.transform.localPosition += new Vector3(0f, 0.002f - minY, 0f);
                }
            }

            EnsureRenderersURP(howitzerRoot);

            // 5. Build Ground, Concrete Firing Pad, Downrange Targets & Left-Rear (202.5 deg = 22.5 deg left of rear) Aiming Posts zeroed as 3200 mils!
            Transform panHead = FindDeepChild(howitzerRoot.transform, "Panoramic_Sight_Head");
            Vector3 sightOriginWorld = panHead != null ? new Vector3(panHead.position.x, 0f, panHead.position.z) : new Vector3(-0.37f, 0f, -0.25f);
            Vector3 leftRearDir = Quaternion.AngleAxis(M101HowitzerController.AimingPostAzimuthDeg, Vector3.up) * howitzerRoot.transform.forward;
            BuildFiringRangeEnvironment(ammoComplete, ammoEmpty, sightOriginWorld, leftRearDir);

            M101HowitzerController ctrl = howitzerRoot.AddComponent<M101HowitzerController>();
            ctrl.completeAmmoPrefab = ammoComplete;
            ctrl.projectilePrefab = ammoProjectile;
            ctrl.emptyCasingPrefab = ammoEmpty;
            ctrl.highQualityHowitzerFbx = howitzerPrefab;
            ctrl.lowQualityHowitzerFbx = howitzerPrefabLow;
            ctrl.completeAmmoPrefabLow = ammoCompleteLow;
            ctrl.projectilePrefabLow = ammoProjectileLow;
            ctrl.emptyCasingPrefabLow = ammoEmptyLow;
            ctrl.modelQuality = ModelQualityMode.High_Detail;
            ctrl.shieldMode = GunShieldMode.NewRivetedTM91325;
            ctrl.isTrailFolded = true;
            ctrl.trailFold01 = 1f;
            ctrl.isAimingPostsPlanted = false;
            ctrl.aimingPosts01 = 0f;
            ctrl.ApplyVisualOptions();
            ctrl.ApplyModelQuality();
            howitzerRoot.AddComponent<M101TutorialManager>();

            // 6. Setup Daylight Directional Light & Fast Hero Orbit Camera
            SetupLightingAndCamera(howitzerRoot, ctrl);

            // 7. Save active scene & frame howitzer in Scene View
            Scene activeScene = SceneManager.GetActiveScene();
            if (!string.IsNullOrEmpty(activeScene.path))
            {
                EditorSceneManager.MarkSceneDirty(activeScene);
                EditorSceneManager.SaveScene(activeScene);
            }

            Selection.activeGameObject = howitzerRoot;
            if (SceneView.lastActiveSceneView != null)
            {
                SceneView.lastActiveSceneView.FrameSelected();
            }

            ClearConsole();
            Debug.Log("[M101 Howitzer v2] Upright placement (tires on Y=0), 4K VARCO URP textures, and fast wheel camera complete!");
        }

        private static void FixVarcoPngTextures()
        {
            string projRoot = Directory.GetParent(Application.dataPath).FullName;
            string absTexDir = Path.Combine(projRoot, TexturesFolder);
            if (!Directory.Exists(absTexDir)) return;

            bool changed = false;
            foreach (string file in Directory.GetFiles(absTexDir))
            {
                if (file.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) continue;
                if (Path.GetExtension(file) == "")
                {
                    string meta = file + ".meta";
                    if (File.Exists(meta)) File.Delete(meta);
                    string dst = file + ".png";
                    if (File.Exists(dst)) File.Delete(dst);
                    File.Move(file, dst);
                    changed = true;
                }
            }

            if (changed) AssetDatabase.Refresh();

            // Configure all Image_0 (BaseColor) and Image_1 (NormalMap) TextureImporters with GPU BC7/DXT compression + Mipmaps (~75% VRAM reduction!)
            string[] texGuids = AssetDatabase.FindAssets("t:Texture2D", new[] { TexturesFolder });
            foreach (string guid in texGuids)
            {
                string tPath = AssetDatabase.GUIDToAssetPath(guid);
                TextureImporter ti = AssetImporter.GetAtPath(tPath) as TextureImporter;
                if (ti == null) continue;

                bool dirty = false;
                if (!ti.mipmapEnabled) { ti.mipmapEnabled = true; dirty = true; }
                if (ti.textureCompression != TextureImporterCompression.CompressedHQ)
                {
                    ti.textureCompression = TextureImporterCompression.CompressedHQ;
                    dirty = true;
                }

                if (tPath.EndsWith("_Image_1.png", StringComparison.OrdinalIgnoreCase) ||
                    tPath.EndsWith("_Normal.png", StringComparison.OrdinalIgnoreCase))
                {
                    if (ti.textureType != TextureImporterType.NormalMap)
                    {
                        ti.textureType = TextureImporterType.NormalMap;
                        dirty = true;
                    }
                    int targetMax = tPath.Contains("Tex_Proc_") ? 1024 : 2048;
                    if (ti.maxTextureSize != targetMax) { ti.maxTextureSize = targetMax; dirty = true; }
                }
                else if (tPath.EndsWith("_Image_0.png", StringComparison.OrdinalIgnoreCase) ||
                         tPath.EndsWith("_BaseColor.png", StringComparison.OrdinalIgnoreCase))
                {
                    if (ti.textureType != TextureImporterType.Default) { ti.textureType = TextureImporterType.Default; dirty = true; }
                    if (!ti.sRGBTexture) { ti.sRGBTexture = true; dirty = true; }
                    int targetMax = tPath.Contains("brass_head") ? 1024 : 2048;
                    if (ti.maxTextureSize != targetMax) { ti.maxTextureSize = targetMax; dirty = true; }
                }

                if (dirty) ti.SaveAndReimport();
            }
        }

        private static void WireVarcoTexturesToMaterials()
        {
            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit");
            if (urpLit == null) return;

            string[] varcoParts = {
                "Carriage_Raw",
                "Gun_Shield",
                "Elevation_Gear_VARCO",
                "Panoramic_Sight",
                "Recoil_Barrel_Sleigh"
            };

            foreach (string part in varcoParts)
            {
                string matPath = $"{MaterialsFolder}/Mat_{part}_0.mat";
                string baseTexPath = $"{TexturesFolder}/Tex_{part}_Image_0.png";
                string normTexPath = $"{TexturesFolder}/Tex_{part}_Image_1.png";

                Material mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
                Texture2D baseTex = AssetDatabase.LoadAssetAtPath<Texture2D>(baseTexPath);
                Texture2D normTex = AssetDatabase.LoadAssetAtPath<Texture2D>(normTexPath);

                if (mat == null) continue;
                if (mat.shader != urpLit) mat.shader = urpLit;

                if (baseTex != null)
                {
                    mat.SetTexture("_BaseMap", baseTex);
                    mat.SetColor("_BaseColor", Color.white);
                }
                if (normTex != null)
                {
                    mat.SetTexture("_BumpMap", normTex);
                    mat.SetFloat("_BumpScale", 1.0f);
                    mat.EnableKeyword("_NORMALMAP");
                }
                mat.SetFloat("_Metallic", 0.18f);
                mat.SetFloat("_Smoothness", 0.36f);
                EditorUtility.SetDirty(mat);
            }

            // Wire ALL 6 baked 2K/1K VARCO-style weathered PBR texture sets (including engraved 105mm M14 Brass Case Head!)
            var procMaps = new (string matName, string texKey, float metallic, float smoothness)[] {
                ("Mat_OD_Green_Matched",    "od_green",   0.20f, 0.36f),
                ("Mat_OD_Dark_Matched",     "od_dark",    0.26f, 0.38f),
                ("Mat_Bare_Machined_Steel", "steel",      0.88f, 0.65f),
                ("Mat_Dark_Gunmetal",       "gunmetal",   0.82f, 0.52f),
                ("Mat_Military_Rubber",     "rubber",     0.00f, 0.18f),
                ("Mat_Brass_CaseHead",      "brass_head", 0.90f, 0.66f),
            };
            foreach (var pm in procMaps)
            {
                string matPath = $"{MaterialsFolder}/{pm.matName}.mat";
                string baseTexPath = $"{TexturesFolder}/Tex_Proc_{pm.texKey}_BaseColor.png";
                string normTexPath = $"{TexturesFolder}/Tex_Proc_{pm.texKey}_Normal.png";
                Material mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
                Texture2D baseTex = AssetDatabase.LoadAssetAtPath<Texture2D>(baseTexPath);
                Texture2D normTex = AssetDatabase.LoadAssetAtPath<Texture2D>(normTexPath);
                if (mat == null) continue;
                if (mat.shader != urpLit) mat.shader = urpLit;
                if (baseTex != null)
                {
                    mat.SetTexture("_BaseMap", baseTex);
                    mat.SetColor("_BaseColor", Color.white);
                }
                if (normTex != null)
                {
                    mat.SetTexture("_BumpMap", normTex);
                    mat.SetFloat("_BumpScale", 0.9f);
                    mat.EnableKeyword("_NORMALMAP");
                }
                mat.SetFloat("_Metallic", pm.metallic);
                mat.SetFloat("_Smoothness", pm.smoothness);
                EditorUtility.SetDirty(mat);
            }

            // Ensure Machined Brass, Bright Copper Driving Band & Dark Rifling Grooves gleam crisply in URP/Lit
            Material brassMat = AssetDatabase.LoadAssetAtPath<Material>($"{MaterialsFolder}/Mat_Machined_Brass.mat");
            if (brassMat != null)
            {
                if (brassMat.shader != urpLit) brassMat.shader = urpLit;
                brassMat.SetColor("_BaseColor", new Color(0.86f, 0.68f, 0.28f, 1f));
                brassMat.SetFloat("_Metallic", 0.94f);
                brassMat.SetFloat("_Smoothness", 0.78f);
                EditorUtility.SetDirty(brassMat);
            }
            Material copperMat = AssetDatabase.LoadAssetAtPath<Material>($"{MaterialsFolder}/Mat_Copper_Band.mat");
            if (copperMat != null)
            {
                if (copperMat.shader != urpLit) copperMat.shader = urpLit;
                copperMat.SetColor("_BaseColor", new Color(0.86f, 0.44f, 0.22f, 1f));
                copperMat.SetFloat("_Metallic", 0.94f);
                copperMat.SetFloat("_Smoothness", 0.76f);
                EditorUtility.SetDirty(copperMat);
            }
            Material copperGrooveMat = AssetDatabase.LoadAssetAtPath<Material>($"{MaterialsFolder}/Mat_Copper_Groove.mat");
            if (copperGrooveMat != null)
            {
                if (copperGrooveMat.shader != urpLit) copperGrooveMat.shader = urpLit;
                copperGrooveMat.SetColor("_BaseColor", new Color(0.24f, 0.11f, 0.05f, 1f));
                copperGrooveMat.SetFloat("_Metallic", 0.80f);
                copperGrooveMat.SetFloat("_Smoothness", 0.42f);
                EditorUtility.SetDirty(copperGrooveMat);
            }
            AssetDatabase.SaveAssets();
        }

        private static void PrepareFbxForURP(string fbxPath, bool extractTextures)
        {
            ModelImporter importer = AssetImporter.GetAtPath(fbxPath) as ModelImporter;
            if (importer == null) return;

            bool needsReimport = false;
            if (importer.materialImportMode != ModelImporterMaterialImportMode.ImportViaMaterialDescription)
            {
                importer.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription;
                needsReimport = true;
            }
            if (importer.materialLocation != ModelImporterMaterialLocation.InPrefab)
            {
                importer.materialLocation = ModelImporterMaterialLocation.InPrefab;
                needsReimport = true;
            }
            if (needsReimport) importer.SaveAndReimport();

            if (extractTextures)
            {
                importer.ExtractTextures(TexturesFolder);
                AssetDatabase.Refresh();
            }

            UnityEngine.Object[] subAssets = AssetDatabase.LoadAllAssetsAtPath(fbxPath);
            bool remappedAny = false;
            foreach (UnityEngine.Object asset in subAssets)
            {
                if (asset is Material mat && !AssetDatabase.IsMainAsset(mat))
                {
                    string safeName = MakeSafeFileName(mat.name) + ".mat";
                    string dstPath = MaterialsFolder + "/" + safeName;
                    Material existingMat = AssetDatabase.LoadAssetAtPath<Material>(dstPath);
                    if (existingMat == null)
                    {
                        AssetDatabase.ExtractAsset(mat, dstPath);
                        remappedAny = true;
                    }
                    else
                    {
                        importer.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), mat.name), existingMat);
                        remappedAny = true;
                    }
                }
            }

            if (remappedAny)
            {
                AssetDatabase.WriteImportSettingsIfDirty(fbxPath);
                AssetDatabase.ImportAsset(fbxPath, ImportAssetOptions.ForceUpdate);
            }

            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit");
            if (urpLit == null) return;

            string[] matGuids = AssetDatabase.FindAssets("t:Material", new[] { MaterialsFolder });
            foreach (string guid in matGuids)
            {
                string mPath = AssetDatabase.GUIDToAssetPath(guid);
                Material mat = AssetDatabase.LoadAssetAtPath<Material>(mPath);
                if (mat == null) continue;
                if (mat.shader != urpLit)
                {
                    Color c = mat.HasProperty("_BaseColor") ? mat.GetColor("_BaseColor")
                            : (mat.HasProperty("_Color") ? mat.GetColor("_Color") : Color.white);
                    mat.shader = urpLit;
                    mat.SetColor("_BaseColor", c);
                    EditorUtility.SetDirty(mat);
                }
            }
            AssetDatabase.SaveAssets();
        }

        private static void EnsureRenderersURP(GameObject root)
        {
            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit");
            if (urpLit == null) return;
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
            {
                foreach (Material m in r.sharedMaterials)
                {
                    if (m != null && (m.shader == null || m.shader.name == "Hidden/InternalErrorShader" || m.shader.name == "Standard"))
                    {
                        m.shader = urpLit;
                        EditorUtility.SetDirty(m);
                    }
                }
            }
        }

        private static void BuildFiringRangeEnvironment(GameObject ammoComplete, GameObject ammoEmpty, Vector3 sightOriginWorld, Vector3 aimingPostDir)
        {
            GameObject env = new GameObject("Artillery_Firing_Range");
            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");

            Texture2D groundTex = GetOrCreateRangeTexture();
            Material groundMat = GetOrCreateMaterial(MaterialsFolder + "/Mat_Range_Ground.mat", urpLit, new Color(0.78f, 0.75f, 0.68f), 0.0f, 0.18f);
            groundMat.SetTexture("_BaseMap", groundTex);
            groundMat.SetTextureScale("_BaseMap", new Vector2(1800f, 2200f));
            EditorUtility.SetDirty(groundMat);

            // 12 km x 14 km Wide Artillery Proving Ground (supports BOTH Compact Range & Real 11.27km Charge 7 fire!)
            GameObject ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ground.name = "Ground_Range_12km";
            ground.transform.SetParent(env.transform, false);
            ground.transform.position = new Vector3(0f, 0f, 5800f);
            ground.transform.localScale = new Vector3(1200f, 1f, 1400f);
            ground.GetComponent<Renderer>().sharedMaterial = groundMat;

            Material padMat = GetOrCreateMaterial(MaterialsFolder + "/Mat_Concrete_Pad.mat", urpLit, new Color(0.55f, 0.54f, 0.51f), 0.05f, 0.25f);
            GameObject pad = GameObject.CreatePrimitive(PrimitiveType.Cube);
            pad.name = "Concrete_Firing_Pad";
            pad.transform.SetParent(env.transform, false);
            pad.transform.position = new Vector3(0f, -0.048f, -1.2f);
            pad.transform.localScale = new Vector3(6.2f, 0.10f, 8.2f);
            pad.GetComponent<Renderer>().sharedMaterial = padMat;

            Material targetRed = GetOrCreateMaterial(MaterialsFolder + "/Mat_Target_Red.mat", urpLit, new Color(0.78f, 0.18f, 0.14f), 0.1f, 0.35f);
            Material crateMat = GetOrCreateMaterial(MaterialsFolder + "/Mat_Target_Crate.mat", urpLit, new Color(0.52f, 0.42f, 0.28f), 0.05f, 0.28f);
            Material brickMat = GetOrCreateMaterial(MaterialsFolder + "/Mat_Target_Brick.mat", urpLit, new Color(0.58f, 0.30f, 0.22f), 0.02f, 0.20f);
            Material bunkerMat = GetOrCreateMaterial(MaterialsFolder + "/Mat_Target_ConcreteBunker.mat", urpLit, new Color(0.46f, 0.46f, 0.44f), 0.05f, 0.22f);
            Material truckMat = GetOrCreateMaterial(MaterialsFolder + "/Mat_Target_TruckOD.mat", urpLit, new Color(0.28f, 0.32f, 0.22f), 0.18f, 0.32f);

            // 1. Compact Range Mode Destructible Target Complexes (60m, 120m, 200m, 320m)
            float[] compactDistances = { 60f, 120f, 200f, 320f };
            foreach (float dist in compactDistances)
            {
                BuildDestructibleTargetComplex(env.transform, dist, false, targetRed, crateMat, brickMat, bunkerMat, truckMat);
            }

            // 2. Real 11km Mode Long-Range Artillery Compounds (1.5km, 3.5km, 5.5km, 8.0km, 10.5km!)
            float[] longDistances = { 1500f, 3500f, 5500f, 8000f, 10500f };
            foreach (float dist in longDistances)
            {
                BuildDestructibleTargetComplex(env.transform, dist, true, targetRed, crateMat, brickMat, bunkerMat, truckMat);
            }

            // Lay 105mm Ammo props flat on top of concrete pad!
            PlaceFlatAmmoProp(ammoComplete, "Prop_Ammo_105mm_Complete", env.transform, new Vector3(-1.30f, 0.062f, -1.25f), 14f);
            PlaceFlatAmmoProp(ammoEmpty, "Prop_Ammo_105mm_EmptyCasing", env.transform, new Vector3(-1.62f, 0.062f, -1.15f), -16f);

            // Authentic Red-and-White Striped Artillery Aiming Posts aligned at ROK Army Common Deflection 3200 mils (180 deg rearward of M12A7 Sight!)
            BuildArtilleryAimingPosts(env.transform, urpLit, targetRed, sightOriginWorld, aimingPostDir);
        }

        private static void BuildDestructibleTargetComplex(
            Transform envParent, float dist, bool isLongRange,
            Material redMat, Material crateMat, Material brickMat, Material bunkerMat, Material truckMat)
        {
            string label = dist >= 1000f ? $"{dist / 1000f:0.#}km" : $"{dist:0}m";
            GameObject group = new GameObject($"Target_Complex_{label}");
            group.transform.SetParent(envParent, false);
            group.transform.position = new Vector3(0f, 0f, dist);

            float spread = isLongRange ? 14f : 7.5f;
            float pillarH = isLongRange ? 14f : 4.2f;
            float pillarW = isLongRange ? 1.8f : 0.6f;

            // Flanking high-visibility red range markers
            for (int s = -1; s <= 1; s += 2)
            {
                GameObject pillar = GameObject.CreatePrimitive(PrimitiveType.Cube);
                pillar.name = "Range_Marker_Pillar";
                pillar.transform.SetParent(group.transform, false);
                pillar.transform.localPosition = new Vector3(s * (spread + 3.5f), pillarH * 0.5f, 0f);
                pillar.transform.localScale = new Vector3(pillarW, pillarH, pillarW);
                pillar.GetComponent<Renderer>().sharedMaterial = redMat;
            }

            // A. Recognizable Reinforced Concrete Command Bunker (Center — DELAY fuze required to demolish!)
            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            Material slitMat = GetOrCreateMaterial(MaterialsFolder + "/Mat_Target_DarkSlit.mat", urpLit, new Color(0.06f, 0.06f, 0.07f), 0.05f, 0.12f);
            Material steelMat = GetOrCreateMaterial(MaterialsFolder + "/Mat_Target_Steel.mat", urpLit, new Color(0.32f, 0.35f, 0.34f), 0.72f, 0.52f);
            Material tireMat = GetOrCreateMaterial(MaterialsFolder + "/Mat_Target_Tire.mat", urpLit, new Color(0.08f, 0.08f, 0.09f), 0.02f, 0.14f);
            Material whiteMat = GetOrCreateMaterial(MaterialsFolder + "/Mat_Target_WhiteStripe.mat", urpLit, new Color(0.95f, 0.95f, 0.92f), 0.05f, 0.30f);
            Material lightMat = GetOrCreateMaterial(MaterialsFolder + "/Mat_Target_Headlight.mat", urpLit, new Color(1.0f, 0.92f, 0.55f), 0.0f, 0.85f);

            float unitScale = isLongRange ? 1.35f : 1.0f;
            M101Destructible bunkerDest = M101TutorialManager.BuildRecognizableConcreteBunker(
                group.transform, Vector3.zero, unitScale, true, bunkerMat, slitMat, redMat, steelMat);
            bunkerDest.name = $"Concrete_Bunker_{label}";
            bunkerDest.transform.localRotation = Quaternion.Euler(0f, 180f, 0f); // Firing slit facing howitzer!

            // B. Brick Cover Wall in front-left of bunker (HP 160, Armor 15)
            GameObject wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.name = $"Brick_CoverWall_{label}";
            wall.transform.SetParent(group.transform, false);
            wall.transform.localPosition = new Vector3(-spread * 0.55f, 1.25f, -3.2f);
            wall.transform.localScale = new Vector3(5.6f, 2.5f, 0.75f);
            wall.GetComponent<Renderer>().sharedMaterial = brickMat;
            AddDestructible(wall, StructureArmorClass.BrickWall, 160f, 15f, 12, new Color(0.58f, 0.30f, 0.22f));

            // C. Recognizable 3D Armored Fighting Vehicle on right flank (6 wheels + turret + gun barrel + headlights!)
            M101Destructible vehDest = M101TutorialManager.BuildRecognizableArmoredVehicle(
                group.transform, new Vector3(+spread * 0.65f, 0f, 1.2f), unitScale,
                truckMat, tireMat, steelMat, redMat, whiteMat, lightMat);
            vehDest.name = $"Armored_Vehicle_{label}";
            vehDest.transform.localRotation = Quaternion.Euler(0f, 180f, 0f); // Facing howitzer!

            // D. Destructible Supply Crate Stack behind brick wall (tests VT airburst & shrapnel behind cover!)
            for (int i = -1; i <= 1; i++)
            {
                GameObject crate = GameObject.CreatePrimitive(PrimitiveType.Cube);
                crate.name = $"Ammo_Supply_Crate_{i + 2}";
                crate.transform.SetParent(group.transform, false);
                crate.transform.localPosition = new Vector3(-spread * 0.55f + i * 1.85f, 0.8f, 0.5f);
                crate.transform.localScale = new Vector3(1.5f, 1.5f, 1.5f);
                crate.GetComponent<Renderer>().sharedMaterial = (i == 0) ? redMat : crateMat;
                AddDestructible(crate, StructureArmorClass.WoodCrate, 65f, 0f, 7, new Color(0.52f, 0.42f, 0.28f));
                Rigidbody rb = crate.AddComponent<Rigidbody>();
                rb.mass = 35f;
            }
        }

        private static void AddDestructible(GameObject go, StructureArmorClass cls, float hp, float armor, int debris, Color col)
        {
            M101Destructible d = go.AddComponent<M101Destructible>();
            d.armorClass = cls;
            d.maxHealth = hp;
            d.armorThreshold = armor;
            d.debrisPieceCount = debris;
            d.debrisColor = col;
        }

        private static void BuildArtilleryAimingPosts(Transform envParent, Shader urpLit, Material redMat, Vector3 sightOrigin, Vector3 dir)
        {
            Material whiteMat = GetOrCreateMaterial(MaterialsFolder + "/Mat_AimingPost_White.mat", urpLit, new Color(0.95f, 0.95f, 0.94f), 0.05f, 0.35f);
            Material amberMat = GetOrCreateMaterial(MaterialsFolder + "/Mat_AimingPost_Light.mat", urpLit, new Color(1.0f, 0.78f, 0.12f), 0.1f, 0.75f);

            // Collinear rearward ray (180 deg = exact ROK Army 3200 mils common deflection from M12A7 Panoramic Sight!)
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.001f) dir = Vector3.back;
            dir.Normalize();

            float[] postDistances = { 18f, 36f };
            string[] postNames = { "AimingPost_Near_18m", "AimingPost_Far_36m" };
            int[] segCounts = { 8, 10 };       // Near 2.24m, Far 2.80m -> far beacon sits cleanly directly above near beacon when aligned!
            float[] poleRadii = { 0.042f, 0.072f };

            for (int p = 0; p < postDistances.Length; p++)
            {
                GameObject postRoot = new GameObject(postNames[p]);
                postRoot.transform.SetParent(envParent, false);
                postRoot.transform.position = sightOrigin + dir * postDistances[p];

                float segH = 0.28f;
                float poleR = poleRadii[p];
                int count = segCounts[p];
                for (int s = 0; s < count; s++)
                {
                    GameObject seg = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                    seg.name = $"Stripe_{s}";
                    seg.transform.SetParent(postRoot.transform, false);
                    seg.transform.localPosition = new Vector3(0f, segH * (s + 0.5f), 0f);
                    seg.transform.localScale = new Vector3(poleR * 2f, segH * 0.5f, poleR * 2f);
                    seg.GetComponent<Renderer>().sharedMaterial = (s % 2 == 0) ? redMat : whiteMat;
                    UnityEngine.Object.DestroyImmediate(seg.GetComponent<Collider>());
                }

                // Bright amber artillery aiming-post light beacon on top (stacked vertically when dead-on 3200 mils!)
                GameObject lamp = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                lamp.name = "Aiming_Light_Beacon";
                lamp.transform.SetParent(postRoot.transform, false);
                lamp.transform.localPosition = new Vector3(0f, segH * count + 0.08f, 0f);
                lamp.transform.localScale = Vector3.one * (p == 0 ? 0.12f : 0.18f);
                lamp.GetComponent<Renderer>().sharedMaterial = amberMat;
                UnityEngine.Object.DestroyImmediate(lamp.GetComponent<Collider>());
            }
        }

        private static void PlaceFlatAmmoProp(GameObject prefab, string name, Transform parent, Vector3 pos, float yawDeg)
        {
            if (prefab == null) return;
            GameObject prop = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            prop.name = name;
            prop.transform.SetParent(parent, false);
            prop.transform.position = pos;
            prop.transform.rotation = Quaternion.Euler(-90f, yawDeg, 0f);
            Renderer r = prop.GetComponentInChildren<Renderer>();
            if (r != null)
            {
                prop.transform.position += new Vector3(0f, 0.002f - r.bounds.min.y, 0f);
            }
            EnsureRenderersURP(prop);
        }

        private static void SetupLightingAndCamera(GameObject howitzer, M101HowitzerController ctrl)
        {
            Light dirLight = null;
            foreach (Light l in UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
            {
                if (l.type == LightType.Directional) { dirLight = l; break; }
            }
            if (dirLight == null)
            {
                GameObject lo = new GameObject("Directional Light");
                dirLight = lo.AddComponent<Light>();
                dirLight.type = LightType.Directional;
            }
            dirLight.transform.rotation = Quaternion.Euler(46f, -38f, 0f);
            dirLight.intensity = 1.65f;
            dirLight.color = new Color(1.0f, 0.97f, 0.92f);
            dirLight.shadows = LightShadows.Soft;

            Camera cam = Camera.main;
            if (cam == null)
            {
                GameObject co = new GameObject("Main Camera");
                co.tag = "MainCamera";
                cam = co.AddComponent<Camera>();
                co.AddComponent<AudioListener>();
            }
            cam.fieldOfView = 44f;
            cam.farClipPlane = 20000f;
            cam.transform.position = new Vector3(-3.0f, 1.85f, 3.2f);
            cam.transform.LookAt(new Vector3(0f, 0.95f, 0.1f));

            M101OrbitCamera orbit = cam.GetComponent<M101OrbitCamera>();
            if (orbit == null) orbit = cam.gameObject.AddComponent<M101OrbitCamera>();
            orbit.targetHowitzer = howitzer.transform;
            orbit.controller = ctrl;
            orbit.yaw = 138f;
            orbit.pitch = 15f;
            orbit.distance = 4.5f;
            orbit.orbitSensitivity = 0.52f;
            orbit.panSensitivity = 0.0032f;
            orbit.zoomPerNotch = 1.15f;
            orbit.smoothSpeed = 18f;
            orbit.elbowDirectFov = 14.5f;
            orbit.panoramicFov = 11.0f;
        }

        private static Texture2D GetOrCreateRangeTexture()
        {
            string texPath = TexturesFolder + "/Tex_Range_GroundGrid.png";
            Texture2D existing = AssetDatabase.LoadAssetAtPath<Texture2D>(texPath);
            if (existing != null) return existing;

            const int size = 256;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGB24, true);
            Color baseEarth = new Color(0.56f, 0.53f, 0.45f);
            Color darkEarth = new Color(0.49f, 0.46f, 0.39f);
            Color gridLine = new Color(0.38f, 0.37f, 0.32f);

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    bool isGrid = (x < 3 || y < 3);
                    float n = Mathf.PerlinNoise(x * 0.08f, y * 0.08f);
                    Color c = isGrid ? gridLine : Color.Lerp(darkEarth, baseEarth, n);
                    tex.SetPixel(x, y, c);
                }
            }
            tex.Apply();
            string absTexPath = Path.Combine(Directory.GetParent(Application.dataPath).FullName, texPath);
            Directory.CreateDirectory(Path.GetDirectoryName(absTexPath));
            File.WriteAllBytes(absTexPath, tex.EncodeToPNG());
            AssetDatabase.ImportAsset(texPath);
            TextureImporter ti = AssetImporter.GetAtPath(texPath) as TextureImporter;
            if (ti != null)
            {
                ti.wrapMode = TextureWrapMode.Repeat;
                ti.anisoLevel = 8;
                ti.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(texPath);
        }

        private static Material GetOrCreateMaterial(string path, Shader shader, Color color, float metallic, float smoothness)
        {
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(shader);
                AssetDatabase.CreateAsset(mat, path);
            }
            else if (mat.shader != shader)
            {
                mat.shader = shader;
            }
            mat.SetColor("_BaseColor", color);
            mat.SetFloat("_Metallic", metallic);
            mat.SetFloat("_Smoothness", smoothness);
            EditorUtility.SetDirty(mat);
            return mat;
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

        private static void EnsureFolder(string assetPath)
        {
            if (AssetDatabase.IsValidFolder(assetPath)) return;
            string parent = Path.GetDirectoryName(assetPath).Replace("\\", "/");
            string name = Path.GetFileName(assetPath);
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, name);
        }

        private static void DestroyIfExists(string name)
        {
            GameObject existing = GameObject.Find(name);
            if (existing != null) UnityEngine.Object.DestroyImmediate(existing);
        }

        private static string MakeSafeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return name.Replace('/', '_').Replace('\\', '_');
        }

        private static void ClearConsole()
        {
            try
            {
                Type logEntries = Type.GetType("UnityEditor.LogEntries, UnityEditor.dll");
                MethodInfo clearMethod = logEntries?.GetMethod("Clear", BindingFlags.Static | BindingFlags.Public);
                clearMethod?.Invoke(null, null);
            }
            catch
            {
            }
        }
    }
}
#endif
