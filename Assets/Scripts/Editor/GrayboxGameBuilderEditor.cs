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
    /// V3 Deep 520m x 460m Matte Island Builder + Baked NavMeshSurface:
    /// - 100% Matte URP Materials & Zero-Alpha Terrain Splat Textures (eliminates plastic sun glare completely!)
    /// - 513x513 Sculpted Terrain with 4 Rich Shore Shipwreck Peninsulas, 4 Valleys, 2 Bridge-less Shallow River Fords,
    ///   4 Towering High Plateaus behind 16m Blocking Mountain Walls, 4 Carved Passes, 2 High Stone Bridges, and Central Crown Citadel
    /// - Real Baked NavMeshSurface + NavMeshAgent on Units/Caravans + NavMeshObstacle Bridge Parapets & Winter Avalanches
    /// - Crisp 3D Overhead Billboard Labels on Units, Buildings, Shipwrecks, and Map Chokepoints
    /// </summary>
    [InitializeOnLoad]
    public static class GrayboxGameBuilderEditor
    {
        private const string PrefabDir = "Assets/Prefabs/Graybox";
        private const string MatDir = "Assets/Prefabs/Graybox/Materials";
        private const string BuilderStampKey = "RTS_NomadicIsland_BuilderStamp_V3";
        private const string CurrentStamp = "V3_3_FlushBridgesAndStaticModifiers";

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
        }

        private static void AutoUpgradeIfNeeded()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
                return;

            string last = EditorPrefs.GetString(BuilderStampKey, "");
            if (last != CurrentStamp || Object.FindFirstObjectByType<RTSMatchManager>() == null)
            {
                EditorPrefs.SetString(BuilderStampKey, CurrentStamp);
                Debug.Log("[RTS Island Builder V3] Building 520x460m Matte Terrain, Shallow River Fords, Shore Shipwrecks & Baked NavMesh...");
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
            Material cliffRock = GetOrCreateMatteMaterial("M_MatteBasaltCliff", new Color(0.30f, 0.29f, 0.31f));
            Material stoneBridge = GetOrCreateMatteMaterial("M_MatteStoneBridge", new Color(0.45f, 0.41f, 0.36f));
            Material trunkMat = GetOrCreateMatteMaterial("M_MatteTreeTrunk", new Color(0.35f, 0.24f, 0.15f));
            Material foliageMat = GetOrCreateMatteMaterial("M_MattePineFoliage", new Color(0.20f, 0.43f, 0.22f));
            Material terrainMat = GetOrCreateMatteTerrainMaterial("M_MatteTerrainURP");
            Material unlitRingMat = GetOrCreateUnlitMaterial("M_UnlitIndicatorV3", new Color(0.28f, 0.88f, 0.98f));

            // 1. Build All 8 NGO Prefabs (with NavMeshAgents & 3D Overhead Labels!)
            GameObject unitPrefab = CreateUnitPrefab(baseMatte, darkTimber, unlitRingMat);
            GameObject thPrefab = CreateBuildingPrefab("NGO_TownHall", BuildingType.TownHall, baseMatte, darkTimber, unlitRingMat);
            GameObject yurtPrefab = CreateBuildingPrefab("NGO_NomadYurt", BuildingType.NomadYurt, baseMatte, darkTimber, unlitRingMat);
            GameObject campPrefab = CreateBuildingPrefab("NGO_WarCamp", BuildingType.WarCamp, baseMatte, darkTimber, unlitRingMat);
            GameObject hearthPrefab = CreateBuildingPrefab("NGO_Hearth", BuildingType.Hearth, baseMatte, darkTimber, unlitRingMat);
            GameObject towerPrefab = CreateBuildingPrefab("NGO_Watchtower", BuildingType.Watchtower, baseMatte, darkTimber, unlitRingMat);
            GameObject nodePrefab = CreateResourceNodePrefab(baseMatte, darkTimber, trunkMat, foliageMat, cliffRock);
            GameObject subPrefab = CreateSubEventPrefab(baseMatte, unlitRingMat);

            // 2. Sculpt 513x513 Deep 520x460m Island TerrainData (with zero-alpha matte splat textures!)
            TerrainData terrainData = CreateOrUpdateSculptedTerrainAsset();

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            // 3. Build Scene + Bake Real NavMeshSurface!
            BuildSculptedIslandScene(
                terrainData, terrainMat, oceanWater, shallowWater, winterIce, cliffRock, stoneBridge, trunkMat, foliageMat,
                unitPrefab, thPrefab, yurtPrefab, campPrefab, hearthPrefab, towerPrefab, nodePrefab, subPrefab);

            EditorPrefs.SetString(BuilderStampKey, CurrentStamp);
            EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
            EditorSceneManager.SaveOpenScenes();
            Debug.Log("[RTS Island Builder V3] 520x460m Matte Island + Baked NavMesh + Shallow Fords + Shipwrecks + 3D Labels Ready!");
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

        /// <summary>
        /// Creates a 100% matte URP Lit material with Specular Highlights & Environment Reflections disabled!
        /// </summary>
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
        // 513x513 DEEP 520x460m ISLAND TERRAIN GENERATOR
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

            // IMPORTANT: Alpha = 0.0f on every diffuse pixel so URP Terrain/Lit has ZERO mirror gloss!!
            TerrainLayer sandLayer = GetOrCreateMatteTerrainLayer("TL_MatteSandV3", new Color(0.68f, 0.59f, 0.40f, 0f), new Color(0.60f, 0.51f, 0.34f, 0f));
            TerrainLayer grassLayer = GetOrCreateMatteTerrainLayer("TL_MatteGrassV3", new Color(0.26f, 0.44f, 0.22f, 0f), new Color(0.21f, 0.38f, 0.19f, 0f));
            TerrainLayer cliffLayer = GetOrCreateMatteTerrainLayer("TL_MatteCliffV3", new Color(0.30f, 0.29f, 0.31f, 0f), new Color(0.23f, 0.22f, 0.25f, 0f));
            TerrainLayer plateauLayer = GetOrCreateMatteTerrainLayer("TL_MatteHighlandV3", new Color(0.33f, 0.47f, 0.28f, 0f), new Color(0.28f, 0.41f, 0.24f, 0f));

            td.terrainLayers = new[] { sandLayer, grassLayer, cliffLayer, plateauLayer };
            td.alphamapResolution = 256;
            int aRes = td.alphamapResolution;
            float[,,] alpha = new float[aRes, aRes, 4];

            for (int az = 0; az < aRes; az++)
            {
                float v = az / (float)(aRes - 1);
                for (int ax = 0; ax < aRes; ax++)
                {
                    float u = ax / (float)(aRes - 1);
                    float worldY = td.GetInterpolatedHeight(u, v) + TerrainOriginY;
                    float steepness = td.GetSteepness(u, v);

                    float wSand = 0f, wGrass = 0f, wCliff = 0f, wPlateau = 0f;

                    if (steepness > 26f || worldY > 11.8f)
                        wCliff = Mathf.Clamp01((steepness - 20f) / 15f + (worldY > 11.8f ? 0.9f : 0f));

                    if (worldY < 1.85f)
                        wSand = 1.0f - wCliff * 0.65f;
                    else if (worldY < 6.2f)
                        wGrass = 1.0f - wCliff;
                    else
                        wPlateau = 1.0f - wCliff;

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

        private static float EvaluateDeepIslandElevation(float x, float z)
        {
            float absX = Mathf.Abs(x);
            float absZ = Mathf.Abs(z);

            // 1. Organic 520x460m Island Coastline + 4 Jutting Corner Shore Peninsulas!
            float coastNoise = (Mathf.PerlinNoise(x * 0.014f + 5.2f, z * 0.014f + 9.7f) - 0.5f) * 0.12f;
            float baseEllipse = Mathf.Sqrt((x / 236f) * (x / 236f) + (z / 202f) * (z / 202f));
            // Corner peninsulas around (±192, ±138) extend the shore coves cleanly
            float cornerDist = Mathf.Sqrt(Mathf.Pow((absX - 192f) / 48f, 2f) + Mathf.Pow((absZ - 138f) / 48f, 2f));
            float peninsulaBoost = SmoothStep(1.1f, 0.4f, cornerDist) * 0.22f;

            float radial = baseEllipse - peninsulaBoost + coastNoise;
            if (radial > 1.05f)
                return -3.4f; // Deep Ocean Floor

            // Outer Shore Shelf (Y = 1.0m)
            float shoreMask = SmoothStep(1.05f, 0.88f, radial);
            float h = Mathf.Lerp(-3.4f, IslandTerrainRuntime.OuterCoastY, shoreMask);

            // 2. Gentle Walkable Rise from Outer Shore (1.0m) into Wide Lowland Valleys (3.2m)
            float valleyMask = SmoothStep(168f, 136f, absX) * SmoothStep(184f, 152f, absZ);
            h = Mathf.Lerp(h, IslandTerrainRuntime.LowlandValleyY, valleyMask);

            // Tactical rolling knolls inside valleys (gentle walkable micro-hills + blocking mid-valley rock outcroppings!)
            h += (Mathf.PerlinNoise(x * 0.028f + 2.1f, z * 0.028f + 8.3f) - 0.5f) * 0.55f * valleyMask;

            // Mid-valley tactical blocking hillock between North & South Valleys (at |X| ~ 132, Z ~ 0) so valleys have flanking lanes!
            float valleyHill = Mathf.Exp(-Mathf.Pow((absX - 134f) / 14f, 2f) - Mathf.Pow(z / 18f, 2f));
            h += valleyHill * 9.5f;

            // 3. Towering North & South High Plateaus (|X| in 24..156, |Z| in 118..188) => Y = 8.4m
            // Extends inward to |X| = 26 so the 108m Stone Bridges bury >25m deep into flat High Plateau ground on BOTH sides!
            float platX = SmoothStep(18f, 27f, absX) * SmoothStep(166f, 148f, absX);
            float platZ = SmoothStep(108f, 124f, absZ) * SmoothStep(196f, 180f, absZ);
            float platMask = platX * platZ;
            h = Mathf.Max(h, Mathf.Lerp(-2f, IslandTerrainRuntime.HighPlateauY, platMask));

            // Walkable Outer Shore -> High Plateau Coastal Ramps (at |X| ~ 156, |Z| ~ 145) so Shore settlers can evacuate straight up!
            float shoreRampZ = Mathf.Exp(-Mathf.Pow((absZ - 146f) / 15f, 2f));
            if (shoreRampZ > 0.2f && absX >= 136f && absX <= 182f)
            {
                float rt = 1f - Mathf.InverseLerp(138f, 180f, absX);
                float rampY = Mathf.Lerp(IslandTerrainRuntime.OuterCoastY, IslandTerrainRuntime.HighPlateauY, rt);
                h = Mathf.Lerp(h, rampY, shoreRampZ * 0.95f);
            }

            // 4. STEEP 15m BLOCKING MOUNTAIN RIDGE WALLS wrapping Plateau Valley Edges (|Z| ~ 114)!
            // Punctured ONLY by the 4 wide walkable Mountain Pass Ramps at |X| = 96!
            float passOpening = 1f - Mathf.Exp(-Mathf.Pow((absX - 96f) / 15.5f, 2f));
            float innerMountainWall = Mathf.Exp(-Mathf.Pow((absZ - 114f) / 7.5f, 2f))
                                    * SmoothStep(26f, 38f, absX) * SmoothStep(154f, 140f, absX);
            h += innerMountainWall * passOpening * 7.2f;

            // Smooth ~16-degree Walkable Mountain Pass Ramps at |X| = 96, |Z| in 84..130!
            float passLaneX = Mathf.Exp(-Mathf.Pow((absX - 96f) / 12.5f, 2f));
            if (passLaneX > 0.2f && absZ >= 82f && absZ <= 132f)
            {
                float pt = Mathf.InverseLerp(84f, 128f, absZ);
                float passY = Mathf.Lerp(IslandTerrainRuntime.LowlandValleyY, IslandTerrainRuntime.HighPlateauY, pt);
                h = Mathf.Lerp(h, passY, passLaneX * 0.96f);
            }

            // 5. Winding S-Curve Central River Gorge & Central Lake Basin!
            // Narrows cleanly to 16m half-width near the Stone Bridges (|Z| > 135) so plateau bridge abutments stay solid!
            float bridgePinch = SmoothStep(165f, 125f, absZ);
            float riverCenterX = Mathf.Sin(z * 0.022f) * 8.0f * bridgePinch;
            float distRiver = Mathf.Abs(x - riverCenterX);
            float distOrigin = Mathf.Sqrt(x * x + z * z);

            float gorgeHalfWidth = Mathf.Lerp(18f, 30f, bridgePinch);
            float riverCarve = SmoothStep(gorgeHalfWidth, gorgeHalfWidth * 0.5f, distRiver) * SmoothStep(194f, 174f, absZ);
            float lakeCarve = SmoothStep(58f, 40f, distOrigin);
            float gorgeMask = Mathf.Max(riverCarve, lakeCarve);
            h = Mathf.Lerp(h, 0.35f, gorgeMask * 0.94f);

            // 6. TWO BRIDGE-LESS SHALLOW RIVER FORDS at Z = +88 and Z = -88!
            float fordBandZ = Mathf.Max(
                Mathf.Exp(-Mathf.Pow((z - 88f) / 11.5f, 2f)),
                Mathf.Exp(-Mathf.Pow((z + 88f) / 11.5f, 2f)));

            if (fordBandZ > 0.18f && distRiver <= 42f)
            {
                float bankT = SmoothStep(14f, 36f, distRiver);
                float fordProfileY = Mathf.Lerp(IslandTerrainRuntime.ShallowFordY, IslandTerrainRuntime.LowlandValleyY, bankT);
                h = Mathf.Lerp(h, fordProfileY, fordBandZ * 0.96f);
            }

            // 7. Towering Central Crown Citadel Island at (0, 0) => flat Y = 11.2m inside radius 23m!
            float crownMask = SmoothStep(36f, 23f, distOrigin);
            h = Mathf.Lerp(h, IslandTerrainRuntime.CentralCrownY, crownMask);

            // Walkable East/West Shallow Lake Causeway Fords to Central Crown (at Z ~ 0, |X| in 20..62)
            float crownFordZ = Mathf.Exp(-Mathf.Pow(z / 10.5f, 2f));
            if (crownFordZ > 0.2f && absX >= 18f && absX <= 64f)
            {
                float cft = 1f - Mathf.InverseLerp(20f, 60f, absX);
                float cfY = Mathf.Lerp(IslandTerrainRuntime.ShallowFordY + 0.15f, IslandTerrainRuntime.CentralCrownY, cft);
                h = Mathf.Max(h, Mathf.Lerp(h, cfY, crownFordZ * 0.95f));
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
                    px.a = 0.0f; // CRITICAL: Alpha = 0 prevents URP Terrain/Lit smoothness mirror glare!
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
        // PREFAB BUILDERS (NavMeshAgent + 3D Overhead Labels + Shipwrecks)
        // =====================================================================

        private static GameObject CreateUnitPrefab(Material teamMat, Material darkMat, Material unlitRingMat)
        {
            GameObject root = new GameObject("NGO_Unit");
            CapsuleCollider col = root.AddComponent<CapsuleCollider>();
            col.center = new Vector3(0f, 1.0f, 0f);
            col.radius = 0.65f;
            col.height = 2.0f;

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
            var radar = CreatePrim(PrimitiveType.Cylinder, "ScoutRadarRing", scoutRoot.transform, new Vector3(0f, 0.08f, 0f), new Vector3(6.0f, 0.03f, 6.0f), unlitRingMat, false);
            scoutRoot.SetActive(false);

            GameObject selRing = CreatePrim(PrimitiveType.Cylinder, "SelectionRing", root.transform, new Vector3(0f, 0.08f, 0f), new Vector3(2.3f, 0.04f, 2.3f), unlitRingMat, false);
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
            col.radius = 2.8f;
            col.center = new Vector3(0f, 1.3f, 0f);

            root.AddComponent<NetworkObject>();
            NetworkResourceNode node = root.AddComponent<NetworkResourceNode>();

            GameObject ring = CreatePrim(PrimitiveType.Cylinder, "TerritoryRing", root.transform, new Vector3(0f, 0.08f, 0f), new Vector3(9.6f, 0.04f, 9.6f), litMat, false);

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

            // Shore Bonus Shipwreck Hull & Broken Mast!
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
        // SCENE ASSEMBLY + NAVMESH BAKING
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

            // 2. High Stone Choke Bridges (Z = ±158, Top Surface = 8.55m, embedded 26m deep into flat 8.40m Plateaus + Split T-Junction Parapets!)
            BuildNavSafeStoneBridge(worldRoot.transform, "NorthStoneBridge_Choke", new Vector3(0f, 8.10f, 158f), new Vector3(106f, 0.90f, 15f), innerSideIsSouth: true, bridgeMat, rockMat);
            BuildNavSafeStoneBridge(worldRoot.transform, "SouthStoneBridge_Choke", new Vector3(0f, 8.10f, -158f), new Vector3(106f, 0.90f, 15f), innerSideIsSouth: false, bridgeMat, rockMat);

            // Exact Point-to-Point Causeways linking Bridge T-Junctions (Z = ±155, Top Y = 8.54m) seamlessly into Central Crown Citadel (Z = ±14, Top Y = 11.19m)!
            BuildExactSpanCauseway(worldRoot.transform, "CrownCauseway_North",
                new Vector3(0f, 8.54f, 155f), new Vector3(0f, 11.19f, 14f), width: 13.5f, thickness: 1.0f, bridgeMat, rockMat);
            BuildExactSpanCauseway(worldRoot.transform, "CrownCauseway_South",
                new Vector3(0f, 8.54f, -155f), new Vector3(0f, 11.19f, -14f), width: 13.5f, thickness: 1.0f, bridgeMat, rockMat);

            // 3. Bridge-less Shallow River Ford Chokepoint Boulders & Landmark Signs (Z = ±88, Y = 1.65m)
            BuildShallowFordLandmarks(worldRoot.transform, rockMat);

            // 4. Blocking Mountain Ridge Crags (with NavMeshObstacle carving along cliff rims, leaving Passes wide open!)
            GameObject cliffsRoot = new GameObject("BlockingMountainCrags");
            cliffsRoot.transform.SetParent(worldRoot.transform, false);
            float[] ridgeXs = { -138f, -124f, -68f, -52f, 52f, 68f, 124f, 138f };
            float[] ridgeZs = { 114f, -114f };
            for (int iz = 0; iz < ridgeZs.Length; iz++)
            {
                for (int ix = 0; ix < ridgeXs.Length; ix++)
                {
                    Vector3 p = new Vector3(ridgeXs[ix], 0f, ridgeZs[iz]);
                    p.y = ter.SampleHeight(p) + TerrainOriginY + 1.4f;
                    var crag = CreatePrim(PrimitiveType.Cube, $"CliffBlocker_{iz}_{ix}", cliffsRoot.transform, p, new Vector3(12f, 7.5f, 9f), rockMat, true);
                    crag.transform.rotation = Quaternion.Euler(7f * ((ix % 2 == 0) ? 1 : -1), ix * 29f, 5f);
                    MarkStaticUnwalkable(crag);
                }
            }

            //Landmark Labels for Central Crown & Mountain Passes
            CreateMapLandmarkSign(worldRoot.transform, new Vector3(0f, 15.5f, 0f), "★ CENTRAL CROWN CITADEL ★\n(Final Flood Safe Peak)", new Color(1f, 0.86f, 0.32f), 0.30f);
            CreateMapLandmarkSign(worldRoot.transform, new Vector3(0f, 13.0f, 158f), "NORTH STONE BRIDGE (Dry Choke)", new Color(0.85f, 0.90f, 0.95f), 0.24f);
            CreateMapLandmarkSign(worldRoot.transform, new Vector3(0f, 13.0f, -158f), "SOUTH STONE BRIDGE (Dry Choke)", new Color(0.85f, 0.90f, 0.95f), 0.24f);

            // 5. Stylized Seasonal Forest Groves across Valleys, Shores & Plateaus
            GameObject grovesRoot = new GameObject("SeasonalForestGroves");
            grovesRoot.transform.SetParent(worldRoot.transform, false);
            Vector2[] groveCenters =
            {
                new Vector2(-135f, 75f), new Vector2(-135f, -75f), new Vector2(135f, 75f), new Vector2(135f, -75f),
                new Vector2(-62f, 45f), new Vector2(-62f, -45f), new Vector2(62f, 45f), new Vector2(62f, -45f),
                new Vector2(-125f, 168f), new Vector2(125f, 168f), new Vector2(-125f, -168f), new Vector2(125f, -168f),
                new Vector2(-65f, 168f), new Vector2(65f, 168f), new Vector2(-65f, -168f), new Vector2(65f, -168f),
                new Vector2(-210f, 98f), new Vector2(-210f, -98f), new Vector2(210f, 98f), new Vector2(210f, -98f)
            };

            System.Random treeRng = new System.Random(2026);
            for (int g = 0; g < groveCenters.Length; g++)
            {
                for (int t = 0; t < 5; t++)
                {
                    float ox = ((float)treeRng.NextDouble() - 0.5f) * 16f;
                    float oz = ((float)treeRng.NextDouble() - 0.5f) * 16f;
                    Vector3 tp = new Vector3(groveCenters[g].x + ox, 0f, groveCenters[g].y + oz);
                    tp.y = ter.SampleHeight(tp) + TerrainOriginY;
                    float sc = 1.1f + (float)treeRng.NextDouble() * 0.55f;
                    GameObject canopy = BuildStylizedTree(grovesRoot.transform, tp, sc, trunkMat, foliageMat);
                    runtime.ForestCanopies.Add(canopy);
                }
            }

            // 6. BAKE REAL NAVMESHSURFACE BEFORE ADDING DYNAMIC WATER / AVALANCHES!
            NavMeshSurface navSurface = worldRoot.AddComponent<NavMeshSurface>();
            navSurface.collectObjects = CollectObjects.Children;
            navSurface.BuildNavMesh();

            // Automated NavMesh Connectivity Verification across Bridges, Causeways, Passes & Shallow Fords!
            VerifyNavMeshConnectivity(ter);

            // 7. Dynamic Climate Layers (Carving Obstacles for Winter Avalanches & Flooded Shallow Fords!)
            GameObject riverStrip = CreatePrim(PrimitiveType.Cube, "RiverWaterStrip", worldRoot.transform, new Vector3(0f, 1.45f, 0f), new Vector3(110f, 0.25f, 360f), riverMat, false);
            runtime.RiverWaterStrip = riverStrip.transform;

            GameObject iceRoot = new GameObject("FrozenIceBridgesRoot");
            iceRoot.transform.SetParent(worldRoot.transform, false);
            CreatePrim(PrimitiveType.Cylinder, "FrozenCentralLake", iceRoot.transform, new Vector3(0f, 1.95f, 0f), new Vector3(110f, 0.25f, 110f), iceMat, false);
            CreatePrim(PrimitiveType.Cube, "FrozenRiverChannel", iceRoot.transform, new Vector3(0f, 1.92f, 0f), new Vector3(55f, 0.25f, 310f), iceMat, false);
            iceRoot.SetActive(false);
            runtime.FrozenIceBridgesRoot = iceRoot;

            // Winter Avalanche Blockers (Carve the 4 Mountain Passes CLOSED on NavMesh during Winter!)
            GameObject avRoot = new GameObject("AvalancheBlockersRoot");
            avRoot.transform.SetParent(worldRoot.transform, false);
            Vector3[] passCenters =
            {
                new Vector3(-96f, 5.8f, 108f), new Vector3(96f, 5.8f, 108f),
                new Vector3(-96f, 5.8f, -108f), new Vector3(96f, 5.8f, -108f)
            };
            for (int p = 0; p < passCenters.Length; p++)
            {
                var slide = CreatePrim(PrimitiveType.Sphere, $"Avalanche_{p}", avRoot.transform, passCenters[p], new Vector3(26f, 8.5f, 12f), iceMat, true);
                AddCarvingObstacle(slide);
                WorldBillboardLabel.Attach(slide.transform, new Vector3(0f, 0.8f, 0f), "AVALANCHE! (Pass Blocked)", new Color(0.75f, 0.92f, 1f), 0.14f);
            }
            avRoot.SetActive(false);
            runtime.AvalancheBlockersRoot = avRoot;

            // Shallow Ford Flood Gates (Carve Shallow Fords CLOSED for dry pathing during Floods!)
            GameObject fordGates = new GameObject("ShallowFordFloodGatesRoot");
            fordGates.transform.SetParent(worldRoot.transform, false);
            Vector3[] fordGatePositions = { new Vector3(-28f, 2.5f, 88f), new Vector3(28f, 2.5f, 88f), new Vector3(-28f, 2.5f, -88f), new Vector3(28f, 2.5f, -88f) };
            for (int f = 0; f < fordGatePositions.Length; f++)
            {
                GameObject gate = new GameObject($"FordFloodGate_{f}");
                gate.transform.SetParent(fordGates.transform, false);
                gate.transform.localPosition = fordGatePositions[f];
                NavMeshObstacle obs = gate.AddComponent<NavMeshObstacle>();
                obs.shape = NavMeshObstacleShape.Box;
                obs.size = new Vector3(8f, 6f, 24f);
                obs.carving = true;
            }
            fordGates.SetActive(false);
            runtime.ShallowFordFloodGatesRoot = fordGates;

            // Matte Rising Island Ocean Plane
            GameObject oceanPlane = CreatePrim(PrimitiveType.Cube, "RisingIslandOcean", worldRoot.transform, new Vector3(0f, -0.6f, 0f), new Vector3(900f, 0.4f, 820f), oceanMat, false);
            runtime.WaterPlane = oceanPlane.transform;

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

            // Position Main Camera for grand 520x460m island overview
            Camera mainCam = Camera.main;
            if (mainCam != null)
            {
                mainCam.farClipPlane = 1200f;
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

        private static void BuildNavSafeStoneBridge(Transform parent, string name, Vector3 pos, Vector3 deckScale, bool innerSideIsSouth, Material bridgeMat, Material stoneMat)
        {
            GameObject root = new GameObject(name);
            root.transform.SetParent(parent, false);
            root.transform.position = pos;

            // Main Walkable Deck (Top surface = pos.y + 0.45f = 8.55f, flush with 8.40m Plateau within 0.15m step!)
            CreatePrim(PrimitiveType.Cube, "WalkableDeck", root.transform, Vector3.zero, deckScale, bridgeMat, true);

            // Sloped stone end-ramps on West (-X) and East (+X) ends burying smoothly into the 8.40m High Plateaus!
            var westRamp = CreatePrim(PrimitiveType.Cube, "WestAbutmentRamp", root.transform, new Vector3(-deckScale.x * 0.5f - 4.5f, -0.18f, 0f), new Vector3(11f, 0.8f, deckScale.z), bridgeMat, true);
            westRamp.transform.localRotation = Quaternion.Euler(0f, 0f, 3.5f);
            var eastRamp = CreatePrim(PrimitiveType.Cube, "EastAbutmentRamp", root.transform, new Vector3(deckScale.x * 0.5f + 4.5f, -0.18f, 0f), new Vector3(11f, 0.8f, deckScale.z), bridgeMat, true);
            eastRamp.transform.localRotation = Quaternion.Euler(0f, 0f, -3.5f);

            float outerZ = (innerSideIsSouth ? 1f : -1f) * (deckScale.z * 0.46f);
            float innerZ = -outerZ;

            // Outer Parapet: continuous full length along the outer chasm edge
            var outerWall = CreatePrim(PrimitiveType.Cube, "ParapetOuter", root.transform, new Vector3(0f, 1.1f, outerZ), new Vector3(deckScale.x, 1.8f, 1.1f), stoneMat, true);
            MarkStaticUnwalkable(outerWall);

            // Inner Parapet: SPLIT WITH A WIDE 16.5m CENTRAL GATEWAY (X = -8.25 .. +8.25) so units turn cleanly onto CrownCauseway!
            float gapHalfWidth = 8.25f;
            float sideLen = (deckScale.x * 0.5f) - gapHalfWidth;
            float sideCenterOffset = gapHalfWidth + sideLen * 0.5f;

            var innerWest = CreatePrim(PrimitiveType.Cube, "ParapetInnerWest", root.transform, new Vector3(-sideCenterOffset, 1.1f, innerZ), new Vector3(sideLen, 1.8f, 1.1f), stoneMat, true);
            var innerEast = CreatePrim(PrimitiveType.Cube, "ParapetInnerEast", root.transform, new Vector3(sideCenterOffset, 1.1f, innerZ), new Vector3(sideLen, 1.8f, 1.1f), stoneMat, true);
            MarkStaticUnwalkable(innerWest);
            MarkStaticUnwalkable(innerEast);

            CreatePrim(PrimitiveType.Cylinder, "WestArchPier", root.transform, new Vector3(-14f, -4.5f, 0f), new Vector3(4.2f, 4.5f, 4.2f), stoneMat, false);
            CreatePrim(PrimitiveType.Cylinder, "EastArchPier", root.transform, new Vector3(14f, -4.5f, 0f), new Vector3(4.2f, 4.5f, 4.2f), stoneMat, false);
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

            // Guardrails inset 10m at each end (length - 20m) so they never block the Bridge T-Junction or Citadel Plaza!
            float railLen = Mathf.Max(10f, length - 20f);
            var pW = CreatePrim(PrimitiveType.Cube, "ParapetWest", root.transform, new Vector3(-width * 0.46f, 1.0f, 0f), new Vector3(0.95f, 1.6f, railLen), stoneMat, true);
            var pE = CreatePrim(PrimitiveType.Cube, "ParapetEast", root.transform, new Vector3(width * 0.46f, 1.0f, 0f), new Vector3(0.95f, 1.6f, railLen), stoneMat, true);
            MarkStaticUnwalkable(pW);
            MarkStaticUnwalkable(pE);

            CreatePrim(PrimitiveType.Cylinder, "MidSupportPier", root.transform, new Vector3(0f, -5.0f, 0f), new Vector3(3.8f, 5.0f, 3.8f), stoneMat, false);
        }

        private static void VerifyNavMeshConnectivity(Terrain ter)
        {
            Vector3[,] testPairs =
            {
                { new Vector3(-96f, 8.4f, 158f), new Vector3(96f, 8.4f, 158f) },  // HighPlateau_NW <-> NorthBridge <-> HighPlateau_NE
                { new Vector3(0f, 8.6f, 158f), new Vector3(0f, 11.2f, 0f) },       // NorthBridge <-> CentralCrown
                { new Vector3(0f, 8.6f, -158f), new Vector3(0f, 11.2f, 0f) },      // SouthBridge <-> CentralCrown
                { new Vector3(-96f, 8.4f, -158f), new Vector3(96f, 8.4f, -158f) }, // HighPlateau_SW <-> SouthBridge <-> HighPlateau_SE
                { new Vector3(-98f, 3.2f, 88f), new Vector3(98f, 3.2f, 88f) },     // Valley_NW <-> NorthShallowFord <-> Valley_NE
                { new Vector3(-192f, 1.0f, 138f), new Vector3(-96f, 8.4f, 152f) }  // OuterShore_NW <-> HighPlateau_NW
            };

            string[] names =
            {
                "North Bridge (West <-> East Plateau)",
                "North Causeway (North Bridge <-> Central Crown)",
                "South Causeway (South Bridge <-> Central Crown)",
                "South Bridge (West <-> East Plateau)",
                "North Shallow River Ford (West <-> East Valley)",
                "Shore Evacuation Ramp (OuterShore_NW <-> HighPlateau_NW)"
            };

            int passed = 0;
            NavMeshPath path = new NavMeshPath();
            for (int i = 0; i < names.Length; i++)
            {
                bool okA = NavMesh.SamplePosition(testPairs[i, 0], out NavMeshHit hitA, 15f, NavMesh.AllAreas);
                bool okB = NavMesh.SamplePosition(testPairs[i, 1], out NavMeshHit hitB, 15f, NavMesh.AllAreas);
                bool connected = okA && okB && NavMesh.CalculatePath(hitA.position, hitB.position, NavMesh.AllAreas, path) && path.status == NavMeshPathStatus.PathComplete;
                if (connected) passed++;
                else Debug.LogWarning($"[NavMesh Check] Route incomplete: {names[i]} (status={(okA && okB ? path.status.ToString() : "NoSample")})");
            }
            Debug.Log($"[NavMesh Connectivity Check] {passed}/{names.Length} key island routes verified PathComplete!");
        }

        private static void BuildShallowFordLandmarks(Transform parent, Material rockMat)
        {
            float[] fordZs = { 88f, -88f };
            for (int i = 0; i < fordZs.Length; i++)
            {
                float fz = fordZs[i];
                GameObject fordRoot = new GameObject($"ShallowRiverFord_{i}");
                fordRoot.transform.SetParent(parent, false);
                fordRoot.transform.position = new Vector3(0f, IslandTerrainRuntime.ShallowFordY, fz);

                // Grounded riverbank boulders framing the shallow ford mouth (buried cleanly in riverbed!)
                var b1 = CreatePrim(PrimitiveType.Cube, "CliffBlocker_FordN", fordRoot.transform, new Vector3(0f, 0.4f, 14.5f), new Vector3(12f, 3.2f, 5f), rockMat, true);
                var b2 = CreatePrim(PrimitiveType.Cube, "CliffBlocker_FordS", fordRoot.transform, new Vector3(0f, 0.4f, -14.5f), new Vector3(12f, 3.2f, 5f), rockMat, true);
                b1.transform.localRotation = Quaternion.Euler(4f, 18f, -3f);
                b2.transform.localRotation = Quaternion.Euler(-4f, -22f, 3f);
                MarkStaticUnwalkable(b1);
                MarkStaticUnwalkable(b2);

                CreateMapLandmarkSign(fordRoot.transform, new Vector3(0f, 4.8f, 0f),
                    "SHALLOW RIVER FORD\n(Open in Temperate • Ambush in Drought • DROWNS IN FLOOD!)",
                    new Color(0.55f, 0.90f, 1.0f), 0.22f);
            }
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
            mod.area = 1; // 1 = Not Walkable during static NavMeshSurface bake!
        }

        private static void AddCarvingObstacle(GameObject go)
        {
            NavMeshObstacle obs = go.GetComponent<NavMeshObstacle>();
            if (obs == null)
                obs = go.AddComponent<NavMeshObstacle>();
            obs.shape = NavMeshObstacleShape.Box;
            obs.size = Vector3.one;
            obs.carving = true;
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
