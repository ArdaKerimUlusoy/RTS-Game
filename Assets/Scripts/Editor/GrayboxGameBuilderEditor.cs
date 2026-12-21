#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;
using Unity.AI.Navigation;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using RTS.Gameplay;
using RTS.Simulation;

namespace RTS.EditorTools
{
    /// <summary>
    /// V4 Sculpted 520m x 460m Matte Island Builder + Multi-Season Dynamic Water/Ice/Avalanche NavMesh:
    /// - ZERO ugly graybox slope cubes: 100% sculpted sheer basalt cliffs, ridged alpine walls, and narrow carved canyon passes!
    /// - True 12m Mountain Pass Chokepoints sealed wall-to-wall by Winter Avalanches
    /// - PhysicsColliders NavMeshSurface + OceanSubmersionVolume + RiverWaterVolume + Solid Walkable Winter Ice Colliders
    /// - Automated Multi-Season NavMesh Verification (Temperate Fords, Winter Avalanches & Ice, Drought Dry Riverbed)
    /// </summary>
    [InitializeOnLoad]
    public static class GrayboxGameBuilderEditor
    {
        private const string PrefabDir = "Assets/Prefabs/Graybox";
        private const string MatDir = "Assets/Prefabs/Graybox/Materials";
        private const string BuilderStampKey = "RTS_NomadicIsland_BuilderStamp_V4";
        private const string CurrentStamp = "V4_1_SheerCliffsCanyonsAndDynamicWaterNav";
        private const int TargetBuilderVersion = 4;

        // Massive 520m x 460m Island: X in [-260..260], Z in [-230..230], Y in [-4..20] (height scale = 24m)
        private const float TerrainOriginX = -260f;
        private const float TerrainOriginY = -4.0f;
        private const float TerrainOriginZ = -230f;
        private const float TerrainSizeX = 520f;
        private const float TerrainSizeY = 24.0f;
        private const float TerrainSizeZ = 460f;

        static GrayboxGameBuilderEditor()
        {
            EditorApplication.delayCall += AutoUpgradeIfNeeded;
            EditorSceneManager.sceneOpened += OnSceneOpened;
        }

        private static void OnSceneOpened(Scene scene, OpenSceneMode mode)
        {
            EditorApplication.delayCall += AutoUpgradeIfNeeded;
        }

        private static void AutoUpgradeIfNeeded()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
                return;

            string last = EditorPrefs.GetString(BuilderStampKey, "");
            IslandTerrainRuntime runtime = Object.FindFirstObjectByType<IslandTerrainRuntime>();
            bool outdatedScene = runtime == null || runtime.BuilderVersion < TargetBuilderVersion || Object.FindFirstObjectByType<RTSMatchManager>() == null;

            if (last != CurrentStamp || outdatedScene)
            {
                EditorPrefs.SetString(BuilderStampKey, CurrentStamp);
                Debug.Log("[RTS Island Builder V4] Sculpting Sheer Cliffs, Canyon Chokepoints, Dynamic Seasonal Water NavMesh & NGO Prefabs...");
                BuildCompleteGrayboxGame();
            }
        }

        [MenuItem("Tools/RTS/1. Build Complete Graybox Scene & NGO Prefabs")]
        public static void BuildCompleteGrayboxGame()
        {
            if (EditorApplication.isPlaying)
            {
                Debug.LogWarning("Stop Play Mode before rebuilding the Island Scene & NGO Prefabs.");
                return;
            }

            EnsureDirectories();

            // 100% Matte, Non-Shiny Materials (_SpecularHighlights OFF, _Smoothness = 0!)
            Material baseMatte = GetOrCreateMatteMaterial("M_MatteTeamBase", new Color(0.76f, 0.76f, 0.76f));
            Material darkTimber = GetOrCreateMatteMaterial("M_MatteDarkTimber", new Color(0.24f, 0.20f, 0.17f));
            Material oceanWater = GetOrCreateMatteMaterial("M_MatteOceanWater", new Color(0.11f, 0.36f, 0.54f));
            Material shallowWater = GetOrCreateMatteMaterial("M_MatteRiverWater", new Color(0.16f, 0.48f, 0.64f));
            Material winterIce = GetOrCreateMatteMaterial("M_MatteGlacialIce", new Color(0.72f, 0.86f, 0.94f));
            Material cliffRock = GetOrCreateMatteMaterial("M_MatteBasaltCliff", new Color(0.28f, 0.27f, 0.30f));
            Material stoneBridge = GetOrCreateMatteMaterial("M_MatteStoneBridge", new Color(0.45f, 0.41f, 0.36f));
            Material trunkMat = GetOrCreateMatteMaterial("M_MatteTreeTrunk", new Color(0.35f, 0.24f, 0.15f));
            Material foliageMat = GetOrCreateMatteMaterial("M_MattePineFoliage", new Color(0.20f, 0.43f, 0.22f));
            Material terrainMat = GetOrCreateMatteTerrainMaterial("M_MatteTerrainURP");
            Material unlitRingMat = GetOrCreateUnlitMaterial("M_UnlitIndicatorV3", new Color(0.28f, 0.88f, 0.98f));

            // 1. Build All 8 NGO Prefabs
            GameObject unitPrefab = CreateUnitPrefab(baseMatte, darkTimber, unlitRingMat);
            GameObject thPrefab = CreateBuildingPrefab("NGO_TownHall", BuildingType.TownHall, baseMatte, darkTimber, unlitRingMat);
            GameObject yurtPrefab = CreateBuildingPrefab("NGO_NomadYurt", BuildingType.NomadYurt, baseMatte, darkTimber, unlitRingMat);
            GameObject campPrefab = CreateBuildingPrefab("NGO_WarCamp", BuildingType.WarCamp, baseMatte, darkTimber, unlitRingMat);
            GameObject hearthPrefab = CreateBuildingPrefab("NGO_Hearth", BuildingType.Hearth, baseMatte, darkTimber, unlitRingMat);
            GameObject towerPrefab = CreateBuildingPrefab("NGO_Watchtower", BuildingType.Watchtower, baseMatte, darkTimber, unlitRingMat);
            GameObject nodePrefab = CreateResourceNodePrefab(baseMatte, darkTimber, trunkMat, foliageMat, cliffRock);
            GameObject subPrefab = CreateSubEventPrefab(baseMatte, unlitRingMat);

            // 2. Sculpt 513x513 Deep 520x460m Island TerrainData (Sheer Cliffs + Narrow Carved Mountain Pass Canyons!)
            TerrainData terrainData = CreateOrUpdateSculptedTerrainAsset();

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            // 3. Build Active Scene + Bake Multi-Season Verified NavMeshSurface!
            BuildSculptedIslandScene(
                terrainData, terrainMat, oceanWater, shallowWater, winterIce, cliffRock, stoneBridge, trunkMat, foliageMat,
                unitPrefab, thPrefab, yurtPrefab, campPrefab, hearthPrefab, towerPrefab, nodePrefab, subPrefab);

            // 4. KayKit art pass (trees, cliff rocks, mountain ridges) — visual only, after the NavMesh bake
            KayKitArtInstaller.DressActiveScene();

            EditorPrefs.SetString(BuilderStampKey, CurrentStamp);
            EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
            EditorSceneManager.SaveOpenScenes();
            Debug.Log("[RTS Island Builder V4] Sheer Cliffs + Carved Canyon Passes + Multi-Season Water/Ice/Avalanche NavMesh Ready!");
        }

        private static void EnsureDirectories()
        {
            if (!AssetDatabase.IsValidFolder("Assets/Prefabs"))
                AssetDatabase.CreateFolder("Assets", "Prefabs");
            if (!AssetDatabase.IsValidFolder(PrefabDir))
                AssetDatabase.CreateFolder("Assets/Prefabs", "Graybox");
            if (!AssetDatabase.IsValidFolder(MatDir))
                AssetDatabase.CreateFolder(PrefabDir, "Materials");
        }

        private static Material GetOrCreateMatteMaterial(string name, Color color)
        {
            string path = $"{MatDir}/{name}.mat";
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                Shader sh = Shader.Find("Universal Render Pipeline/Simple Lit");
                if (sh == null) sh = Shader.Find("Universal Render Pipeline/Lit");
                if (sh == null) sh = Shader.Find("Standard");
                mat = new Material(sh);
                AssetDatabase.CreateAsset(mat, path);
            }

            mat.color = color;
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.0f);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0.0f);
            if (mat.HasProperty("_SpecColor")) mat.SetColor("_SpecColor", Color.black);
            if (mat.HasProperty("_SpecularHighlights")) mat.SetFloat("_SpecularHighlights", 0.0f);
            if (mat.HasProperty("_EnvironmentReflections")) mat.SetFloat("_EnvironmentReflections", 0.0f);
            mat.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
            mat.EnableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
            mat.enableInstancing = true;
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Material GetOrCreateMatteTerrainMaterial(string name)
        {
            string path = $"{MatDir}/{name}.mat";
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            Shader sh = Shader.Find("Universal Render Pipeline/Terrain/Lit");
            if (sh == null) sh = Shader.Find("Nature/Terrain/Standard");
            if (mat == null)
            {
                mat = new Material(sh);
                AssetDatabase.CreateAsset(mat, path);
            }
            else
            {
                mat.shader = sh;
            }

            if (mat.HasProperty("_EnableHeightBlend")) mat.SetFloat("_EnableHeightBlend", 0f);
            if (mat.HasProperty("_SpecularHighlights")) mat.SetFloat("_SpecularHighlights", 0f);
            if (mat.HasProperty("_EnvironmentReflections")) mat.SetFloat("_EnvironmentReflections", 0f);
            mat.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
            mat.EnableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Material GetOrCreateUnlitMaterial(string name, Color color)
        {
            string path = $"{MatDir}/{name}.mat";
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                Shader sh = Shader.Find("Universal Render Pipeline/Unlit");
                if (sh == null) sh = Shader.Find("Sprites/Default");
                mat = new Material(sh);
                AssetDatabase.CreateAsset(mat, path);
            }
            mat.color = color;
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
            mat.enableInstancing = true;
            EditorUtility.SetDirty(mat);
            return mat;
        }

        // =====================================================================
        // V4 513x513 SCULPTED TERRAIN (SHEER CLIFFS + NARROW CANYON CHOKEPOINTS)
        // =====================================================================

        private static TerrainData CreateOrUpdateSculptedTerrainAsset()
        {
            string tdPath = $"{PrefabDir}/IslandTerrainDataV3.asset";
            TerrainData td = AssetDatabase.LoadAssetAtPath<TerrainData>(tdPath);
            if (td == null)
            {
                td = new TerrainData();
                AssetDatabase.CreateAsset(td, tdPath);
            }

            int res = 513;
            td.heightmapResolution = res;
            td.size = new Vector3(TerrainSizeX, TerrainSizeY, TerrainSizeZ);

            float[,] heights = new float[res, res];
            for (int iz = 0; iz < res; iz++)
            {
                float normZ = iz / (float)(res - 1);
                float wz = Mathf.Lerp(TerrainOriginZ, TerrainOriginZ + TerrainSizeZ, normZ);

                for (int ix = 0; ix < res; ix++)
                {
                    float normX = ix / (float)(res - 1);
                    float wx = Mathf.Lerp(TerrainOriginX, TerrainOriginX + TerrainSizeX, normX);

                    float worldY = EvaluateDeepIslandElevation(wx, wz);
                    heights[iz, ix] = Mathf.Clamp01((worldY - TerrainOriginY) / TerrainSizeY);
                }
            }
            td.SetHeights(0, 0, heights);

            // Alpha = 0.0f on every diffuse pixel prevents URP Terrain/Lit mirror glare!
            TerrainLayer sandLayer = GetOrCreateMatteTerrainLayer("TL_MatteSandV3", new Color(0.68f, 0.59f, 0.40f, 0f), new Color(0.60f, 0.51f, 0.34f, 0f));
            TerrainLayer grassLayer = GetOrCreateMatteTerrainLayer("TL_MatteGrassV3", new Color(0.26f, 0.44f, 0.22f, 0f), new Color(0.21f, 0.38f, 0.19f, 0f));
            TerrainLayer cliffLayer = GetOrCreateMatteTerrainLayer("TL_MatteCliffV3", new Color(0.27f, 0.26f, 0.29f, 0f), new Color(0.20f, 0.19f, 0.22f, 0f));
            TerrainLayer plateauLayer = GetOrCreateMatteTerrainLayer("TL_MatteHighlandV3", new Color(0.33f, 0.47f, 0.28f, 0f), new Color(0.28f, 0.41f, 0.24f, 0f));

            td.terrainLayers = new[] { sandLayer, grassLayer, cliffLayer, plateauLayer };
            td.alphamapResolution = 256;
            int aRes = td.alphamapResolution;
            float[,,] alpha = new float[aRes, aRes, 4];

            for (int az = 0; az < aRes; az++)
            {
                float v = az / (float)(aRes - 1);
                float wz = Mathf.Lerp(TerrainOriginZ, TerrainOriginZ + TerrainSizeZ, v);
                float absZ = Mathf.Abs(wz);

                for (int ax = 0; ax < aRes; ax++)
                {
                    float u = ax / (float)(aRes - 1);
                    float wx = Mathf.Lerp(TerrainOriginX, TerrainOriginX + TerrainSizeX, u);
                    float absX = Mathf.Abs(wx);

                    float worldY = td.GetInterpolatedHeight(u, v) + TerrainOriginY;
                    float steepness = td.GetSteepness(u, v);

                    float wSand = 0f, wGrass = 0f, wCliff = 0f, wPlateau = 0f;

                    // Crisp dark basalt rock on all steep cliff faces & high jagged alpine ridge crests
                    if (steepness > 24f || worldY > 11.6f)
                        wCliff = Mathf.Clamp01((steepness - 19f) / 13f + (worldY > 11.6f ? 0.92f : 0f));

                    // Highlight carved Mountain Pass roads, Shallow Fords, and Drought Ramps as sandy-ochre trails!
                    bool onPassTrail = Mathf.Abs(absX - 96f) < 5.2f && absZ >= 86f && absZ <= 125f;
                    bool onCoastalTrail = Mathf.Abs(absZ - 148f) < 4.8f && absX >= 152f && absX <= 179f;
                    bool onShallowFord = (Mathf.Abs(wz - 88f) < 6.5f || Mathf.Abs(wz + 88f) < 6.5f) && absX < 32f;

                    if (worldY < 1.95f)
                    {
                        wSand = 1.0f - wCliff * 0.65f;
                    }
                    else if (onPassTrail || onCoastalTrail || onShallowFord)
                    {
                        float rem = Mathf.Max(0f, 1.0f - wCliff);
                        wSand = rem * 0.68f;
                        wGrass = rem * 0.32f;
                    }
                    else if (worldY < 6.2f)
                    {
                        wGrass = 1.0f - wCliff;
                    }
                    else
                    {
                        wPlateau = 1.0f - wCliff;
                    }

                    float sum = wSand + wGrass + wCliff + wPlateau + 0.0001f;
                    alpha[az, ax, 0] = wSand / sum;
                    alpha[az, ax, 1] = wGrass / sum;
                    alpha[az, ax, 2] = wCliff / sum;
                    alpha[az, ax, 3] = wPlateau / sum;
                }
            }
            td.SetAlphamaps(0, 0, alpha);
            EditorUtility.SetDirty(td);
            return td;
        }

        private static float RidgedNoise(float x, float z)
        {
            float n1 = 1f - Mathf.Abs(Mathf.PerlinNoise(x * 0.055f + 3.1f, z * 0.055f + 7.4f) * 2f - 1f);
            float n2 = 1f - Mathf.Abs(Mathf.PerlinNoise(x * 0.13f + 11.7f, z * 0.13f + 4.9f) * 2f - 1f);
            return n1 * 0.7f + n2 * 0.3f;
        }

        private static float EvaluateDeepIslandElevation(float x, float z)
        {
            float absX = Mathf.Abs(x);
            float absZ = Mathf.Abs(z);

            // 1. Organic 520x460m Island Coastline + 4 Jutting Corner Shore Peninsulas
            float coastNoise = (Mathf.PerlinNoise(x * 0.014f + 5.2f, z * 0.014f + 9.7f) - 0.5f) * 0.11f;
            float baseEllipse = Mathf.Sqrt((x / 236f) * (x / 236f) + (z / 202f) * (z / 202f));
            float cornerDist = Mathf.Sqrt(Mathf.Pow((absX - 192f) / 48f, 2f) + Mathf.Pow((absZ - 138f) / 48f, 2f));
            float peninsulaBoost = SmoothStep(1.1f, 0.4f, cornerDist) * 0.22f;

            float radial = baseEllipse - peninsulaBoost + coastNoise;
            if (radial > 1.05f)
                return -3.4f; // Deep Ocean Floor

            // Outer Shore Shelf (Y = 1.0m)
            float shoreMask = SmoothStep(1.05f, 0.90f, radial);
            float h = Mathf.Lerp(-3.4f, IslandTerrainRuntime.OuterCoastY, shoreMask);

            // 2. Walkable Rise from Outer Shore (1.0m) into Wide Mid-Lowland Valleys (3.2m)
            float valleyMask = SmoothStep(168f, 138f, absX) * SmoothStep(115f, 102f, absZ);
            h = Mathf.Lerp(h, IslandTerrainRuntime.LowlandValleyY, valleyMask);

            // Gentle rolling micro-relief inside valleys + sculpted central valley rock knoll at (|X|~134, Z~0)
            h += (Mathf.PerlinNoise(x * 0.028f + 2.1f, z * 0.028f + 8.3f) - 0.5f) * 0.45f * valleyMask;
            float valleyKnoll = SmoothStep(19f, 9f, Mathf.Sqrt(Mathf.Pow(absX - 134f, 2f) + Mathf.Pow(z * 0.85f, 2f)));
            h += valleyKnoll * (8.5f + RidgedNoise(x, z) * 2.2f);

            // 3. Towering High Plateaus (|X| in 22..158, |Z| in 114..189) => Flat Playable Y = 8.4m
            // Sheer 65-degree cliff drop on all 4 sides (3.6m transition width -> >55 deg natural rock cliff!)
            float platX = SmoothStep(20.5f, 24.5f, absX) * SmoothStep(160.5f, 156.5f, absX);
            float platZ = SmoothStep(112.5f, 116.5f, absZ) * SmoothStep(191.5f, 187.0f, absZ);
            float platMask = platX * platZ;
            h = Mathf.Max(h, Mathf.Lerp(-2f, IslandTerrainRuntime.HighPlateauY, platMask));

            // 4. CONTINUOUS SCULPTED ALPINE MOUNTAIN RIDGE WALLS (|Z| ~ 113.5, |X| in 21..159)
            // Spans the ENTIRE Plateau-Valley border with ZERO side gaps, punctured ONLY by the 4 Narrow 12m Canyon Passes at |X| = 96!
            float distPassX = Mathf.Abs(absX - 96f);
            float passWallCut = SmoothStep(5.8f, 9.8f, distPassX); // 0 inside 11.6m canyon floor, 1.0 on canyon walls!
            float ridgeSpanX = SmoothStep(19.5f, 23.0f, absX) * SmoothStep(161.5f, 157.5f, absX);
            float ridgeBandZ = SmoothStep(9.0f, 3.2f, Mathf.Abs(absZ - 113.5f));
            float cragHeight = 6.2f + RidgedNoise(x, z) * 3.1f;

            // Extra towering Canyon Gate Crag Shoulders flanking left & right of each Mountain Pass!
            float gateShoulder = SmoothStep(6.8f, 10.5f, distPassX) * SmoothStep(21.0f, 13.0f, distPassX)
                               * SmoothStep(14.0f, 4.5f, Mathf.Abs(absZ - 109.0f));
            h += (ridgeBandZ * ridgeSpanX * cragHeight + gateShoulder * 3.2f) * passWallCut;

            // CARVED NARROW MOUNTAIN PASS CANYON ROAD (|X| = 96, |Z| in 85..125, 11.6m floor width, smooth ~8 deg grade!)
            if (distPassX < 9.5f && absZ >= 83f && absZ <= 127f)
            {
                float canyonFloorBlend = 1f - SmoothStep(5.4f, 8.8f, distPassX);
                float pt = SmoothStep(85f, 124f, absZ);
                float passRoadY = Mathf.Lerp(IslandTerrainRuntime.LowlandValleyY, IslandTerrainRuntime.HighPlateauY, pt);
                h = Mathf.Lerp(h, passRoadY, canyonFloorBlend);
            }

            // Narrow Outer Shore -> High Plateau Evacuation Trail (|Z| = 148, |X| in 151..180, 10m wide)
            float distCoastTrailZ = Mathf.Abs(absZ - 148f);
            if (distCoastTrailZ < 8.5f && absX >= 150f && absX <= 182f)
            {
                float trailBlend = 1f - SmoothStep(4.6f, 7.8f, distCoastTrailZ);
                float rt = 1f - SmoothStep(152f, 179f, absX);
                float rampY = Mathf.Lerp(IslandTerrainRuntime.OuterCoastY, IslandTerrainRuntime.HighPlateauY, rt);
                h = Mathf.Lerp(h, rampY, trailBlend);
            }

            // 5. Steep-Walled Winding Central River Gorge & Central Lake Basin (Floor Y = 0.35m)
            float bridgePinch = SmoothStep(165f, 122f, absZ);
            float riverCenterX = Mathf.Sin(z * 0.022f) * 6.5f * bridgePinch;
            float distRiver = Mathf.Abs(x - riverCenterX);
            float distOrigin = Mathf.Sqrt(x * x + z * z);

            float gorgeHalfWidth = Mathf.Lerp(17.5f, 23.5f, bridgePinch);
            // Sharp 4m riverbank drop (steep ~60 deg cliff banks!) except where Fords & Ramps are carved below
            float riverCarve = SmoothStep(gorgeHalfWidth + 2.2f, gorgeHalfWidth - 2.0f, distRiver) * SmoothStep(194f, 178f, absZ);
            float lakeCarve = SmoothStep(53f, 48.5f, distOrigin);
            float gorgeMask = Mathf.Max(riverCarve, lakeCarve);
            h = Mathf.Lerp(h, IslandTerrainRuntime.RiverbedY, gorgeMask);

            // 6. TWO BRIDGE-LESS SHALLOW RIVER FORD CHOKEPOINTS (Z = +88 and Z = -88, Y = 1.68m!)
            float distFordZ = Mathf.Min(Mathf.Abs(z - 88f), Mathf.Abs(z + 88f));
            if (distFordZ < 10.5f && distRiver <= 35f)
            {
                float fordBlendZ = 1f - SmoothStep(5.8f, 9.6f, distFordZ);
                float bankT = SmoothStep(18f, 32f, distRiver);
                float fordProfileY = Mathf.Lerp(IslandTerrainRuntime.ShallowFordY, IslandTerrainRuntime.LowlandValleyY, bankT);
                h = Mathf.Lerp(h, fordProfileY, fordBlendZ);
            }

            // 7. FOUR DROUGHT / WINTER RIVERBED ENTRY RAMPS (|Z| = 44, |X| in 15..36)
            // Underwater & blocked in Temperate; opens into dry riverbed shortcut in Drought & onto solid Ice in Winter!
            float distDroughtRampZ = Mathf.Abs(absZ - 44f);
            if (distDroughtRampZ < 9.5f && absX >= 14f && absX <= 38f)
            {
                float drBlend = 1f - SmoothStep(5.2f, 8.6f, distDroughtRampZ);
                float drT = SmoothStep(16f, 35f, absX);
                float drY = Mathf.Lerp(IslandTerrainRuntime.RiverbedY, IslandTerrainRuntime.LowlandValleyY, drT);
                h = Mathf.Lerp(h, drY, drBlend);
            }

            // 8. Towering Central Crown Citadel Island at (0, 0) => Flat Y = 11.2m inside radius 23m!
            float crownMask = SmoothStep(27.5f, 22.8f, distOrigin);
            h = Mathf.Lerp(h, IslandTerrainRuntime.CentralCrownY, crownMask);

            // 9. Narrow East/West Shallow Lake Causeway Fords to Central Crown (Z = 0, |X| in 20..58)
            if (absZ < 9.0f && absX >= 19f && absX <= 60f)
            {
                float cfBlend = 1f - SmoothStep(4.8f, 8.2f, absZ);
                float cfY;
                if (absX >= 42f)
                {
                    float tBank = SmoothStep(42f, 57f, absX);
                    cfY = Mathf.Lerp(IslandTerrainRuntime.CrownFordY, IslandTerrainRuntime.LowlandValleyY, tBank);
                }
                else
                {
                    float tCrown = 1f - SmoothStep(21f, 42f, absX);
                    cfY = Mathf.Lerp(IslandTerrainRuntime.CrownFordY, IslandTerrainRuntime.CentralCrownY, tCrown);
                }
                h = Mathf.Max(h, Mathf.Lerp(h, cfY, cfBlend));
            }

            return h;
        }

        private static TerrainLayer GetOrCreateMatteTerrainLayer(string name, Color c1, Color c2)
        {
            string texPath = $"{MatDir}/{name}_Tex.asset";
            Texture2D tex = AssetDatabase.LoadAssetAtPath<Texture2D>(texPath);
            if (tex == null)
            {
                tex = new Texture2D(64, 64, TextureFormat.RGBA32, false);
                AssetDatabase.CreateAsset(tex, texPath);
            }

            for (int y = 0; y < 64; y++)
            {
                for (int x = 0; x < 64; x++)
                {
                    float n = Mathf.PerlinNoise(x * 0.22f, y * 0.22f);
                    Color px = Color.Lerp(c1, c2, n);
                    px.a = 0.0f;
                    tex.SetPixel(x, y, px);
                }
            }
            tex.wrapMode = TextureWrapMode.Repeat;
            tex.filterMode = FilterMode.Bilinear;
            tex.Apply();
            EditorUtility.SetDirty(tex);

            string layerPath = $"{MatDir}/{name}.terrainlayer";
            TerrainLayer layer = AssetDatabase.LoadAssetAtPath<TerrainLayer>(layerPath);
            if (layer == null)
            {
                layer = new TerrainLayer();
                AssetDatabase.CreateAsset(layer, layerPath);
            }
            layer.diffuseTexture = tex;
            layer.tileSize = new Vector2(18f, 18f);
            layer.smoothness = 0.0f;
            layer.metallic = 0.0f;
            layer.specular = Color.black;
            EditorUtility.SetDirty(layer);
            return layer;
        }

        private static float SmoothStep(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / (edge1 - edge0));
            return t * t * (3f - 2f * t);
        }

        // =====================================================================
        // PREFAB BUILDERS
        // =====================================================================

        private static GameObject CreateUnitPrefab(Material teamMat, Material darkMat, Material unlitRingMat)
        {
            GameObject root = new GameObject("NGO_Unit");
            CapsuleCollider col = root.AddComponent<CapsuleCollider>();
            col.center = new Vector3(0f, 1.1f, 0f);
            col.radius = 0.95f; // Generous click hitbox for responsive RTS selection!
            col.height = 2.2f;

            NavMeshAgent agent = root.AddComponent<NavMeshAgent>();
            agent.radius = 0.72f;
            agent.height = 2.0f;
            agent.baseOffset = 0f;
            agent.enabled = false;

            root.AddComponent<NetworkObject>();
            NetworkUnit nu = root.AddComponent<NetworkUnit>();
            List<Renderer> teamRenderers = new List<Renderer>();

            // Vanguard (Kalkanli)
            GameObject vanguardRoot = new GameObject("VanguardVisual");
            vanguardRoot.transform.SetParent(root.transform, false);
            var vTorso = CreatePrim(PrimitiveType.Capsule, "Torso", vanguardRoot.transform, new Vector3(0f, 1.05f, 0f), new Vector3(1.05f, 1.0f, 0.92f), teamMat, false);
            var vShield = CreatePrim(PrimitiveType.Cube, "TowerShield", vanguardRoot.transform, new Vector3(0f, 1.05f, 0.66f), new Vector3(1.65f, 1.55f, 0.22f), teamMat, false);
            CreatePrim(PrimitiveType.Cube, "ShieldRim", vanguardRoot.transform, new Vector3(0f, 1.05f, 0.76f), new Vector3(1.72f, 0.24f, 0.08f), darkMat, false);
            teamRenderers.Add(vTorso.GetComponent<Renderer>());
            teamRenderers.Add(vShield.GetComponent<Renderer>());

            // Ranger (Okcu)
            GameObject rangerRoot = new GameObject("RangerVisual");
            rangerRoot.transform.SetParent(root.transform, false);
            var rTorso = CreatePrim(PrimitiveType.Cylinder, "CloakBody", rangerRoot.transform, new Vector3(0f, 1.0f, 0f), new Vector3(0.84f, 0.98f, 0.84f), teamMat, false);
            CreatePrim(PrimitiveType.Sphere, "Hood", rangerRoot.transform, new Vector3(0f, 2.1f, 0f), new Vector3(0.64f, 0.64f, 0.64f), darkMat, false);
            CreatePrim(PrimitiveType.Cube, "Bow", rangerRoot.transform, new Vector3(0f, 1.25f, 0.62f), new Vector3(1.40f, 0.16f, 0.20f), darkMat, false);
            teamRenderers.Add(rTorso.GetComponent<Renderer>());

            // Raider (Akinci) / Scout Steed
            GameObject raiderRoot = new GameObject("RaiderVisual");
            raiderRoot.transform.SetParent(root.transform, false);
            CreatePrim(PrimitiveType.Cube, "SteedBody", raiderRoot.transform, new Vector3(0f, 0.72f, 0f), new Vector3(0.86f, 0.78f, 2.05f), darkMat, false);
            CreatePrim(PrimitiveType.Cube, "SteedNeck", raiderRoot.transform, new Vector3(0f, 1.30f, 0.85f), new Vector3(0.50f, 0.72f, 0.52f), darkMat, false);
            var rider = CreatePrim(PrimitiveType.Capsule, "Rider", raiderRoot.transform, new Vector3(0f, 1.55f, -0.08f), new Vector3(0.68f, 0.68f, 0.68f), teamMat, false);
            teamRenderers.Add(rider.GetComponent<Renderer>());

            // Scout Pennant + Radar Ring
            GameObject scoutRoot = new GameObject("ScoutBeaconRoot");
            scoutRoot.transform.SetParent(root.transform, false);
            CreatePrim(PrimitiveType.Cylinder, "PennantPole", scoutRoot.transform, new Vector3(0f, 2.7f, -0.2f), new Vector3(0.10f, 1.5f, 0.10f), darkMat, false);
            var flag = CreatePrim(PrimitiveType.Cube, "ScoutPennantFlag", scoutRoot.transform, new Vector3(0f, 3.8f, -0.75f), new Vector3(0.14f, 0.65f, 1.15f), unlitRingMat, false);
            teamRenderers.Add(flag.GetComponent<Renderer>());
            var radar = CreatePrim(PrimitiveType.Cylinder, "ScoutRadarRing", scoutRoot.transform, new Vector3(0f, 0.15f, 0f), new Vector3(6.0f, 0.012f, 6.0f), unlitRingMat, false);
            scoutRoot.SetActive(false);

            GameObject selRing = CreatePrim(PrimitiveType.Cylinder, "SelectionRing", root.transform, new Vector3(0f, 0.26f, 0f), new Vector3(2.4f, 0.015f, 2.4f), unlitRingMat, false);
            selRing.SetActive(false);

            Transform hbFill = CreateMiniHealthBar(root.transform, new Vector3(0f, 2.75f, 0f), 1.6f, darkMat, unlitRingMat);
            WorldBillboardLabel label = WorldBillboardLabel.Attach(root.transform, new Vector3(0f, 3.25f, 0f), "[T1] Kalkanli", Color.white, 0.17f);

            nu.VanguardVisual = vanguardRoot;
            nu.RangerVisual = rangerRoot;
            nu.RaiderVisual = raiderRoot;
            nu.ScoutBeaconRoot = scoutRoot;
            nu.ScoutRadarRing = radar.transform;
            nu.SelectionRing = selRing;
            nu.HealthBarFill = hbFill;
            nu.OverheadText = label;
            nu.TeamRenderers = teamRenderers.ToArray();

            string path = $"{PrefabDir}/NGO_Unit.prefab";
            GameObject saved = PrefabUtility.SaveAsPrefabAsset(root, path);
            Object.DestroyImmediate(root);
            return saved;
        }

        private static GameObject CreateBuildingPrefab(string prefabName, BuildingType bType, Material teamMat, Material darkMat, Material unlitMat)
        {
            GameObject root = new GameObject(prefabName);
            BoxCollider col = root.AddComponent<BoxCollider>();
            float size = bType == BuildingType.TownHall ? 6.8f : bType == BuildingType.WarCamp ? 4.6f : 3.4f;
            col.center = new Vector3(0f, 2.0f, 0f);
            col.size = new Vector3(size, 4.0f, size);

            if (bType == BuildingType.TownHall || bType == BuildingType.NomadYurt || bType == BuildingType.WarCamp)
            {
                NavMeshAgent caravanAgent = root.AddComponent<NavMeshAgent>();
                caravanAgent.radius = 1.6f;
                caravanAgent.height = 3.2f;
                caravanAgent.enabled = false;
            }

            root.AddComponent<NetworkObject>();
            NetworkBuilding nb = root.AddComponent<NetworkBuilding>();
            List<Renderer> teamRenderers = new List<Renderer>();

            GameObject deployedRoot = new GameObject("DeployedVisual");
            deployedRoot.transform.SetParent(root.transform, false);

            if (bType == BuildingType.TownHall)
            {
                CreatePrim(PrimitiveType.Cylinder, "StonePlinth", deployedRoot.transform, new Vector3(0f, 0.4f, 0f), new Vector3(7.6f, 0.4f, 7.6f), darkMat, false);
                var hall = CreatePrim(PrimitiveType.Cylinder, "GreatYurtWalls", deployedRoot.transform, new Vector3(0f, 1.85f, 0f), new Vector3(6.4f, 1.45f, 6.4f), teamMat, false);
                var dome = CreatePrim(PrimitiveType.Sphere, "GreatYurtDome", deployedRoot.transform, new Vector3(0f, 3.3f, 0f), new Vector3(6.2f, 2.4f, 6.2f), teamMat, false);
                CreatePrim(PrimitiveType.Cylinder, "SmokeCrown", deployedRoot.transform, new Vector3(0f, 4.6f, 0f), new Vector3(1.6f, 0.3f, 1.6f), darkMat, false);
                teamRenderers.Add(hall.GetComponent<Renderer>());
                teamRenderers.Add(dome.GetComponent<Renderer>());
            }
            else if (bType == BuildingType.NomadYurt)
            {
                var wall = CreatePrim(PrimitiveType.Cylinder, "YurtWall", deployedRoot.transform, new Vector3(0f, 1.05f, 0f), new Vector3(3.4f, 1.05f, 3.4f), teamMat, false);
                var roof = CreatePrim(PrimitiveType.Sphere, "YurtRoof", deployedRoot.transform, new Vector3(0f, 2.1f, 0f), new Vector3(3.2f, 1.4f, 3.2f), darkMat, false);
                teamRenderers.Add(wall.GetComponent<Renderer>());
                teamRenderers.Add(roof.GetComponent<Renderer>());
            }
            else if (bType == BuildingType.WarCamp)
            {
                CreatePrim(PrimitiveType.Cube, "WarPavilion", deployedRoot.transform, new Vector3(0f, 1.35f, 0f), new Vector3(4.6f, 2.7f, 4.0f), darkMat, false);
                var roof = CreatePrim(PrimitiveType.Cube, "TeamCanopy", deployedRoot.transform, new Vector3(0f, 2.9f, 0f), new Vector3(5.0f, 0.6f, 4.4f), teamMat, false);
                var banner = CreatePrim(PrimitiveType.Cube, "StandardBanner", deployedRoot.transform, new Vector3(2.3f, 3.8f, 1.8f), new Vector3(0.22f, 2.5f, 1.0f), teamMat, false);
                teamRenderers.Add(roof.GetComponent<Renderer>());
                teamRenderers.Add(banner.GetComponent<Renderer>());
            }
            else if (bType == BuildingType.Hearth)
            {
                CreatePrim(PrimitiveType.Cylinder, "BrazierBase", deployedRoot.transform, new Vector3(0f, 0.55f, 0f), new Vector3(3.6f, 0.55f, 3.6f), darkMat, false);
                var rim = CreatePrim(PrimitiveType.Cylinder, "TeamTrim", deployedRoot.transform, new Vector3(0f, 1.15f, 0f), new Vector3(2.9f, 0.22f, 2.9f), teamMat, false);
                var fire = CreatePrim(PrimitiveType.Sphere, "FireGlow", deployedRoot.transform, new Vector3(0f, 1.8f, 0f), new Vector3(1.9f, 2.3f, 1.9f), unlitMat, false);
                RTSTeamColors.ApplyColor(fire.GetComponent<Renderer>(), new Color(1f, 0.52f, 0.12f));
                teamRenderers.Add(rim.GetComponent<Renderer>());
            }
            else
            {
                CreatePrim(PrimitiveType.Cube, "TowerFrame", deployedRoot.transform, new Vector3(0f, 2.9f, 0f), new Vector3(2.3f, 5.8f, 2.3f), darkMat, false);
                var deck = CreatePrim(PrimitiveType.Cube, "WatchPlatform", deployedRoot.transform, new Vector3(0f, 6.1f, 0f), new Vector3(3.4f, 0.9f, 3.4f), teamMat, false);
                teamRenderers.Add(deck.GetComponent<Renderer>());
            }

            GameObject caravanRoot = new GameObject("CaravanPackVisual");
            caravanRoot.transform.SetParent(root.transform, false);
            CreatePrim(PrimitiveType.Cube, "WagonChassis", caravanRoot.transform, new Vector3(0f, 0.95f, 0f), new Vector3(3.2f, 0.55f, 5.4f), darkMat, false);
            var cover = CreatePrim(PrimitiveType.Cylinder, "WagonCanopy", caravanRoot.transform, new Vector3(0f, 2.05f, 0f), new Vector3(3.0f, 2.4f, 3.0f), teamMat, false);
            cover.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            teamRenderers.Add(cover.GetComponent<Renderer>());

            Vector3[] wheelOffsets =
            {
                new Vector3(-1.7f, 0.7f, 1.7f), new Vector3(1.7f, 0.7f, 1.7f),
                new Vector3(-1.7f, 0.7f, -1.7f), new Vector3(1.7f, 0.7f, -1.7f)
            };
            for (int w = 0; w < wheelOffsets.Length; w++)
            {
                var wheel = CreatePrim(PrimitiveType.Cylinder, $"Wheel_{w}", caravanRoot.transform, wheelOffsets[w], new Vector3(1.4f, 0.18f, 1.4f), darkMat, false);
                wheel.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
            }
            caravanRoot.SetActive(false);

            float topY = bType == BuildingType.Watchtower ? 7.4f : 5.4f;
            Transform hbFill = CreateMiniHealthBar(root.transform, new Vector3(0f, topY, 0f), 4.0f, darkMat, unlitMat);
            WorldBillboardLabel label = WorldBillboardLabel.Attach(root.transform, new Vector3(0f, topY + 0.65f, 0f), $"[T1] {bType}", Color.white, 0.22f);

            nb.DeployedVisualRoot = deployedRoot;
            nb.CaravanPackVisualRoot = caravanRoot;
            nb.TeamColoredRenderers = teamRenderers.ToArray();
            nb.HealthBarFill = hbFill;
            nb.OverheadText = label;

            string path = $"{PrefabDir}/{prefabName}.prefab";
            GameObject saved = PrefabUtility.SaveAsPrefabAsset(root, path);
            Object.DestroyImmediate(root);
            return saved;
        }

        private static GameObject CreateResourceNodePrefab(Material litMat, Material darkTimber, Material trunkMat, Material foliageMat, Material rockMat)
        {
            GameObject root = new GameObject("NGO_ResourceNode");
            SphereCollider col = root.AddComponent<SphereCollider>();
            col.radius = 3.2f;
            col.center = new Vector3(0f, 1.3f, 0f);

            root.AddComponent<NetworkObject>();
            NetworkResourceNode node = root.AddComponent<NetworkResourceNode>();
            node.CaptureRadius = 12.5f;

            GameObject ring = CreatePrim(PrimitiveType.Cylinder, "TerritoryRing", root.transform, new Vector3(0f, 0.04f, 0f), new Vector3(11.0f, 0.015f, 11.0f), litMat, false);

            Material wheatMat = GetOrCreateMatteMaterial("M_MatteWheatV3", new Color(0.84f, 0.70f, 0.24f));
            Material goldMat = GetOrCreateMatteMaterial("M_MatteGoldVeinV3", new Color(0.95f, 0.78f, 0.18f));

            GameObject foodRoot = new GameObject("FoodVisual");
            foodRoot.transform.SetParent(root.transform, false);
            CreatePrim(PrimitiveType.Sphere, "Bush1", foodRoot.transform, new Vector3(-1.0f, 0.9f, 0.5f), new Vector3(1.9f, 1.5f, 1.9f), foliageMat, false);
            CreatePrim(PrimitiveType.Cylinder, "Sheaf1", foodRoot.transform, new Vector3(1.0f, 1.0f, -0.4f), new Vector3(1.2f, 1.0f, 1.2f), wheatMat, false);

            GameObject timberRoot = new GameObject("TimberVisual");
            timberRoot.transform.SetParent(root.transform, false);
            BuildStylizedTree(timberRoot.transform, new Vector3(-1.0f, 0f, 0.5f), 1.15f, trunkMat, foliageMat);
            BuildStylizedTree(timberRoot.transform, new Vector3(1.1f, 0f, -0.6f), 0.95f, trunkMat, foliageMat);

            GameObject oreRoot = new GameObject("GoldCoalVisual");
            oreRoot.transform.SetParent(root.transform, false);
            CreatePrim(PrimitiveType.Cube, "CoalRock1", oreRoot.transform, new Vector3(-0.6f, 1.0f, 0f), new Vector3(2.0f, 2.0f, 1.8f), rockMat, false).transform.localRotation = Quaternion.Euler(14f, 28f, -10f);
            CreatePrim(PrimitiveType.Cube, "GoldCrystal1", oreRoot.transform, new Vector3(0.8f, 1.3f, 0.3f), new Vector3(1.1f, 2.3f, 1.1f), goldMat, false).transform.localRotation = Quaternion.Euler(-12f, 40f, 16f);

            GameObject wreckRoot = new GameObject("ShipwreckBonusVisual");
            wreckRoot.transform.SetParent(root.transform, false);
            var hull = CreatePrim(PrimitiveType.Cube, "WreckedShipHull", wreckRoot.transform, new Vector3(-2.6f, 0.7f, -1.8f), new Vector3(2.2f, 1.3f, 5.2f), darkTimber, false);
            hull.transform.localRotation = Quaternion.Euler(14f, -28f, 22f);
            var mast = CreatePrim(PrimitiveType.Cylinder, "BrokenMast", wreckRoot.transform, new Vector3(-2.4f, 2.3f, -1.6f), new Vector3(0.24f, 2.2f, 0.24f), trunkMat, false);
            mast.transform.localRotation = Quaternion.Euler(-18f, 0f, -16f);
            CreatePrim(PrimitiveType.Cube, "TreasureChest", wreckRoot.transform, new Vector3(-0.8f, 0.55f, -2.2f), new Vector3(1.1f, 0.9f, 0.8f), goldMat, false);
            wreckRoot.SetActive(false);

            GameObject outpostRoot = new GameObject("OutpostVisualRoot");
            outpostRoot.transform.SetParent(root.transform, false);
            CreatePrim(PrimitiveType.Cube, "OutpostCabin", outpostRoot.transform, new Vector3(2.8f, 1.15f, 0f), new Vector3(2.4f, 2.3f, 2.4f), litMat, false);
            CreatePrim(PrimitiveType.Cylinder, "OutpostRoof", outpostRoot.transform, new Vector3(2.8f, 2.55f, 0f), new Vector3(2.9f, 0.4f, 2.9f), litMat, false);
            outpostRoot.SetActive(false);

            WorldBillboardLabel label = WorldBillboardLabel.Attach(root.transform, new Vector3(0f, 4.1f, 0f), "Resource", Color.white, 0.18f);

            node.FoodVisualRoot = foodRoot;
            node.TimberVisualRoot = timberRoot;
            node.GoldCoalVisualRoot = oreRoot;
            node.ShipwreckBonusRoot = wreckRoot;
            node.RingRenderer = ring.GetComponent<Renderer>();
            node.OutpostVisualRoot = outpostRoot;
            node.OverheadText = label;

            string path = $"{PrefabDir}/NGO_ResourceNode.prefab";
            GameObject saved = PrefabUtility.SaveAsPrefabAsset(root, path);
            Object.DestroyImmediate(root);
            return saved;
        }

        private static GameObject CreateSubEventPrefab(Material litMat, Material unlitMat)
        {
            GameObject root = new GameObject("NGO_SubEvent");
            root.AddComponent<NetworkObject>();
            NetworkSubEventActor sub = root.AddComponent<NetworkSubEventActor>();

            GameObject beacon = CreatePrim(PrimitiveType.Cylinder, "SubEventBeaconRing", root.transform, new Vector3(0f, 0.12f, 0f), new Vector3(10.0f, 0.05f, 10.0f), unlitMat, false);
            RTSTeamColors.ApplyColor(beacon.GetComponent<Renderer>(), new Color(1f, 0.80f, 0.22f));

            Renderer r1 = CreatePrim(PrimitiveType.Capsule, "MuffaloAlpha", root.transform, new Vector3(0f, 1.25f, 0f), new Vector3(2.4f, 1.45f, 3.5f), litMat, false).GetComponent<Renderer>();
            Renderer r2 = CreatePrim(PrimitiveType.Capsule, "MuffaloFlankL", root.transform, new Vector3(-3.0f, 1.0f, -2.0f), new Vector3(1.9f, 1.15f, 2.7f), litMat, false).GetComponent<Renderer>();
            Renderer r3 = CreatePrim(PrimitiveType.Capsule, "MuffaloFlankR", root.transform, new Vector3(3.0f, 1.0f, -2.0f), new Vector3(1.9f, 1.15f, 2.7f), litMat, false).GetComponent<Renderer>();

            WorldBillboardLabel.Attach(root.transform, new Vector3(0f, 3.8f, 0f), "★ MUFFALO / SUB-EVENT ★", new Color(1f, 0.88f, 0.30f), 0.22f);

            sub.VisualRenderers = new[] { r1, r2, r3 };
            sub.BeaconRing = beacon.transform;

            string path = $"{PrefabDir}/NGO_SubEvent.prefab";
            GameObject saved = PrefabUtility.SaveAsPrefabAsset(root, path);
            Object.DestroyImmediate(root);
            return saved;
        }

        private static Transform CreateMiniHealthBar(Transform parent, Vector3 localPos, float width, Material bgMat, Material fillMat)
        {
            GameObject barRoot = new GameObject("MiniHealthBar");
            barRoot.transform.SetParent(parent, false);
            barRoot.transform.localPosition = localPos;
            CreatePrim(PrimitiveType.Cube, "BG", barRoot.transform, Vector3.zero, new Vector3(width + 0.15f, 0.12f, 0.12f), bgMat, false);
            GameObject fill = CreatePrim(PrimitiveType.Cube, "Fill", barRoot.transform, new Vector3(0f, 0.02f, 0f), new Vector3(width, 0.14f, 0.15f), fillMat, false);
            return fill.transform;
        }

        // =====================================================================
        // SCENE ASSEMBLY + MULTI-SEASON NAVMESH BAKING & VERIFICATION
        // =====================================================================

        private static void BuildSculptedIslandScene(
            TerrainData td, Material terrainMat, Material oceanMat, Material riverMat, Material iceMat, Material rockMat, Material bridgeMat, Material trunkMat, Material foliageMat,
            GameObject unitPrefab, GameObject thPrefab, GameObject yurtPrefab, GameObject campPrefab,
            GameObject hearthPrefab, GameObject towerPrefab, GameObject nodePrefab, GameObject subPrefab)
        {
            DestroyIfExists("IslandGrayboxWorld");
            DestroyIfExists("RTSNetworkSystems");
            DestroyIfExists("RTSMatchDirector");
            DestroyIfExists("EventSystem");

            GameObject worldRoot = new GameObject("IslandGrayboxWorld");
            IslandTerrainRuntime runtime = worldRoot.AddComponent<IslandTerrainRuntime>();
            runtime.BuilderVersion = TargetBuilderVersion;

            Light sun = Object.FindFirstObjectByType<Light>();
            if (sun != null)
            {
                sun.intensity = 0.95f;
                sun.color = new Color(0.98f, 0.95f, 0.88f);
                sun.transform.rotation = Quaternion.Euler(46f, -35f, 0f);
                runtime.DirectionalSun = sun;
            }

            // 1. Sculpted 520x460m Matte Terrain
            GameObject terrainGo = Terrain.CreateTerrainGameObject(td);
            terrainGo.name = "SculptedIslandTerrain";
            terrainGo.transform.SetParent(worldRoot.transform, false);
            terrainGo.transform.position = new Vector3(TerrainOriginX, TerrainOriginY, TerrainOriginZ);
            Terrain ter = terrainGo.GetComponent<Terrain>();
            ter.materialTemplate = terrainMat;
            ter.drawInstanced = true;
            runtime.SculptedTerrain = ter;

            // 2. High Stone Choke Bridges (Z = ±158, Top Surface = 8.55m, embedded into flat 8.40m Plateaus)
            BuildNavSafeStoneBridge(worldRoot.transform, "NorthStoneBridge_Choke", new Vector3(0f, 8.10f, 158f), new Vector3(106f, 0.90f, 15f), innerSideIsSouth: true, bridgeMat, rockMat);
            BuildNavSafeStoneBridge(worldRoot.transform, "SouthStoneBridge_Choke", new Vector3(0f, 8.10f, -158f), new Vector3(106f, 0.90f, 15f), innerSideIsSouth: false, bridgeMat, rockMat);

            // Crown Causeways linking Bridge T-Junctions (Z = ±155) seamlessly into Central Crown Citadel (Z = ±14)
            BuildExactSpanCauseway(worldRoot.transform, "CrownCauseway_North",
                new Vector3(0f, 8.54f, 155f), new Vector3(0f, 11.19f, 14f), width: 13.5f, thickness: 1.0f, bridgeMat, rockMat);
            BuildExactSpanCauseway(worldRoot.transform, "CrownCauseway_South",
                new Vector3(0f, 8.54f, -155f), new Vector3(0f, 11.19f, -14f), width: 13.5f, thickness: 1.0f, bridgeMat, rockMat);

            // 3. Invisible NavMesh Cliff Wall Volumes (ZERO ugly graybox cubes! Enforces 100% airtight Mountain Pass & Bridge chokepoints!)
            BuildInvisibleCliffWallVolumes(worldRoot.transform);

            // 4. Landmark Signs for Chokepoints (Mountain Passes, Shallow Fords, Stone Bridges, Central Crown)
            BuildShallowFordLandmarks(worldRoot.transform, bridgeMat);
            BuildMountainPassLandmarks(worldRoot.transform);
            CreateMapLandmarkSign(worldRoot.transform, new Vector3(0f, 15.5f, 0f), "★ MERKEZ TAÇ KALESİ ★\n(Son Selden Korunan Zirve)", new Color(1f, 0.86f, 0.32f), 0.30f);
            CreateMapLandmarkSign(worldRoot.transform, new Vector3(0f, 13.0f, 158f), "KUZEY TAŞ KÖPRÜSÜ (Dar Geçit)", new Color(0.85f, 0.90f, 0.95f), 0.24f);
            CreateMapLandmarkSign(worldRoot.transform, new Vector3(0f, 13.0f, -158f), "GÜNEY TAŞ KÖPRÜSÜ (Dar Geçit)", new Color(0.85f, 0.90f, 0.95f), 0.24f);

            // 5. Stylized Seasonal Forest Groves (marked IgnoreFromBuild so foliage never affects NavMesh)
            GameObject grovesRoot = new GameObject("SeasonalForestGroves");
            grovesRoot.transform.SetParent(worldRoot.transform, false);
            MarkIgnoreFromNavMesh(grovesRoot);

            Vector2[] groveCenters =
            {
                new Vector2(-135f, 72f), new Vector2(-135f, -72f), new Vector2(135f, 72f), new Vector2(135f, -72f),
                new Vector2(-64f, 48f), new Vector2(-64f, -48f), new Vector2(64f, 48f), new Vector2(64f, -48f),
                new Vector2(-128f, 168f), new Vector2(128f, 168f), new Vector2(-128f, -168f), new Vector2(128f, -168f),
                new Vector2(-62f, 168f), new Vector2(62f, 168f), new Vector2(-62f, -168f), new Vector2(62f, -168f),
                new Vector2(-210f, 102f), new Vector2(-210f, -102f), new Vector2(210f, 102f), new Vector2(210f, -102f)
            };

            System.Random treeRng = new System.Random(2026);
            for (int g = 0; g < groveCenters.Length; g++)
            {
                for (int t = 0; t < 5; t++)
                {
                    float ox = ((float)treeRng.NextDouble() - 0.5f) * 15f;
                    float oz = ((float)treeRng.NextDouble() - 0.5f) * 15f;
                    Vector3 tp = new Vector3(groveCenters[g].x + ox, 0f, groveCenters[g].y + oz);
                    tp.y = ter.SampleHeight(tp) + TerrainOriginY;
                    float sc = 1.1f + (float)treeRng.NextDouble() * 0.55f;
                    GameObject canopy = BuildStylizedTree(grovesRoot.transform, tp, sc, trunkMat, foliageMat);
                    runtime.ForestCanopies.Add(canopy);
                }
            }

            // 6. Dynamic Seasonal Water, Solid Winter Ice & Canyon-Sealing Avalanche Layers
            GameObject riverStrip = CreatePrim(PrimitiveType.Cube, "RiverWaterStrip", worldRoot.transform,
                new Vector3(0f, IslandTerrainRuntime.RiverWaterSurfaceY, 0f), new Vector3(114f, 0.16f, 356f), riverMat, false);
            MarkIgnoreFromNavMesh(riverStrip);
            runtime.RiverWaterStrip = riverStrip.transform;

            GameObject oceanPlane = CreatePrim(PrimitiveType.Cube, "RisingIslandOcean", worldRoot.transform,
                new Vector3(0f, -0.6f, 0f), new Vector3(12000f, 0.4f, 12000f), oceanMat, false);
            MarkIgnoreFromNavMesh(oceanPlane);
            runtime.WaterPlane = oceanPlane.transform;

            // Solid Walkable Winter Ice Sheet (Top Surface = 1.62m, real BoxColliders enabled so units skate ON TOP of the ice!)
            GameObject iceRoot = new GameObject("FrozenIceBridgesRoot");
            iceRoot.transform.SetParent(worldRoot.transform, false);
            var iceLake = CreatePrim(PrimitiveType.Cylinder, "FrozenCentralLake", iceRoot.transform,
                new Vector3(0f, IslandTerrainRuntime.FrozenIceSurfaceY - 0.15f, 0f), new Vector3(108f, 0.15f, 108f), iceMat, false);
            BoxCollider lakeCol = iceLake.AddComponent<BoxCollider>();
            lakeCol.size = new Vector3(0.92f, 2.0f, 0.92f);
            MarkWalkableSurface(iceLake);

            var iceRiver = CreatePrim(PrimitiveType.Cube, "FrozenRiverChannel", iceRoot.transform,
                new Vector3(0f, IslandTerrainRuntime.FrozenIceSurfaceY - 0.15f, 0f), new Vector3(58f, 0.30f, 316f), iceMat, true);
            MarkWalkableSurface(iceRiver);
            iceRoot.SetActive(false);
            runtime.FrozenIceBridgesRoot = iceRoot;

            // Winter Avalanche Canyon Blockers (Wall-to-Wall Snow/Rockslide inside each narrow 12m Mountain Pass Canyon at |X|=96, |Z|=106!)
            GameObject avRoot = BuildAvalancheCanyonBlockers(worldRoot.transform, iceMat, rockMat);
            avRoot.SetActive(false);
            runtime.AvalancheBlockersRoot = avRoot;

            // Shallow Ford Flood Gates
            GameObject fordGates = new GameObject("ShallowFordFloodGatesRoot");
            fordGates.transform.SetParent(worldRoot.transform, false);
            Vector3[] fordGatePositions = { new Vector3(0f, 2.5f, 88f), new Vector3(0f, 2.5f, -88f) };
            for (int f = 0; f < fordGatePositions.Length; f++)
            {
                GameObject gate = new GameObject($"FordFloodGate_{f}");
                gate.transform.SetParent(fordGates.transform, false);
                gate.transform.localPosition = fordGatePositions[f];
                NavMeshModifierVolume fVol = gate.AddComponent<NavMeshModifierVolume>();
                fVol.area = 1;
                fVol.size = new Vector3(68f, 8f, 22f);
                NavMeshObstacle obs = gate.AddComponent<NavMeshObstacle>();
                obs.shape = NavMeshObstacleShape.Box;
                obs.size = new Vector3(64f, 6f, 20f);
                obs.carving = true;
            }
            fordGates.SetActive(false);
            runtime.ShallowFordFloodGatesRoot = fordGates;

            // Dynamic Water NavMeshModifierVolumes (OceanSubmersionVolume + RiverWaterVolume)
            GameObject oceanVolGo = new GameObject("OceanSubmersionVolume");
            oceanVolGo.transform.SetParent(worldRoot.transform, false);
            NavMeshModifierVolume oceanVol = oceanVolGo.AddComponent<NavMeshModifierVolume>();
            oceanVol.area = 1; // Not Walkable
            oceanVol.center = new Vector3(0f, (0.12f - 12f) * 0.5f, 0f);
            oceanVol.size = new Vector3(920f, 12.12f, 840f);
            runtime.OceanSubmersionVolume = oceanVol;

            GameObject riverVolGo = new GameObject("RiverWaterVolume");
            riverVolGo.transform.SetParent(worldRoot.transform, false);
            NavMeshModifierVolume riverVol = riverVolGo.AddComponent<NavMeshModifierVolume>();
            riverVol.area = 1; // Not Walkable (carves deep river & central lake in Temperate!)
            riverVol.center = new Vector3(0f, (IslandTerrainRuntime.RiverBlockerTopY - 6f) * 0.5f, 0f);
            riverVol.size = new Vector3(124f, IslandTerrainRuntime.RiverBlockerTopY + 6f, 404f);
            runtime.RiverWaterVolume = riverVol;

            // 7. Bake PhysicsColliders NavMeshSurface & Run Multi-Season Connectivity Verification!
            NavMeshSurface navSurface = worldRoot.AddComponent<NavMeshSurface>();
            navSurface.collectObjects = CollectObjects.Children;
            navSurface.useGeometry = NavMeshCollectGeometry.PhysicsColliders;
            runtime.IslandNavSurface = navSurface;

            VerifyMultiSeasonNavMesh(navSurface, riverVolGo, iceRoot, avRoot);

            // 8. NGO NetworkManager + TacticalVisualDirector + Northgard uGUI HUD
            GameObject netSys = new GameObject("RTSNetworkSystems");
            NetworkManager nm = netSys.AddComponent<NetworkManager>();
            UnityTransport utp = netSys.AddComponent<UnityTransport>();
            nm.NetworkConfig = new NetworkConfig
            {
                NetworkTransport = utp,
                EnableSceneManagement = true
            };

            GameObject[] allPrefabs = { unitPrefab, thPrefab, yurtPrefab, campPrefab, hearthPrefab, towerPrefab, nodePrefab, subPrefab };
            HashSet<GameObject> existing = new HashSet<GameObject>();
            if (nm.NetworkConfig.Prefabs != null && nm.NetworkConfig.Prefabs.Prefabs != null)
            {
                foreach (var np in nm.NetworkConfig.Prefabs.Prefabs)
                    if (np.Prefab != null) existing.Add(np.Prefab);
            }
            foreach (GameObject pf in allPrefabs)
            {
                if (pf != null && !existing.Contains(pf))
                {
                    nm.AddNetworkPrefab(pf);
                    existing.Add(pf);
                }
            }

            netSys.AddComponent<TacticalVisualDirector>();
            netSys.AddComponent<RTSPlayerController>();
            netSys.AddComponent<NorthgardHUD>();

            GameObject directorGo = new GameObject("RTSMatchDirector");
            directorGo.AddComponent<NetworkObject>();
            RTSMatchManager mgr = directorGo.AddComponent<RTSMatchManager>();
            mgr.UnitPrefab = unitPrefab;
            mgr.TownHallPrefab = thPrefab;
            mgr.YurtPrefab = yurtPrefab;
            mgr.WarCampPrefab = campPrefab;
            mgr.HearthPrefab = hearthPrefab;
            mgr.WatchtowerPrefab = towerPrefab;
            mgr.ResourceNodePrefab = nodePrefab;
            mgr.SubEventPrefab = subPrefab;

            Camera mainCam = Camera.main;
            if (mainCam != null)
            {
                mainCam.farClipPlane = 2400f;
                mainCam.transform.position = new Vector3(0f, 118f, -115f);
                mainCam.transform.rotation = Quaternion.Euler(52f, 0f, 0f);
                RTSCameraController camCtrl = mainCam.GetComponent<RTSCameraController>();
                if (camCtrl == null)
                    camCtrl = mainCam.gameObject.AddComponent<RTSCameraController>();
                camCtrl.MaxHeight = 215f;
                camCtrl.BoundsX = new Vector2(-265f, 265f);
                camCtrl.BoundsZ = new Vector2(-240f, 240f);
            }
        }

        private static void BuildInvisibleCliffWallVolumes(Transform parent)
        {
            GameObject root = new GameObject("SculptedCliffNavBarriers");
            root.transform.SetParent(parent, false);

            float[] signsZ = { 1f, -1f };
            float[] signsX = { -1f, 1f };

            for (int szIdx = 0; szIdx < signsZ.Length; szIdx++)
            {
                float sz = signsZ[szIdx];
                for (int sxIdx = 0; sxIdx < signsX.Length; sxIdx++)
                {
                    float sx = signsX[sxIdx];

                    // Inner Mountain Ridge Wall (|X| in 20..88.5, |Z| = 113.5) -> blocks climbing cliff; leaves |X|=96 Pass open!
                    AddUnwalkableBoxVolume(root.transform, $"RidgeWall_Inner_{szIdx}_{sxIdx}",
                        new Vector3(sx * 54.25f, 9f, sz * 113.5f), new Vector3(68.5f, 24f, 10.5f));

                    // Outer Mountain Ridge Wall (|X| in 103.5..159.5, |Z| = 113.5) -> leaves |X|=96 Pass open!
                    AddUnwalkableBoxVolume(root.transform, $"RidgeWall_Outer_{szIdx}_{sxIdx}",
                        new Vector3(sx * 131.5f, 9f, sz * 113.5f), new Vector3(56.0f, 24f, 10.5f));

                    // Outer Coastal Plateau Cliffs (|X| = 158.5, leaving |Z| = 148 Coastal Evacuation Trail open!)
                    AddUnwalkableBoxVolume(root.transform, $"CoastCliff_LowZ_{szIdx}_{sxIdx}",
                        new Vector3(sx * 158.5f, 6f, sz * 127.0f), new Vector3(7.5f, 20f, 26.0f));
                    AddUnwalkableBoxVolume(root.transform, $"CoastCliff_HighZ_{szIdx}_{sxIdx}",
                        new Vector3(sx * 158.5f, 6f, sz * 173.5f), new Vector3(7.5f, 20f, 33.0f));
                }
            }
        }

        private static void AddUnwalkableBoxVolume(Transform parent, string name, Vector3 pos, Vector3 size)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            NavMeshModifierVolume vol = go.AddComponent<NavMeshModifierVolume>();
            vol.area = 1; // Not Walkable
            vol.center = Vector3.zero;
            vol.size = size;
        }

        private static GameObject BuildAvalancheCanyonBlockers(Transform parent, Material iceMat, Material rockMat)
        {
            GameObject avRoot = new GameObject("AvalancheBlockersRoot");
            avRoot.transform.SetParent(parent, false);

            Vector3[] passCenters =
            {
                new Vector3(-96f, 5.6f, 105f), new Vector3(96f, 5.6f, 105f),
                new Vector3(-96f, 5.6f, -105f), new Vector3(96f, 5.6f, -105f)
            };

            for (int p = 0; p < passCenters.Length; p++)
            {
                GameObject passSlide = new GameObject($"Avalanche_Canyon_{p}");
                passSlide.transform.SetParent(avRoot.transform, false);
                passSlide.transform.localPosition = passCenters[p];

                // Sculpted wall-to-wall snow & boulder slide plugging the entire 12m Mountain Pass Canyon!
                CreatePrim(PrimitiveType.Sphere, "SnowPackCenter", passSlide.transform, new Vector3(0f, 0.8f, 0f), new Vector3(11.5f, 6.2f, 10.5f), iceMat, true);
                CreatePrim(PrimitiveType.Sphere, "SnowPackWest", passSlide.transform, new Vector3(-5.2f, 1.4f, 1.2f), new Vector3(8.5f, 6.8f, 9.0f), iceMat, true);
                CreatePrim(PrimitiveType.Sphere, "SnowPackEast", passSlide.transform, new Vector3(5.2f, 1.4f, -1.0f), new Vector3(8.5f, 6.8f, 9.0f), iceMat, true);
                var boulderL = CreatePrim(PrimitiveType.Cube, "SlideBoulderL", passSlide.transform, new Vector3(-3.2f, 2.2f, -2.0f), new Vector3(3.8f, 3.4f, 3.6f), rockMat, false);
                boulderL.transform.localRotation = Quaternion.Euler(22f, 34f, -18f);
                var boulderR = CreatePrim(PrimitiveType.Cube, "SlideBoulderR", passSlide.transform, new Vector3(3.4f, 1.9f, 2.1f), new Vector3(3.5f, 3.2f, 3.4f), rockMat, false);
                boulderR.transform.localRotation = Quaternion.Euler(-16f, -28f, 24f);

                NavMeshModifierVolume vol = passSlide.AddComponent<NavMeshModifierVolume>();
                vol.area = 1; // Seals the canyon completely on UpdateNavMesh!
                vol.center = new Vector3(0f, 1.0f, 0f);
                vol.size = new Vector3(20f, 16f, 20f);

                NavMeshObstacle obs = passSlide.AddComponent<NavMeshObstacle>();
                obs.shape = NavMeshObstacleShape.Box;
                obs.center = new Vector3(0f, 1.0f, 0f);
                obs.size = new Vector3(17f, 10f, 14f);
                obs.carving = true;

                WorldBillboardLabel.Attach(passSlide.transform, new Vector3(0f, 6.2f, 0f),
                    "ÇIĞ DÜŞTÜ! (Dağ Geçidi Kapalı)", new Color(0.75f, 0.92f, 1f), 0.20f);
            }

            return avRoot;
        }

        private static void BuildMountainPassLandmarks(Transform parent)
        {
            Vector3[] passPositions =
            {
                new Vector3(-96f, 9.8f, 105f), new Vector3(96f, 9.8f, 105f),
                new Vector3(-96f, 9.8f, -105f), new Vector3(96f, 9.8f, -105f)
            };
            for (int i = 0; i < passPositions.Length; i++)
            {
                CreateMapLandmarkSign(parent, passPositions[i],
                    "DAĞ GEÇİDİ (Dar Boğaz • Kışın Çığ Kapatır!)",
                    new Color(0.95f, 0.86f, 0.66f), 0.20f);
            }
        }

        private static void BuildShallowFordLandmarks(Transform parent, Material stoneMat)
        {
            float[] fordZs = { 88f, -88f };
            for (int i = 0; i < fordZs.Length; i++)
            {
                float fz = fordZs[i];
                GameObject fordRoot = new GameObject($"ShallowRiverFord_{i}");
                fordRoot.transform.SetParent(parent, false);
                fordRoot.transform.position = new Vector3(0f, IslandTerrainRuntime.ShallowFordY, fz);

                // Flush decorative flat stepping stones embedded in the ford shoal (NO blocking graybox cubes!)
                for (int s = -2; s <= 2; s++)
                {
                    var stone = CreatePrim(PrimitiveType.Cylinder, $"SteppingStone_{s}", fordRoot.transform,
                        new Vector3(s * 6.5f, -0.06f, (s % 2 == 0) ? 1.4f : -1.4f),
                        new Vector3(2.8f, 0.08f, 2.4f), stoneMat, false);
                    MarkIgnoreFromNavMesh(stone);
                }

                CreateMapLandmarkSign(fordRoot.transform, new Vector3(0f, 4.4f, 0f),
                    "SIĞ NEHİR GEÇİDİ\n(Ilımanda Açık • Kuraklıkta Pusu • SELDE BOĞAR!)",
                    new Color(0.55f, 0.90f, 1.0f), 0.21f);
            }
        }

        private static void BuildNavSafeStoneBridge(Transform parent, string name, Vector3 pos, Vector3 deckScale, bool innerSideIsSouth, Material bridgeMat, Material stoneMat)
        {
            GameObject root = new GameObject(name);
            root.transform.SetParent(parent, false);
            root.transform.position = pos;

            CreatePrim(PrimitiveType.Cube, "WalkableDeck", root.transform, Vector3.zero, deckScale, bridgeMat, true);

            var westRamp = CreatePrim(PrimitiveType.Cube, "WestAbutmentRamp", root.transform, new Vector3(-deckScale.x * 0.5f - 4.5f, -0.18f, 0f), new Vector3(11f, 0.8f, deckScale.z), bridgeMat, true);
            westRamp.transform.localRotation = Quaternion.Euler(0f, 0f, 3.5f);
            var eastRamp = CreatePrim(PrimitiveType.Cube, "EastAbutmentRamp", root.transform, new Vector3(deckScale.x * 0.5f + 4.5f, -0.18f, 0f), new Vector3(11f, 0.8f, deckScale.z), bridgeMat, true);
            eastRamp.transform.localRotation = Quaternion.Euler(0f, 0f, -3.5f);

            float outerZ = (innerSideIsSouth ? 1f : -1f) * (deckScale.z * 0.46f);
            float innerZ = -outerZ;

            var outerWall = CreatePrim(PrimitiveType.Cube, "ParapetOuter", root.transform, new Vector3(0f, 1.1f, outerZ), new Vector3(deckScale.x, 1.8f, 1.1f), stoneMat, true);
            MarkStaticUnwalkable(outerWall);

            float gapHalfWidth = 8.25f;
            float sideLen = (deckScale.x * 0.5f) - gapHalfWidth;
            float sideCenterOffset = gapHalfWidth + sideLen * 0.5f;

            var innerWest = CreatePrim(PrimitiveType.Cube, "ParapetInnerWest", root.transform, new Vector3(-sideCenterOffset, 1.1f, innerZ), new Vector3(sideLen, 1.8f, 1.1f), stoneMat, true);
            var innerEast = CreatePrim(PrimitiveType.Cube, "ParapetInnerEast", root.transform, new Vector3(sideCenterOffset, 1.1f, innerZ), new Vector3(sideLen, 1.8f, 1.1f), stoneMat, true);
            MarkStaticUnwalkable(innerWest);
            MarkStaticUnwalkable(innerEast);

            var pierW = CreatePrim(PrimitiveType.Cylinder, "WestArchPier", root.transform, new Vector3(-14f, -4.5f, 0f), new Vector3(4.2f, 4.5f, 4.2f), stoneMat, false);
            var pierE = CreatePrim(PrimitiveType.Cylinder, "EastArchPier", root.transform, new Vector3(14f, -4.5f, 0f), new Vector3(4.2f, 4.5f, 4.2f), stoneMat, false);
            MarkIgnoreFromNavMesh(pierW);
            MarkIgnoreFromNavMesh(pierE);
        }

        private static void BuildExactSpanCauseway(Transform parent, string name, Vector3 startTop, Vector3 endTop, float width, float thickness, Material bridgeMat, Material stoneMat)
        {
            Vector3 span = endTop - startTop;
            float length = span.magnitude;
            Vector3 midTop = (startTop + endTop) * 0.5f;
            Quaternion rot = Quaternion.LookRotation(span.normalized, Vector3.up);

            GameObject root = new GameObject(name);
            root.transform.SetParent(parent, false);
            root.transform.position = midTop - (rot * Vector3.up) * (thickness * 0.5f);
            root.transform.rotation = rot;

            CreatePrim(PrimitiveType.Cube, "WalkableDeck", root.transform, Vector3.zero, new Vector3(width, thickness, length), bridgeMat, true);

            float railLen = Mathf.Max(10f, length - 20f);
            var pW = CreatePrim(PrimitiveType.Cube, "ParapetWest", root.transform, new Vector3(-width * 0.46f, 1.0f, 0f), new Vector3(0.95f, 1.6f, railLen), stoneMat, true);
            var pE = CreatePrim(PrimitiveType.Cube, "ParapetEast", root.transform, new Vector3(width * 0.46f, 1.0f, 0f), new Vector3(0.95f, 1.6f, railLen), stoneMat, true);
            MarkStaticUnwalkable(pW);
            MarkStaticUnwalkable(pE);

            var pier = CreatePrim(PrimitiveType.Cylinder, "MidSupportPier", root.transform, new Vector3(0f, -5.0f, 0f), new Vector3(3.8f, 5.0f, 3.8f), stoneMat, false);
            MarkIgnoreFromNavMesh(pier);
        }

        private static float MeasurePathLength(Vector3 from, Vector3 to, out NavMeshPathStatus status)
        {
            status = NavMeshPathStatus.PathInvalid;
            int walkableMask = 1 << 0;
            if (!NavMesh.SamplePosition(from, out NavMeshHit hitA, 14f, walkableMask) ||
                !NavMesh.SamplePosition(to, out NavMeshHit hitB, 14f, walkableMask))
                return -1f;

            NavMeshPath path = new NavMeshPath();
            if (!NavMesh.CalculatePath(hitA.position, hitB.position, walkableMask, path))
                return -1f;

            status = path.status;
            if (status != NavMeshPathStatus.PathComplete || path.corners.Length < 2)
                return -1f;

            float total = 0f;
            for (int i = 1; i < path.corners.Length; i++)
                total += Vector3.Distance(path.corners[i - 1], path.corners[i]);
            return total;
        }

        private static void VerifyMultiSeasonNavMesh(NavMeshSurface navSurface, GameObject riverVolGo, GameObject iceRoot, GameObject avRoot)
        {
            // 1. Test DROUGHT (RiverWaterVolume OFF -> Dry Riverbed Shortcut Open!)
            riverVolGo.SetActive(false);
            iceRoot.SetActive(false);
            avRoot.SetActive(false);
            navSurface.BuildNavMesh();
            float droughtRiverCrossLen = MeasurePathLength(new Vector3(-36f, 3.2f, 44f), new Vector3(36f, 3.2f, 44f), out _);

            // 2. Test WINTER (Ice Sheet ON + Avalanche Blockers ON -> Ice Lake Open, Mountain Passes Sealed!)
            riverVolGo.SetActive(true);
            iceRoot.SetActive(true);
            avRoot.SetActive(true);
            navSurface.BuildNavMesh();
            float winterIceLakeLen = MeasurePathLength(new Vector3(-56f, 3.2f, 44f), new Vector3(56f, 3.2f, -44f), out _);
            float winterPassDetourLen = MeasurePathLength(new Vector3(-96f, 3.2f, 88f), new Vector3(-96f, 8.4f, 128f), out NavMeshPathStatus winterPassStatus);

            // 3. Final Baseline Bake: TEMPERATE / SCOUT SETUP (RiverWaterVolume ON, Ice OFF, Avalanche OFF!)
            riverVolGo.SetActive(true);
            iceRoot.SetActive(false);
            avRoot.SetActive(false);
            navSurface.BuildNavMesh();

            float temperateRiverDetourLen = MeasurePathLength(new Vector3(-36f, 3.2f, 44f), new Vector3(36f, 3.2f, 44f), out _);
            float temperatePassLen = MeasurePathLength(new Vector3(-96f, 3.2f, 88f), new Vector3(-96f, 8.4f, 128f), out _);
            float cliffBlockedDetourLen = MeasurePathLength(new Vector3(-58f, 3.2f, 96f), new Vector3(-58f, 8.4f, 130f), out _);

            Debug.Log(
                $"[RTS V4 Multi-Season NavMesh Verification]\n" +
                $"  • Temperate River Block (Z=44): Detours via Ford = {temperateRiverDetourLen:F1}m vs Drought Dry Shortcut = {droughtRiverCrossLen:F1}m\n" +
                $"  • Mountain Pass Canyon (X=-96): Open in Temperate = {temperatePassLen:F1}m | Sealed in Winter (detour={winterPassDetourLen:F1}m, status={winterPassStatus}) | Cliff Wall Detour = {cliffBlockedDetourLen:F1}m\n" +
                $"  • Winter Frozen Lake Ice Highway: Diagonal Cross = {winterIceLakeLen:F1}m");
        }

        private static void CreateMapLandmarkSign(Transform parent, Vector3 localPos, string text, Color color, float charSize)
        {
            var bill = WorldBillboardLabel.Attach(parent, localPos, text, color, charSize);
            bill.MaxVisibleDistance = 320f;
        }

        private static void MarkStaticUnwalkable(GameObject go)
        {
            NavMeshModifier mod = go.GetComponent<NavMeshModifier>();
            if (mod == null)
                mod = go.AddComponent<NavMeshModifier>();
            mod.overrideArea = true;
            mod.area = 1; // Not Walkable
        }

        private static void MarkWalkableSurface(GameObject go)
        {
            NavMeshModifier mod = go.GetComponent<NavMeshModifier>();
            if (mod == null)
                mod = go.AddComponent<NavMeshModifier>();
            mod.ignoreFromBuild = false;
            mod.overrideArea = true;
            mod.area = 0; // Walkable
        }

        private static void MarkIgnoreFromNavMesh(GameObject go)
        {
            NavMeshModifier mod = go.GetComponent<NavMeshModifier>();
            if (mod == null)
                mod = go.AddComponent<NavMeshModifier>();
            mod.ignoreFromBuild = true;
        }

        private static GameObject BuildStylizedTree(Transform parent, Vector3 worldOrLocalPos, float scale, Material trunkMat, Material foliageMat)
        {
            GameObject tree = new GameObject("PineTree");
            tree.transform.SetParent(parent, false);
            tree.transform.localPosition = worldOrLocalPos;

            CreatePrim(PrimitiveType.Cylinder, "Trunk", tree.transform, new Vector3(0f, 1.1f * scale, 0f), new Vector3(0.5f * scale, 1.1f * scale, 0.5f * scale), trunkMat, false);
            GameObject canopyRoot = CreatePrim(PrimitiveType.Sphere, "CanopyCrown", tree.transform, new Vector3(0f, 3.0f * scale, 0f), new Vector3(2.6f * scale, 3.3f * scale, 2.6f * scale), foliageMat, false);
            return canopyRoot;
        }

        private static GameObject CreatePrim(PrimitiveType type, string name, Transform parent, Vector3 localPos, Vector3 localScale, Material mat, bool keepCollider)
        {
            GameObject go = GameObject.CreatePrimitive(type);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = localScale;
            Renderer r = go.GetComponent<Renderer>();
            if (r != null && mat != null)
                r.sharedMaterial = mat;
            if (!keepCollider)
            {
                Collider c = go.GetComponent<Collider>();
                if (c != null) Object.DestroyImmediate(c);
            }
            return go;
        }

        private static void DestroyIfExists(string name)
        {
            GameObject found = GameObject.Find(name);
            while (found != null)
            {
                Object.DestroyImmediate(found);
                found = GameObject.Find(name);
            }
        }
    }
}
#endif
