using System.Collections.Generic;
using System.Reflection;
using Unity.Netcode;
using UnityEngine;

namespace RTS.Gameplay
{
    /// <summary>
    /// Gives every network prefab a GlobalObjectIdHash derived from its NAME, applied at runtime on every machine
    /// before Netcode starts. Host and clients then always agree on prefab ids, no matter how stale the hash stored
    /// in the .prefab file is (git merges, prefab generator scripts, a Build made before a prefab change...).
    ///
    /// Fixes: "[Netcode] Failed to create object locally. [globalObjectIdHash=...] NetworkPrefab could not be found"
    /// on joining players. Also makes sure the 8 game prefabs from RTSMatchManager are registered with the
    /// NetworkManager. In the editor the original values are restored when play mode ends, so nothing is saved.
    /// </summary>
    public static class NetworkPrefabIds
    {
        private static readonly FieldInfo s_hashField =
            typeof(NetworkObject).GetField("GlobalObjectIdHash", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

#if UNITY_EDITOR
        private static readonly Dictionary<NetworkObject, uint> s_original = new Dictionary<NetworkObject, uint>();

        [UnityEditor.InitializeOnLoadMethod]
        private static void HookPlayMode()
        {
            UnityEditor.EditorApplication.playModeStateChanged += state =>
            {
                if (state != UnityEditor.PlayModeStateChange.EnteredEditMode) return;
                foreach (var kv in s_original)
                    if (kv.Key != null) s_hashField.SetValue(kv.Key, kv.Value);
                s_original.Clear();
            };
        }
#endif

        /// <summary>Idempotent. Call before StartHost / StartClient (MainMenuUI does it on Awake and before every start).</summary>
        public static void Apply()
        {
            if (s_hashField == null)
            {
                Debug.LogWarning("[RTS] NetworkObject.GlobalObjectIdHash alanı bulunamadı; prefab kimlikleri sabitlenemedi.");
                return;
            }

            var prefabs = new List<GameObject>();
            var seen = new HashSet<GameObject>();

            RTSMatchManager mgr = Object.FindFirstObjectByType<RTSMatchManager>(FindObjectsInactive.Include);
            GameObject[] gamePrefabs = mgr == null ? new GameObject[0] : new[]
            {
                mgr.UnitPrefab, mgr.TownHallPrefab, mgr.YurtPrefab, mgr.WarCampPrefab,
                mgr.HearthPrefab, mgr.WatchtowerPrefab, mgr.ResourceNodePrefab, mgr.SubEventPrefab
            };
            foreach (GameObject g in gamePrefabs) Add(prefabs, seen, g);

            NetworkManager nm = NetworkManager.Singleton != null ? NetworkManager.Singleton : Object.FindFirstObjectByType<NetworkManager>();
            NetworkPrefabs registry = nm != null && nm.NetworkConfig != null ? nm.NetworkConfig.Prefabs : null;
            if (registry != null)
            {
                if (registry.Prefabs != null)
                    foreach (NetworkPrefab np in registry.Prefabs)
                        if (np != null) Add(prefabs, seen, np.Prefab);
                if (registry.NetworkPrefabsLists != null)
                    foreach (NetworkPrefabsList list in registry.NetworkPrefabsLists)
                        if (list != null)
                            foreach (NetworkPrefab np in list.PrefabList)
                                if (np != null) Add(prefabs, seen, np.Prefab);
            }

            // Sort by name so every machine assigns the same ids even if two names would collide
            prefabs.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
            var used = new HashSet<uint>();
            int changed = 0;
            foreach (GameObject prefab in prefabs)
            {
                NetworkObject no = prefab.GetComponent<NetworkObject>();
                if (no == null || prefab.scene.IsValid()) continue; // only prefab assets, never scene objects
                uint h = Fnv1a("RTS-NetPrefab/" + prefab.name);
                while (h == 0 || !used.Add(h)) h++;
                uint cur = (uint)s_hashField.GetValue(no);
                if (cur == h) continue;
#if UNITY_EDITOR
                if (!s_original.ContainsKey(no)) s_original[no] = cur;
#endif
                s_hashField.SetValue(no, h);
                changed++;
            }

            // Make sure the game prefabs are registered even if the scene's NetworkManager list misses one
            if (nm != null && !nm.IsListening && registry != null)
            {
                foreach (GameObject g in gamePrefabs)
                {
                    if (g == null || g.GetComponent<NetworkObject>() == null || registry.Contains(g)) continue;
                    nm.AddNetworkPrefab(g);
                    Debug.Log($"[RTS] Ağ prefab'ı listeye eklendi: {g.name}");
                }
            }

            if (changed > 0) Debug.Log($"[RTS] {changed} ağ prefab'ına sabit kimlik verildi (host ve oyuncular aynı kimliği kullanır).");
        }

        private static void Add(List<GameObject> list, HashSet<GameObject> seen, GameObject go)
        {
            if (go != null && seen.Add(go)) list.Add(go);
        }

        private static uint Fnv1a(string s)
        {
            uint h = 2166136261u;
            for (int i = 0; i < s.Length; i++)
            {
                h ^= s[i];
                h = unchecked(h * 16777619u);
            }
            return h;
        }
    }
}
