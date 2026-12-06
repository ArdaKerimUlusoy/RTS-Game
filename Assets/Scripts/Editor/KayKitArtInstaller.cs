#if UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using RTS.Gameplay;
using RTS.Simulation;

namespace RTS.EditorTools
{
    /// <summary>
    /// One-click (and automatic) KayKit integration:
    ///  1. Configures FBX importers (Generic rigs, looping clips, matte URP materials remapped to the KayKit atlases)
    ///  2. Builds 4 role Animator Controllers (Vanguard/Ranger/Raider/Scout) from KayKit Character Animations (Rig_Medium)
    ///  3. Writes Assets/Resources/KayKitArtLibrary.asset (read at runtime by units, buildings and resource nodes)
    ///  4. Dresses the island scene: KayKit trees in the seasonal groves, rocky cliffs, forested mountain ridges, coastal rocks
    /// Runs automatically after scripts compile (once per version) and from Tools > RTS > 3./4.
    /// </summary>
    [InitializeOnLoad]
    public static class KayKitArtInstaller
    {
        public const int Version = 2;
        private const string ImportStamp = "KayKitImport_v1";

        public const string Root = "Assets/ThirdParty/KayKit";
        private const string Hex = Root + "/Hexagon/Models";
        private const string Adv = Root + "/Adventurers";
        private const string Anim = Root + "/Animations/Rig_Medium";
        private const string GenDir = Root + "/Generated";
        public const string AnimalsRoot = "Assets/ThirdParty/Quaternius/FarmAnimals";
        private const string LibraryPath = "Assets/Resources/KayKitArtLibrary.asset";
        private const string DressingName = "KayKitDressing";

        private static readonly string[] TeamColors = { "blue", "red", "green", "yellow" };

        static KayKitArtInstaller()
        {
            EditorApplication.delayCall += AutoInstall;
            EditorSceneManager.sceneOpened += (scene, mode) => EditorApplication.delayCall += AutoInstall;
        }

        /// <summary>Saves only scenes that already live on disk: never pops a "Save Scene" dialog for Untitled scenes.</summary>
        private static void SaveIfOnDisk()
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene sc = SceneManager.GetSceneAt(i);
                if (sc.isLoaded && sc.isDirty && !string.IsNullOrEmpty(sc.path))
                    EditorSceneManager.SaveScene(sc);
            }
        }

        private static void AutoInstall()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                EditorApplication.delayCall += AutoInstall;
                return;
            }
            if (!AssetDatabase.IsValidFolder(Root)) return;

            KayKitArtLibrary lib = AssetDatabase.LoadAssetAtPath<KayKitArtLibrary>(LibraryPath);
            if (lib == null || lib.Version < Version)
            {
                Debug.Log("[KayKit] Installing KayKit art (importers, animators, art library)...");
                InstallArt();
            }

            Transform dressing = FindDressing();
            if (FindRuntime() != null && (dressing == null || dressing.Find(KayKitHexTerrainBuilder.TerrainRootName) == null))
            {
                DressActiveScene();
                SaveIfOnDisk();
            }
        }

        [MenuItem("Tools/RTS/3. KayKit: Re-import & Rebuild Art Library")]
        public static void InstallArtMenu()
        {
            InstallArt(force: true);
        }

        [MenuItem("Tools/RTS/4. KayKit: Re-dress Island Scene")]
        public static void RedressMenu()
        {
            if (EditorApplication.isPlaying) { Debug.LogWarning("Stop Play Mode first."); return; }
            DressActiveScene();
            SaveIfOnDisk();
        }

        // =====================================================================
        // 1. IMPORTERS + MATERIALS
        // =====================================================================
        public static void InstallArt(bool force = false)
        {
            if (!AssetDatabase.IsValidFolder(Root))
            {
                Debug.LogWarning("[KayKit] " + Root + " not found.");
                return;
            }
            EnsureFolder(GenDir);
            EnsureFolder("Assets/Resources");

            Dictionary<string, Material> mats = CreateMaterials();
            ConfigureImporters(mats, force);
            BuildLibrary(mats);
            AssetDatabase.SaveAssets();
            Debug.Log("[KayKit] Art library ready: " + LibraryPath);
        }

        private static Dictionary<string, Material> CreateMaterials()
        {
            var result = new Dictionary<string, Material>();
            result["hexagons_medieval"] = GetOrCreateMat("hexagons_medieval", Root + "/Hexagon/Textures/hexagons_medieval.png");
            string[] chars = { "knight", "ranger", "barbarian", "rogue", "mage" };
            foreach (string c in chars)
                result[c] = GetOrCreateMat(c, $"{Adv}/Textures/{c}_texture.png");
            result["team"] = GetOrCreateMat("KK_TeamFlat", null);
            // Muffalo (Quaternius cow recoloured as a shaggy brown buffalo)
            result["mufFur"] = Tint(GetOrCreateMat("KK_MuffaloFur", null), new Color(0.36f, 0.24f, 0.15f));
            result["mufMane"] = Tint(GetOrCreateMat("KK_MuffaloMane", null), new Color(0.16f, 0.11f, 0.08f));
            result["mufHorn"] = Tint(GetOrCreateMat("KK_MuffaloHorn", null), new Color(0.80f, 0.74f, 0.62f));
            return result;
        }

        private static Material Tint(Material m, Color c)
        {
            m.SetColor("_BaseColor", c);
            m.color = c;
            EditorUtility.SetDirty(m);
            return m;
        }

        private static Material GetOrCreateMat(string name, string texPath)
        {
            string path = $"{GenDir}/{name}.mat";
            Material m = AssetDatabase.LoadAssetAtPath<Material>(path);
            Shader sh = Shader.Find("Universal Render Pipeline/Lit");
            if (sh == null) sh = Shader.Find("Standard");
            if (m == null)
            {
                m = new Material(sh) { name = name };
                AssetDatabase.CreateAsset(m, path);
            }
            else if (m.shader != sh) m.shader = sh;

            Texture2D tex = string.IsNullOrEmpty(texPath) ? null : AssetDatabase.LoadAssetAtPath<Texture2D>(texPath);
            if (tex != null)
            {
                m.SetTexture("_BaseMap", tex);
                m.mainTexture = tex;
            }
            m.SetColor("_BaseColor", Color.white);
            m.color = Color.white;
            // Project convention: 100% matte (no sun glare on a top-down RTS camera)
            m.SetFloat("_Smoothness", 0f);
            m.SetFloat("_Metallic", 0f);
            m.SetFloat("_SpecularHighlights", 0f);
            m.SetFloat("_EnvironmentReflections", 0f);
            m.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
            m.EnableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
            m.enableInstancing = true;
            EditorUtility.SetDirty(m);
            return m;
        }

        private static void ConfigureImporters(Dictionary<string, Material> mats, bool force)
        {
            var folders = new List<string> { Root };
            if (AssetDatabase.IsValidFolder(AnimalsRoot)) folders.Add(AnimalsRoot);
            string[] guids = AssetDatabase.FindAssets("t:Model", folders.ToArray());
            var toReimport = new List<ModelImporter>();

            foreach (string g in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(g);
                ModelImporter mi = AssetImporter.GetAtPath(path) as ModelImporter;
                if (mi == null) continue;
                if (!force && mi.userData == ImportStamp) continue;

                bool isAnimal = path.StartsWith(AnimalsRoot);
                bool isAnim = path.StartsWith(Anim);
                bool isChar = path.StartsWith(Adv + "/Characters");
                bool isHex = path.StartsWith(Hex);

                mi.importCameras = false;
                mi.importLights = false;
                mi.addCollider = false;
                mi.isReadable = false;
                mi.importVisibility = false;

                if (isAnimal)
                {
                    mi.animationType = ModelImporterAnimationType.Generic;
                    mi.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
                    mi.importAnimation = true;
                    mi.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription;
                    ModelImporterClipAnimation[] clips = mi.defaultClipAnimations;
                    for (int i = 0; i < clips.Length; i++)
                    {
                        string n = ShortClipName(clips[i].name);
                        clips[i].name = n;
                        clips[i].loopTime = n == "Idle" || n.StartsWith("Walk") || n == "Run";
                        clips[i].lockRootPositionXZ = true;
                    }
                    mi.clipAnimations = clips;
                    mi.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), "White"), mats["mufFur"]);
                    mi.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), "Black"), mats["mufMane"]);
                    mi.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), "Pink"), mats["mufHorn"]);
                    mi.userData = ImportStamp;
                    toReimport.Add(mi);
                    continue;
                }

                if (isAnim)
                {
                    mi.animationType = ModelImporterAnimationType.Generic;
                    mi.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
                    mi.importAnimation = true;
                    mi.materialImportMode = ModelImporterMaterialImportMode.None;
                    ModelImporterClipAnimation[] clips = mi.defaultClipAnimations;
                    for (int i = 0; i < clips.Length; i++)
                    {
                        string n = ShortClipName(clips[i].name);
                        clips[i].name = n;
                        clips[i].loopTime = IsLooping(n);
                        clips[i].lockRootRotation = true;
                        clips[i].lockRootHeightY = false;
                        clips[i].lockRootPositionXZ = true;
                    }
                    mi.clipAnimations = clips;
                }
                else if (isChar)
                {
                    mi.animationType = ModelImporterAnimationType.Generic;
                    mi.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
                    mi.importAnimation = false;
                    mi.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription;
                }
                else
                {
                    mi.animationType = ModelImporterAnimationType.None;
                    mi.importAnimation = false;
                    mi.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription;
                }

                if (!isAnim)
                {
                    // Remap every embedded material to our matte URP atlas materials
                    var names = new HashSet<string> { "hexagons_medieval", "knight", "ranger", "barbarian", "rogue", "mage", "Character_Material" };
                    foreach (Object o in AssetDatabase.LoadAllAssetsAtPath(path))
                        if (o is Material em) names.Add(em.name);
                    string fileHint = System.IO.Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
                    foreach (string n in names)
                    {
                        Material target = PickMaterial(n, fileHint, isHex, mats);
                        if (target != null)
                            mi.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), n), target);
                    }
                }

                mi.userData = ImportStamp;
                toReimport.Add(mi);
            }

            if (toReimport.Count == 0) return;
            try
            {
                AssetDatabase.StartAssetEditing();
                for (int i = 0; i < toReimport.Count; i++)
                {
                    EditorUtility.DisplayProgressBar("KayKit", "Re-importing " + toReimport[i].assetPath, i / (float)toReimport.Count);
                    toReimport[i].SaveAndReimport();
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
                EditorUtility.ClearProgressBar();
            }
            AssetDatabase.Refresh();
        }

        private static Material PickMaterial(string matName, string fileHint, bool isHex, Dictionary<string, Material> mats)
        {
            if (isHex) return mats["hexagons_medieval"];
            string n = matName.ToLowerInvariant();
            foreach (string c in new[] { "knight", "ranger", "barbarian", "rogue", "mage" })
                if (n.Contains(c)) return mats[c];
            foreach (string c in new[] { "knight", "ranger", "barbarian", "rogue", "mage" })
                if (fileHint.Contains(c)) return mats[c];
            if (n.Contains("hexagon")) return mats["hexagons_medieval"];
            return mats["knight"]; // weapons & props share the adventurer atlases
        }

        private static string ShortClipName(string n)
        {
            int bar = n.LastIndexOf('|');
            return bar >= 0 ? n.Substring(bar + 1) : n;
        }

        private static bool IsLooping(string n)
        {
            return n.Contains("Idle") || n.StartsWith("Walking") || n.StartsWith("Running") || n.Contains("Blocking")
                || n.Contains("Aiming") || n.StartsWith("Sneaking") || n.StartsWith("Crouching") || n.EndsWith("ing_A") || n.EndsWith("ing_B");
        }

        // =====================================================================
        // 2. ANIMATOR CONTROLLERS
        // =====================================================================
        private static Dictionary<string, AnimationClip> s_clips;

        private static AnimationClip Clip(params string[] names)
        {
            if (s_clips == null)
            {
                s_clips = new Dictionary<string, AnimationClip>();
                string[] guids = AssetDatabase.FindAssets("t:Model", new[] { Anim });
                foreach (string g in guids)
                {
                    string p = AssetDatabase.GUIDToAssetPath(g);
                    foreach (Object o in AssetDatabase.LoadAllAssetsAtPath(p))
                    {
                        if (o is AnimationClip c && !c.name.StartsWith("__preview__"))
                        {
                            string k = ShortClipName(c.name);
                            if (!s_clips.ContainsKey(k)) s_clips[k] = c;
                        }
                    }
                }
            }
            foreach (string n in names)
                if (s_clips.TryGetValue(n, out AnimationClip c)) return c;
            return null;
        }

        private static AnimatorController BuildController(string name, string[] idle, string[] walk, string[] run, string[] attack, string[] hit)
        {
            string path = $"{GenDir}/KK_{name}.controller";
            AssetDatabase.DeleteAsset(path);
            AnimatorController ac = AnimatorController.CreateAnimatorControllerAtPath(path);
            ac.AddParameter("Speed", AnimatorControllerParameterType.Float);
            ac.AddParameter("MoveMul", AnimatorControllerParameterType.Float);
            ac.AddParameter("Attack", AnimatorControllerParameterType.Trigger);
            ac.AddParameter("Hit", AnimatorControllerParameterType.Trigger);
            AnimatorControllerParameter[] ps = ac.parameters;
            for (int i = 0; i < ps.Length; i++) if (ps[i].name == "MoveMul") ps[i].defaultFloat = 1f;
            ac.parameters = ps;

            AnimatorStateMachine sm = ac.layers[0].stateMachine;

            AnimatorState loco = ac.CreateBlendTreeInController("Locomotion", out BlendTree tree, 0);
            tree.blendType = BlendTreeType.Simple1D;
            tree.blendParameter = "Speed";
            tree.useAutomaticThresholds = false;
            AnimationClip cIdle = Clip(idle), cWalk = Clip(walk), cRun = Clip(run);
            if (cIdle != null) tree.AddChild(cIdle, 0f);
            if (cWalk != null) tree.AddChild(cWalk, 2.0f);
            if (cRun != null) tree.AddChild(cRun, 6.5f);
            loco.speedParameterActive = true;
            loco.speedParameter = "MoveMul";
            sm.defaultState = loco;

            AnimatorState atk = sm.AddState("Attack", new Vector3(300, 0, 0));
            atk.motion = Clip(attack);
            AnimatorStateTransition toAtk = sm.AddAnyStateTransition(atk);
            toAtk.AddCondition(AnimatorConditionMode.If, 0f, "Attack");
            toAtk.hasExitTime = false;
            toAtk.duration = 0.06f;
            toAtk.canTransitionToSelf = true;
            AnimatorStateTransition atkBack = atk.AddTransition(loco);
            atkBack.hasExitTime = true;
            atkBack.exitTime = 0.85f;
            atkBack.duration = 0.15f;

            AnimatorState hitS = sm.AddState("Hit", new Vector3(300, 120, 0));
            hitS.motion = Clip(hit);
            AnimatorStateTransition toHit = sm.AddAnyStateTransition(hitS);
            toHit.AddCondition(AnimatorConditionMode.If, 0f, "Hit");
            toHit.hasExitTime = false;
            toHit.duration = 0.05f;
            toHit.canTransitionToSelf = false;
            AnimatorStateTransition hitBack = hitS.AddTransition(loco);
            hitBack.hasExitTime = true;
            hitBack.exitTime = 0.8f;
            hitBack.duration = 0.12f;

            EditorUtility.SetDirty(ac);
            return ac;
        }

        private static AnimatorController BuildAnimalController(string name, string fbxPath)
        {
            var clips = new Dictionary<string, AnimationClip>();
            foreach (Object o in AssetDatabase.LoadAllAssetsAtPath(fbxPath))
                if (o is AnimationClip c && !c.name.StartsWith("__preview__")) clips[ShortClipName(c.name)] = c;
            AnimationClip Get(params string[] ns) { foreach (string nm in ns) if (clips.TryGetValue(nm, out AnimationClip found)) return found; return null; }

            string path = $"{GenDir}/KK_{name}.controller";
            AssetDatabase.DeleteAsset(path);
            AnimatorController ac = AnimatorController.CreateAnimatorControllerAtPath(path);
            ac.AddParameter("Speed", AnimatorControllerParameterType.Float);
            AnimatorState loco = ac.CreateBlendTreeInController("Graze", out BlendTree tree, 0);
            tree.blendType = BlendTreeType.Simple1D;
            tree.blendParameter = "Speed";
            tree.useAutomaticThresholds = false;
            AnimationClip idle = Get("Idle"), walk = Get("WalkSlow", "Walk"), trot = Get("Walk", "Run");
            if (idle != null) tree.AddChild(idle, 0f);
            if (walk != null) tree.AddChild(walk, 1.2f);
            if (trot != null && trot != walk) tree.AddChild(trot, 3.0f);
            ac.layers[0].stateMachine.defaultState = loco;
            EditorUtility.SetDirty(ac);
            return ac;
        }

        // =====================================================================
        // 3. ART LIBRARY ASSET
        // =====================================================================
        private static GameObject M(string relPath)
        {
            GameObject go = AssetDatabase.LoadAssetAtPath<GameObject>($"{Root}/{relPath}.fbx");
            if (go == null) Debug.LogWarning("[KayKit] Missing model: " + relPath);
            return go;
        }

        private static GameObject[] Team(string pattern)
        {
            var arr = new GameObject[4];
            for (int i = 0; i < 4; i++) arr[i] = M(string.Format(pattern, TeamColors[i]));
            return arr;
        }

        private static void BuildLibrary(Dictionary<string, Material> mats)
        {
            s_clips = null;
            KayKitArtLibrary lib = AssetDatabase.LoadAssetAtPath<KayKitArtLibrary>(LibraryPath);
            if (lib == null)
            {
                lib = ScriptableObject.CreateInstance<KayKitArtLibrary>();
                AssetDatabase.CreateAsset(lib, LibraryPath);
            }

            lib.Knight = M("Adventurers/Characters/Knight");
            lib.Ranger = M("Adventurers/Characters/Ranger");
            lib.Barbarian = M("Adventurers/Characters/Barbarian");
            lib.RogueHooded = M("Adventurers/Characters/Rogue_Hooded");

            lib.Sword1H = M("Adventurers/Weapons/sword_1handed");
            lib.ShieldTeam = M("Adventurers/Weapons/shield_badge_color");
            lib.Bow = M("Adventurers/Weapons/bow_withString");
            lib.Axe1H = M("Adventurers/Weapons/axe_1handed");
            lib.ShieldRoundTeam = M("Adventurers/Weapons/shield_round_color");
            lib.Dagger = M("Adventurers/Weapons/dagger");

            lib.VanguardController = BuildController("Vanguard",
                new[] { "Idle_A" }, new[] { "Walking_A" }, new[] { "Running_A" },
                new[] { "Melee_1H_Attack_Chop", "Melee_1H_Attack_Slice_Diagonal" }, new[] { "Hit_A" });
            lib.RangerController = BuildController("Ranger",
                new[] { "Ranged_Bow_Idle", "Idle_A" }, new[] { "Walking_B", "Walking_A" }, new[] { "Running_HoldingBow", "Running_A" },
                new[] { "Ranged_Bow_Release", "Ranged_Bow_Draw", "Ranged_2H_Shoot" }, new[] { "Hit_B", "Hit_A" });
            lib.RaiderController = BuildController("Raider",
                new[] { "Idle_B", "Idle_A" }, new[] { "Walking_A" }, new[] { "Running_A" },
                new[] { "Melee_1H_Attack_Slice_Diagonal", "Melee_1H_Attack_Chop" }, new[] { "Hit_A" });
            lib.ScoutController = BuildController("Scout",
                new[] { "Idle_B", "Idle_A" }, new[] { "Walking_C", "Walking_A" }, new[] { "Running_B", "Running_A" },
                new[] { "Melee_Dualwield_Attack_Stab", "Melee_1H_Attack_Stab" }, new[] { "Hit_B", "Hit_A" });

            lib.TeamMaterial = mats["team"];

            lib.Muffalo = AssetDatabase.LoadAssetAtPath<GameObject>(AnimalsRoot + "/Cow.fbx");
            lib.MuffaloController = lib.Muffalo != null ? BuildAnimalController("Muffalo", AnimalsRoot + "/Cow.fbx") : null;
            lib.CaravanProps = new[]
            {
                M("Hexagon/Models/decoration/props/wheelbarrow"), M("Hexagon/Models/decoration/props/crate_long_A"),
                M("Hexagon/Models/decoration/props/crate_B_big"), M("Hexagon/Models/decoration/props/barrel"),
                M("Hexagon/Models/decoration/props/sack")
            };
            lib.DriftwoodProps = new[]
            {
                M("Hexagon/Models/decoration/props/resource_lumber"), M("Hexagon/Models/decoration/props/resource_lumber"),
                M("Hexagon/Models/decoration/props/pallet"), M("Hexagon/Models/decoration/nature/tree_single_A_cut"),
                M("Hexagon/Models/decoration/props/resource_lumber")
            };

            lib.TownHall = Team("Hexagon/Models/buildings/{0}/building_castle_{0}");
            lib.NomadYurt = Team("Hexagon/Models/buildings/{0}/building_home_A_{0}");
            lib.WarCamp = Team("Hexagon/Models/buildings/{0}/building_barracks_{0}");
            lib.Hearth = Team("Hexagon/Models/buildings/{0}/building_tavern_{0}");
            lib.Watchtower = Team("Hexagon/Models/buildings/{0}/building_tower_A_{0}");
            lib.OutpostFood = Team("Hexagon/Models/buildings/{0}/building_windmill_{0}");
            lib.OutpostTimber = Team("Hexagon/Models/buildings/{0}/building_lumbermill_{0}");
            lib.OutpostGold = Team("Hexagon/Models/buildings/{0}/building_mine_{0}");
            lib.Flags = Team("Hexagon/Models/decoration/props/flag_{0}");

            lib.FoodField = M("Hexagon/Models/buildings/neutral/building_grain");
            lib.FoodProp = M("Hexagon/Models/decoration/props/sack");
            lib.TimberGrove = M("Hexagon/Models/decoration/nature/trees_B_large");
            lib.TimberProp = M("Hexagon/Models/decoration/props/resource_lumber");
            lib.GoldRock = M("Hexagon/Models/decoration/nature/mountain_C");
            lib.GoldProp = M("Hexagon/Models/decoration/props/resource_stone");
            lib.WreckProps = new[]
            {
                M("Hexagon/Models/decoration/props/crate_A_big"), M("Hexagon/Models/decoration/props/barrel"),
                M("Hexagon/Models/decoration/props/crate_open"), M("Hexagon/Models/decoration/props/crate_long_A")
            };

            string nat = "Hexagon/Models/decoration/nature/";
            lib.SingleTrees = new[] { M(nat + "tree_single_A"), M(nat + "tree_single_B") };
            lib.TreeClusters = new[] { M(nat + "trees_A_large"), M(nat + "trees_A_medium"), M(nat + "trees_B_large"), M(nat + "trees_B_medium") };
            lib.CliffRocks = new[] { M(nat + "mountain_A"), M(nat + "mountain_B"), M(nat + "mountain_C") };
            lib.RidgeMountains = new[] { M(nat + "mountain_A_grass_trees"), M(nat + "mountain_B_grass_trees"), M(nat + "mountain_C_grass_trees"), M(nat + "mountain_B_grass") };
            lib.SmallRocks = new[] { M(nat + "rock_single_A"), M(nat + "rock_single_B"), M(nat + "rock_single_C"), M(nat + "rock_single_D"), M(nat + "rock_single_E") };
            lib.Hills = new[] { M(nat + "hills_A_trees"), M(nat + "hills_B_trees"), M(nat + "hills_C_trees") };

            lib.Version = Version;
            EditorUtility.SetDirty(lib);
            AssetDatabase.SaveAssets();
        }

        // =====================================================================
        // 4. SCENE DRESSING (visual only: no colliders, ignored by NavMesh bake)
        // =====================================================================
        private static IslandTerrainRuntime FindRuntime() => Object.FindFirstObjectByType<IslandTerrainRuntime>();

        private static Transform FindDressing()
        {
            IslandTerrainRuntime rt = FindRuntime();
            return rt == null ? null : rt.transform.Find(DressingName);
        }

        public static void DressActiveScene()
        {
            IslandTerrainRuntime rt = FindRuntime();
            KayKitArtLibrary lib = AssetDatabase.LoadAssetAtPath<KayKitArtLibrary>(LibraryPath);
            if (rt == null || lib == null || rt.SculptedTerrain == null) return;

            Transform old = rt.transform.Find(DressingName);
            if (old != null) Object.DestroyImmediate(old.gameObject);

            GameObject root = new GameObject(DressingName);
            root.transform.SetParent(rt.transform, false);
            var navMod = root.AddComponent<Unity.AI.Navigation.NavMeshModifier>();
            navMod.ignoreFromBuild = true;

            // KayKit hexagon terrain (replaces the smooth terrain surface visually)
            Material atlas = AssetDatabase.LoadAssetAtPath<Material>(GenDir + "/hexagons_medieval.mat");
            string sceneName = SceneManager.GetActiveScene().name;
            if (string.IsNullOrEmpty(sceneName)) sceneName = "Untitled";
            s_grid = null;
            if (atlas != null)
                s_grid = KayKitHexTerrainBuilder.Build(rt, atlas, root.transform, $"{GenDir}/KK_HexTerrain_{sceneName}.asset");
            ApplyKayKitWater(rt);

            System.Random rng = new System.Random(4242);
            int trees = DressForestGroves(rt, lib, rng);
            int rocks = ScatterTerrainDecor(rt, lib, root.transform, rng);

            EditorUtility.SetDirty(rt);
            EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
            Debug.Log($"[KayKit] Island dressed: {trees} KayKit trees, {rocks} rocks/mountains/props.");
        }

        private static float R(System.Random r, float a, float b) => a + (float)r.NextDouble() * (b - a);
        private static T Pick<T>(System.Random r, T[] arr) => arr[r.Next(arr.Length)];

        private static GameObject Place(GameObject prefab, Transform parent, Vector3 worldPos, float yaw, float size, KayKitSkin.Fit fit, string name, bool isStatic)
        {
            if (prefab == null) return null;
            GameObject go = KayKitSkin.Spawn(prefab, parent, Vector3.zero, yaw, size, fit, name);
            go.transform.position = worldPos;
            foreach (Renderer r in go.GetComponentsInChildren<Renderer>(true))
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            if (isStatic)
                GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccluderStatic | StaticEditorFlags.OccludeeStatic);
            return go;
        }

        /// <summary>Replaces each graybox PineTree with a KayKit tree (kept in ForestCanopies so seasons still animate them).</summary>
        private static int DressForestGroves(IslandTerrainRuntime rt, KayKitArtLibrary lib, System.Random rng)
        {
            Transform groves = rt.transform.Find("SeasonalForestGroves");
            if (groves == null) return 0;
            var canopies = new List<GameObject>();
            int count = 0;

            var centers = new List<Vector3>();
            for (int i = 0; i < groves.childCount; i++)
            {
                Transform pine = groves.GetChild(i);
                if (!pine.name.StartsWith("PineTree")) continue;

                foreach (KayKitSkinMarker m in pine.GetComponentsInChildren<KayKitSkinMarker>(true))
                    Object.DestroyImmediate(m.gameObject);
                foreach (Renderer r in pine.GetComponentsInChildren<Renderer>(true))
                    r.enabled = false;
                Vector3 pp = pine.position;
                pp.y = SampleY(rt, pp);
                pine.position = pp;

                bool cluster = rng.NextDouble() < 0.35;
                GameObject prefab = cluster ? Pick(rng, lib.TreeClusters) : Pick(rng, lib.SingleTrees);
                float size = cluster ? R(rng, 6.5f, 8.5f) : R(rng, 5.2f, 6.6f);
                GameObject t = KayKitSkin.Spawn(prefab, pine, Vector3.zero, R(rng, 0f, 360f), size,
                    cluster ? KayKitSkin.Fit.Width : KayKitSkin.Fit.Height, "KayKitTree");
                if (t == null) continue;
                canopies.Add(t);
                centers.Add(pine.position);
                count++;
            }

            // Thicken every grove a little with extra single trees around the originals
            for (int i = 0; i < centers.Count; i += 2)
            {
                Vector3 c = centers[i];
                Vector3 p = c + new Vector3(R(rng, -6f, 6f), 0f, R(rng, -6f, 6f));
                p.y = SampleY(rt, p);
                GameObject extra = Place(Pick(rng, lib.SingleTrees), groves, p, R(rng, 0f, 360f), R(rng, 4.6f, 6.0f), KayKitSkin.Fit.Height, "KayKitTreeExtra", false);
                if (extra != null) { canopies.Add(extra); count++; }
            }

            rt.ForestCanopies = canopies;
            return count;
        }

        private static KayKitHexTerrainBuilder.Grid s_grid;

        private static float SampleY(IslandTerrainRuntime rt, Vector3 p)
        {
            Terrain t = rt.SculptedTerrain;
            float y = t.SampleHeight(p) + t.transform.position.y;
            return s_grid != null ? s_grid.Height(p.x, p.z, y) : y;
        }

        /// <summary>KayKit-blue matte water for the ocean and the river strip.</summary>
        private static void ApplyKayKitWater(IslandTerrainRuntime rt)
        {
            Material ocean = GetOrCreateMat("KK_WaterOcean", null);
            ocean.SetColor("_BaseColor", new Color(0.16f, 0.55f, 0.84f));
            ocean.color = new Color(0.16f, 0.55f, 0.84f);
            Material river = GetOrCreateMat("KK_WaterRiver", null);
            river.SetColor("_BaseColor", new Color(0.27f, 0.66f, 0.90f));
            river.color = new Color(0.27f, 0.66f, 0.90f);
            EditorUtility.SetDirty(ocean);
            EditorUtility.SetDirty(river);
            if (rt.WaterPlane != null && rt.WaterPlane.GetComponent<Renderer>() != null) rt.WaterPlane.GetComponent<Renderer>().sharedMaterial = ocean;
            if (rt.RiverWaterStrip != null && rt.RiverWaterStrip.GetComponent<Renderer>() != null) rt.RiverWaterStrip.GetComponent<Renderer>().sharedMaterial = river;
        }

        private static bool InCorridor(float x, float z)
        {
            float ax = Mathf.Abs(x), az = Mathf.Abs(z);
            if (Mathf.Abs(ax - 96f) < 16f && Mathf.Abs(az - 105f) < 16f) return true;   // mountain pass canyons
            if (ax < 62f && az > 144f && az < 174f) return true;                         // stone choke bridges
            if (ax < 12f && az < 160f) return true;                                      // crown causeways
            if (ax < 42f && az > 74f && az < 102f) return true;                          // shallow fords
            if (ax < 24f && az < 24f) return true;                                       // crown citadel top
            return false;
        }

        private static int ScatterTerrainDecor(IslandTerrainRuntime rt, KayKitArtLibrary lib, Transform root, System.Random rng)
        {
            Terrain ter = rt.SculptedTerrain;
            TerrainData td = ter.terrainData;
            Vector3 o = ter.transform.position;
            Vector3 size = td.size;

            Transform cliffs = new GameObject("CliffRocks").transform; cliffs.SetParent(root, false);
            Transform ridges = new GameObject("RidgeMountains").transform; ridges.SetParent(root, false);
            Transform coast = new GameObject("CoastRocks").transform; coast.SetParent(root, false);
            Transform meadow = new GameObject("MeadowDecor").transform; meadow.SetParent(root, false);

            var zoneCenters = new List<Vector2>();
            foreach (MapZoneDef z in new IslandMapTopology().Zones) zoneCenters.Add(new Vector2(z.WorldX, z.WorldZ));

            int placed = 0;
            const float step = 6.5f;
            for (float x = o.x + 3f; x < o.x + size.x - 3f; x += step)
            {
                for (float z = o.z + 3f; z < o.z + size.z - 3f; z += step)
                {
                    float jx = x + R(rng, -2.2f, 2.2f), jz = z + R(rng, -2.2f, 2.2f);
                    float nx = (jx - o.x) / size.x, nz = (jz - o.z) / size.z;
                    float steep = td.GetSteepness(nx, nz);
                    Vector3 p = new Vector3(jx, 0f, jz);
                    float h = SampleY(rt, p);
                    p.y = h;
                    bool corridor = InCorridor(jx, jz);
                    double roll = rng.NextDouble();

                    // Forested peaks along the high ridge walls (like the dark rock walls in the overview)
                    if (h > 14.0f && !corridor)
                    {
                        if (roll < 0.20f)
                        {
                            Place(Pick(rng, lib.RidgeMountains), ridges, p + Vector3.down * 0.8f, R(rng, 0f, 360f), R(rng, 8f, 11.5f), KayKitSkin.Fit.Width, "Ridge", true);
                            placed++;
                        }
                        continue;
                    }

                    // Rocky outcrops on every steep cliff face (plateau rims, river gorge banks, crown hill)
                    if (steep > 38f && !corridor)
                    {
                        if (roll < 0.30f)
                        {
                            bool nearRiver = Mathf.Abs(jx) < 62f;
                            float w = nearRiver ? R(rng, 3.0f, 4.2f) : R(rng, 4.2f, 6.8f);
                            Place(Pick(rng, lib.CliffRocks), cliffs, p + Vector3.down * 0.7f, R(rng, 0f, 360f), w, KayKitSkin.Fit.Width, "CliffRock", true);
                            placed++;
                        }
                        continue;
                    }

                    if (corridor || steep > 18f) continue;

                    bool nearZone = false;
                    for (int k = 0; k < zoneCenters.Count && !nearZone; k++)
                        if ((zoneCenters[k] - new Vector2(jx, jz)).sqrMagnitude < 26f * 26f) nearZone = true;

                    // Beach boulders along the outer shore
                    if (h > -0.3f && h < 1.25f && Mathf.Abs(jx) > 70f)
                    {
                        if (roll < 0.045f && !nearZone)
                        {
                            Place(Pick(rng, lib.SmallRocks), coast, p, R(rng, 0f, 360f), R(rng, 1.8f, 3.4f), KayKitSkin.Fit.Width, "CoastRock", true);
                            placed++;
                        }
                        continue;
                    }

                    // Sparse meadow rocks & lone trees on valleys / plateaus (kept away from zone centres = bases & nodes)
                    if (h > 2.4f && h < 12.5f && Mathf.Abs(jx) > 64f && !nearZone)
                    {
                        if (roll < 0.010f)
                        {
                            Place(Pick(rng, lib.SmallRocks), meadow, p, R(rng, 0f, 360f), R(rng, 1.4f, 2.6f), KayKitSkin.Fit.Width, "MeadowRock", true);
                            placed++;
                        }
                        else if (roll < 0.016f)
                        {
                            GameObject t = Place(Pick(rng, lib.SingleTrees), meadow, p, R(rng, 0f, 360f), R(rng, 4.4f, 5.8f), KayKitSkin.Fit.Height, "MeadowTree", false);
                            if (t != null) { rt.ForestCanopies.Add(t); placed++; }
                        }
                    }
                }
            }
            return placed;
        }

        private static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            string parent = System.IO.Path.GetDirectoryName(path).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, System.IO.Path.GetFileName(path));
        }
    }
}
#endif
