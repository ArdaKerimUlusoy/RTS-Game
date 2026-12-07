using System.Collections.Generic;
using UnityEngine;

namespace RTS.Gameplay
{
    /// <summary>
    /// Runtime registry of the KayKit art (Medieval Hexagon + Adventurers + Character Animations).
    /// Generated automatically by the editor tool (Tools > RTS > 3. KayKit) into Assets/Resources/KayKitArtLibrary.asset.
    /// Gameplay code never depends on it: if the asset is missing, units/buildings simply keep their graybox visuals.
    /// Team arrays are indexed by team id: 0 = Blue, 1 = Red, 2 = Green, 3 = Yellow (same order as RTSTeamColors).
    /// </summary>
    [CreateAssetMenu(menuName = "RTS/KayKit Art Library", fileName = "KayKitArtLibrary")]
    public class KayKitArtLibrary : ScriptableObject
    {
        public const string ResourcePath = "KayKitArtLibrary";
        public int Version;

        [Header("Characters (Rig_Medium)")]
        public GameObject Knight;
        public GameObject Ranger;
        public GameObject Barbarian;
        public GameObject RogueHooded;

        [Header("Weapons")]
        public GameObject Sword1H;
        public GameObject ShieldTeam;
        public GameObject Bow;
        public GameObject Axe1H;
        public GameObject ShieldRoundTeam;
        public GameObject Dagger;

        [Header("Animator Controllers")]
        public RuntimeAnimatorController VanguardController;
        public RuntimeAnimatorController RangerController;
        public RuntimeAnimatorController RaiderController;
        public RuntimeAnimatorController ScoutController;

        [Header("Materials")]
        public Material TeamMaterial;

        [Header("Team Buildings (Blue, Red, Green, Yellow)")]
        public GameObject[] TownHall = new GameObject[4];
        public GameObject[] NomadYurt = new GameObject[4];
        public GameObject[] WarCamp = new GameObject[4];
        public GameObject[] Hearth = new GameObject[4];
        public GameObject[] Watchtower = new GameObject[4];
        public GameObject[] OutpostFood = new GameObject[4];
        public GameObject[] OutpostTimber = new GameObject[4];
        public GameObject[] OutpostGold = new GameObject[4];
        public GameObject[] Flags = new GameObject[4];

        [Header("Resource Nodes")]
        public GameObject FoodField;
        public GameObject FoodProp;
        public GameObject TimberGrove;
        public GameObject TimberProp;
        public GameObject GoldRock;
        public GameObject GoldProp;
        public GameObject[] WreckProps = new GameObject[0];

        [Header("Sub-Events (Quaternius CC0 animals + KayKit props)")]
        public GameObject Muffalo;
        public RuntimeAnimatorController MuffaloController;
        public GameObject[] CaravanProps = new GameObject[0];
        public GameObject[] DriftwoodProps = new GameObject[0];

        [Header("Nature")]
        public GameObject[] SingleTrees = new GameObject[0];
        public GameObject[] TreeClusters = new GameObject[0];
        public GameObject[] CliffRocks = new GameObject[0];
        public GameObject[] RidgeMountains = new GameObject[0];
        public GameObject[] SmallRocks = new GameObject[0];
        public GameObject[] Hills = new GameObject[0];

        private static KayKitArtLibrary s_instance;
        private static bool s_loaded;

        public static KayKitArtLibrary Instance
        {
            get
            {
                if (!s_loaded || s_instance == null)
                {
                    s_loaded = true;
                    s_instance = Resources.Load<KayKitArtLibrary>(ResourcePath);
                }
                return s_instance;
            }
        }

        public bool HasCharacters => Knight != null && Ranger != null && Barbarian != null && RogueHooded != null;

        public static GameObject ForTeam(GameObject[] set, int team)
        {
            if (set == null || set.Length == 0) return null;
            if (team < 0 || team >= set.Length) team = 0;
            return set[team];
        }
    }

    /// <summary>Shared helpers to spawn KayKit models under graybox visual roots.</summary>
    public static class KayKitSkin
    {
        public enum Fit { Height, Width }

        /// <summary>Disable every graybox renderer below root (KayKit skins are left alone).</summary>
        public static void HidePrimitives(Transform root)
        {
            if (root == null) return;
            Renderer[] rs = root.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < rs.Length; i++)
            {
                if (rs[i] == null || rs[i].GetComponentInParent<KayKitSkinMarker>(true) != null) continue;
                if (rs[i] is LineRenderer || rs[i] is ParticleSystemRenderer) continue;
                rs[i].enabled = false;
            }
        }

        public static bool IsSkin(Component c)
        {
            return c != null && c.GetComponentInParent<KayKitSkinMarker>(true) != null;
        }

        /// <summary>
        /// Instantiates prefab under parent and scales it so that its height (or XZ width) equals targetSize.
        /// Measured in the model's own space, so it works even while the parent is mid pop-in tween.
        /// </summary>
        public static GameObject Spawn(GameObject prefab, Transform parent, Vector3 localPos, float yaw, float targetSize, Fit fit, string name = "KayKitSkin")
        {
            if (prefab == null || parent == null) return null;
            // Keep the importer's root rotation/scale (axis conversion), then add our yaw + uniform fit scale.
            // Measure BEFORE parenting, at the world origin: on network clients the parent is often still at
            // scale ~0 when it spawns (pop-in tween / NetworkTransform), which made parent-space measuring
            // return 0 and left the models at raw FBX size (tiny buildings, invisible units).
            Quaternion baseRot = prefab.transform.localRotation;
            Vector3 baseScale = prefab.transform.localScale;
            Quaternion rot = Quaternion.Euler(0f, yaw, 0f) * baseRot;
            GameObject go = Object.Instantiate(prefab, Vector3.zero, rot);
            go.name = name;
            go.transform.localScale = baseScale;
            StripColliders(go);

            Bounds b = LocalBounds(go.transform, null);
            float measured = fit == Fit.Height ? b.size.y : Mathf.Max(b.size.x, b.size.z);
            float s = measured > 0.0001f ? targetSize / measured : 1f;

            go.transform.SetParent(parent, false);
            go.layer = parent.gameObject.layer;
            go.transform.localPosition = localPos;
            go.transform.localRotation = rot;
            go.transform.localScale = baseScale * s;

            KayKitSkinMarker m = go.GetComponent<KayKitSkinMarker>();
            if (m == null) m = go.AddComponent<KayKitSkinMarker>();
            m.Height = b.size.y * s;
            m.Width = Mathf.Max(b.size.x, b.size.z) * s;
            return go;
        }

        public static void StripColliders(GameObject go)
        {
            Collider[] cs = go.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cs.Length; i++)
            {
                if (Application.isPlaying) Object.Destroy(cs[i]);
                else Object.DestroyImmediate(cs[i]);
            }
        }

        /// <summary>Bounds of all renderers under root, expressed in the local space of 'space' (independent of the space's own scale).</summary>
        public static Bounds LocalBounds(Transform root, Transform space)
        {
            Matrix4x4 toRoot = space != null ? space.worldToLocalMatrix : Matrix4x4.identity;
            bool any = false;
            Bounds acc = new Bounds(Vector3.zero, Vector3.zero);
            Renderer[] rs = root.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < rs.Length; i++)
            {
                Bounds lb;
                Matrix4x4 m;
                if (rs[i] is SkinnedMeshRenderer smr && smr.sharedMesh != null)
                {
                    lb = smr.sharedMesh.bounds;
                    m = toRoot * smr.transform.localToWorldMatrix;
                }
                else
                {
                    MeshFilter mf = rs[i].GetComponent<MeshFilter>();
                    if (mf == null || mf.sharedMesh == null) continue;
                    lb = mf.sharedMesh.bounds;
                    m = toRoot * rs[i].transform.localToWorldMatrix;
                }
                Vector3 c = lb.center, e = lb.extents;
                for (int k = 0; k < 8; k++)
                {
                    Vector3 p = c + new Vector3((k & 1) != 0 ? e.x : -e.x, (k & 2) != 0 ? e.y : -e.y, (k & 4) != 0 ? e.z : -e.z);
                    Vector3 q = m.MultiplyPoint3x4(p);
                    if (!any) { acc = new Bounds(q, Vector3.zero); any = true; }
                    else acc.Encapsulate(q);
                }
            }
            return acc;
        }

        public static Transform FindDeep(Transform root, string name)
        {
            if (root == null) return null;
            if (root.name == name) return root;
            for (int i = 0; i < root.childCount; i++)
            {
                Transform t = FindDeep(root.GetChild(i), name);
                if (t != null) return t;
            }
            return null;
        }

        /// <summary>Attaches a weapon model to a KayKit hand slot ("handslot.r" / "handslot.l").</summary>
        public static Renderer[] AttachToSlot(GameObject prefab, Transform character, string slot)
        {
            if (prefab == null || character == null) return new Renderer[0];
            Transform s = FindDeep(character, slot);
            if (s == null) return new Renderer[0];
            GameObject w = Object.Instantiate(prefab, s, false);
            w.name = prefab.name;
            w.transform.localPosition = Vector3.zero;
            w.transform.localRotation = prefab.transform.localRotation;
            w.transform.localScale = prefab.transform.localScale;
            StripColliders(w);
            return w.GetComponentsInChildren<Renderer>(true);
        }

        public static void SetShadows(GameObject go, bool cast)
        {
            Renderer[] rs = go.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < rs.Length; i++)
                rs[i].shadowCastingMode = cast ? UnityEngine.Rendering.ShadowCastingMode.On : UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        /// <summary>Swaps materials of the given renderers to the flat team material (tinted later via MaterialPropertyBlock).</summary>
        public static void UseTeamMaterial(IList<Renderer> rs, Material teamMat)
        {
            if (teamMat == null || rs == null) return;
            for (int i = 0; i < rs.Count; i++)
            {
                if (rs[i] == null) continue;
                Material[] mats = rs[i].sharedMaterials;
                for (int k = 0; k < mats.Length; k++) mats[k] = teamMat;
                rs[i].sharedMaterials = mats;
            }
        }
    }
}
