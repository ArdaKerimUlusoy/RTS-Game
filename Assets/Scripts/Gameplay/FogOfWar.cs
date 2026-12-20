using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using RTS.Simulation;

namespace RTS.Gameplay
{
    /// <summary>
    /// Client-side fog of war for the local player (visual only, no server authority needed):
    /// - Own and allied units / buildings reveal a circle around them.
    /// - Enemy units outside that vision (and enemy buildings in never-scouted areas) are not drawn (Renderer.forceRenderingOff, so no other
    ///   script that toggles renderer.enabled is disturbed).
    /// - A dark veil draped over the island: black where never seen, dimmed where explored, clear where seen now.
    /// Off for spectators / "watch AI" so the whole map stays readable there.
    /// </summary>
    [DefaultExecutionOrder(10000)]
    public class FogOfWar : MonoBehaviour
    {
        public static FogOfWar Instance { get; private set; }
        public static bool Enabled = true;

        // Vision radii (metres)
        public float UnitVision = 26f;
        public float ScoutVision = 36f;
        public float TownHallVision = 38f;
        public float BuildingVision = 22f;
        public float TowerVision = 40f;

        // Veil grid over the island
        private const int Cells = 112;
        private const float MinX = -300f, MaxX = 300f, MinZ = -280f, MaxZ = 280f;
        private const float VeilLift = 2.2f;
        private const float AlphaUnexplored = 0.72f;
        private const float AlphaExplored = 0.38f;

        private bool _active;
        private int _team = -1;
        private readonly bool[] _visible = new bool[Cells * Cells];
        private readonly bool[] _explored = new bool[Cells * Cells];
        private readonly float[] _alpha = new float[(Cells + 1) * (Cells + 1)];
        private Color32[] _colors;
        private Mesh _veilMesh;
        private GameObject _veilGo;
        private float _gridTimer;
        private float _heightsTimer;
        private bool _heightsBuilt;

        private struct Source { public Vector3 Pos; public float R; }
        private readonly List<Source> _sources = new List<Source>();

        // Hidden-object bookkeeping
        private class Tracked { public Renderer[] Renderers; public float Refresh; public bool Hidden; }
        private readonly Dictionary<Component, Tracked> _tracked = new Dictionary<Component, Tracked>();
        private readonly List<Component> _stale = new List<Component>();

        private void Awake()
        {
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            RevealAll();
        }

        /// <summary>True when the local player cannot see this world position right now.</summary>
        public static bool IsPositionHidden(Vector3 p)
        {
            FogOfWar f = Instance;
            if (f == null || !f._active) return false;
            return !f._visible[f.CellIndex(p)];
        }

        /// <summary>True when this enemy unit / building is currently hidden by the fog for the local player.</summary>
        public static bool IsHidden(Component c)
        {
            FogOfWar f = Instance;
            if (f == null || !f._active || c == null) return false;
            return f._tracked.TryGetValue(c, out Tracked t) && t.Hidden;
        }

        private int CellIndex(Vector3 p)
        {
            int cx = Mathf.Clamp((int)((p.x - MinX) / (MaxX - MinX) * Cells), 0, Cells - 1);
            int cz = Mathf.Clamp((int)((p.z - MinZ) / (MaxZ - MinZ) * Cells), 0, Cells - 1);
            return cz * Cells + cx;
        }

        private void LateUpdate()
        {
            RTSMatchManager mgr = RTSMatchManager.Instance;
            bool inMatch = mgr != null && mgr.IsSpawned && mgr.MatchStarted.Value &&
                           NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;
            int team = inMatch ? mgr.GetLocalPlayerTeamId() : -1;
            bool want = Enabled && inMatch && team >= 0 && MatchLaunchConfig.Mode != LaunchMode.WatchAI &&
                        team < mgr.PlayersNet.Count && !mgr.PlayersNet[team].IsEliminated;

            if (want != _active || team != _team)
            {
                if (!want) RevealAll();
                _active = want;
                if (team != _team || !want)
                {
                    System.Array.Clear(_explored, 0, _explored.Length);
                    System.Array.Clear(_visible, 0, _visible.Length);
                }
                _team = team;
                _gridTimer = 0f;
                if (_veilGo != null) _veilGo.SetActive(want);
            }
            if (!_active) return;

            _gridTimer -= Time.unscaledDeltaTime;
            if (_gridTimer <= 0f)
            {
                _gridTimer = 0.2f;
                CollectSources();
                RebuildVisibility();
                UpdateVeil();
            }
            ApplyHiding();
        }

        // ---------------------------------------------------------------- vision
        private void CollectSources()
        {
            _sources.Clear();
            for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
            {
                NetworkUnit u = NetworkUnit.AllUnits[i];
                if (u == null || !u.IsSpawned || !IsFriendly(u.OwnerTeamId.Value)) continue;
                _sources.Add(new Source { Pos = u.transform.position, R = u.IsScout.Value ? ScoutVision : UnitVision });
            }
            for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
            {
                NetworkBuilding b = NetworkBuilding.AllBuildings[i];
                if (b == null || !b.IsSpawned || !IsFriendly(b.OwnerTeamId.Value)) continue;
                float r = b.BType == BuildingType.TownHall ? TownHallVision
                        : b.BType == BuildingType.Watchtower ? TowerVision
                        : BuildingVision;
                _sources.Add(new Source { Pos = b.transform.position, R = r });
            }
            for (int i = 0; i < NetworkResourceNode.AllNodes.Count; i++)
            {
                NetworkResourceNode n = NetworkResourceNode.AllNodes[i];
                if (n == null || !n.IsSpawned || !IsFriendly(n.OwnerPlayerId.Value)) continue;
                _sources.Add(new Source { Pos = n.transform.position, R = n.HasOutpost.Value ? 20f : 14f });
            }
        }

        private bool IsFriendly(int team)
        {
            return team >= 0 && (team == _team || TeamRelations.AreAllies(team, _team));
        }

        private void RebuildVisibility()
        {
            System.Array.Clear(_visible, 0, _visible.Length);
            float cw = (MaxX - MinX) / Cells, ch = (MaxZ - MinZ) / Cells;
            for (int s = 0; s < _sources.Count; s++)
            {
                Vector3 p = _sources[s].Pos;
                float r = _sources[s].R;
                int x0 = Mathf.Max(0, (int)((p.x - r - MinX) / cw)), x1 = Mathf.Min(Cells - 1, (int)((p.x + r - MinX) / cw));
                int z0 = Mathf.Max(0, (int)((p.z - r - MinZ) / ch)), z1 = Mathf.Min(Cells - 1, (int)((p.z + r - MinZ) / ch));
                float rSq = r * r;
                for (int z = z0; z <= z1; z++)
                {
                    float cz = MinZ + (z + 0.5f) * ch - p.z;
                    for (int x = x0; x <= x1; x++)
                    {
                        float cx = MinX + (x + 0.5f) * cw - p.x;
                        if (cx * cx + cz * cz > rSq) continue;
                        int i = z * Cells + x;
                        _visible[i] = true;
                        _explored[i] = true;
                    }
                }
            }
        }

        // ---------------------------------------------------------------- hiding enemies
        private void ApplyHiding()
        {
            float now = Time.unscaledTime;
            for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
            {
                NetworkUnit u = NetworkUnit.AllUnits[i];
                if (u == null || !u.IsSpawned) continue;
                SetHidden(u, !IsFriendly(u.OwnerTeamId.Value) && !_visible[CellIndex(u.transform.position)], now);
            }
            for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
            {
                NetworkBuilding b = NetworkBuilding.AllBuildings[i];
                if (b == null || !b.IsSpawned) continue;
                // enemy camps stay on the map once their spot has been scouted (like "last seen" in classic RTS)
                int ci = CellIndex(b.transform.position);
                SetHidden(b, !IsFriendly(b.OwnerTeamId.Value) && !_visible[ci] && !_explored[ci], now);
            }

            // forget destroyed objects
            _stale.Clear();
            foreach (KeyValuePair<Component, Tracked> kv in _tracked)
                if (kv.Key == null) _stale.Add(kv.Key);
            for (int i = 0; i < _stale.Count; i++) _tracked.Remove(_stale[i]);
        }

        private void SetHidden(Component c, bool hidden, float now)
        {
            if (!_tracked.TryGetValue(c, out Tracked t))
            {
                if (!hidden) return; // nothing to do until it first needs hiding
                t = new Tracked();
                _tracked[c] = t;
            }
            // models are swapped in at runtime (KayKit skins), so the renderer list is refreshed now and then
            if (t.Renderers == null || now >= t.Refresh)
            {
                if (t.Renderers != null && t.Hidden) SetForceOff(t.Renderers, false);
                t.Renderers = c.GetComponentsInChildren<Renderer>(true);
                t.Refresh = now + 2f;
                if (t.Hidden) SetForceOff(t.Renderers, true);
            }
            if (t.Hidden == hidden) return;
            t.Hidden = hidden;
            SetForceOff(t.Renderers, hidden);
        }

        private static void SetForceOff(Renderer[] rs, bool off)
        {
            for (int i = 0; i < rs.Length; i++)
                if (rs[i] != null) rs[i].forceRenderingOff = off;
        }

        private void RevealAll()
        {
            foreach (KeyValuePair<Component, Tracked> kv in _tracked)
                if (kv.Key != null && kv.Value.Renderers != null) SetForceOff(kv.Value.Renderers, false);
            _tracked.Clear();
        }

        // ---------------------------------------------------------------- veil mesh
        private void EnsureVeil()
        {
            if (_veilGo != null) return;
            _veilGo = new GameObject("FogOfWarVeil");
            _veilGo.transform.SetParent(transform, false);
            _veilMesh = new Mesh { name = "FogVeil" };
            _veilMesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;

            int n = Cells + 1;
            Vector3[] verts = new Vector3[n * n];
            _colors = new Color32[n * n];
            int[] tris = new int[Cells * Cells * 6];
            for (int z = 0; z < n; z++)
                for (int x = 0; x < n; x++)
                {
                    verts[z * n + x] = new Vector3(Mathf.Lerp(MinX, MaxX, x / (float)Cells), 0f, Mathf.Lerp(MinZ, MaxZ, z / (float)Cells));
                    _colors[z * n + x] = new Color32(8, 10, 16, 0);
                }
            int k = 0;
            for (int z = 0; z < Cells; z++)
                for (int x = 0; x < Cells; x++)
                {
                    int a = z * n + x;
                    tris[k++] = a; tris[k++] = a + n; tris[k++] = a + 1;
                    tris[k++] = a + 1; tris[k++] = a + n; tris[k++] = a + n + 1;
                }
            _veilMesh.vertices = verts;
            _veilMesh.colors32 = _colors;
            _veilMesh.triangles = tris;
            _veilMesh.bounds = new Bounds(Vector3.zero, new Vector3(MaxX - MinX, 400f, MaxZ - MinZ));

            _veilGo.AddComponent<MeshFilter>().sharedMesh = _veilMesh;
            MeshRenderer mr = _veilGo.AddComponent<MeshRenderer>();
            Shader sh = Shader.Find("Sprites/Default");
            if (sh == null) sh = Shader.Find("UI/Default");
            Material m = new Material(sh) { name = "FogVeilMat", renderQueue = 3100 };
            mr.sharedMaterial = m;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            _heightsBuilt = false;
        }

        private void DrapeOverTerrain()
        {
            Terrain t = Terrain.activeTerrain;
            if (t == null || _veilMesh == null) return;
            int n = Cells + 1;
            Vector3[] verts = _veilMesh.vertices;
            float ty = t.transform.position.y;
            for (int i = 0; i < verts.Length; i++)
            {
                Vector3 v = verts[i];
                float h = t.SampleHeight(new Vector3(v.x, 0f, v.z)) + ty;
                IslandTerrainRuntime itr = IslandTerrainRuntime.Instance;
                float water = itr != null ? itr.CurrentWaterY : 0f;
                v.y = Mathf.Max(h, water) + VeilLift;
                verts[i] = v;
            }
            _veilMesh.vertices = verts;
            _veilMesh.RecalculateBounds();
            _heightsBuilt = true;
        }

        private void UpdateVeil()
        {
            EnsureVeil();
            if (!_veilGo.activeSelf) _veilGo.SetActive(true);
            _heightsTimer -= 0.2f;
            if (!_heightsBuilt || _heightsTimer <= 0f)
            {
                _heightsTimer = 6f; // the sea level changes with the seasons
                DrapeOverTerrain();
            }

            int n = Cells + 1;
            for (int z = 0; z < n; z++)
                for (int x = 0; x < n; x++)
                {
                    // a vertex is as clear as the clearest of its (up to 4) neighbouring cells
                    float target = AlphaUnexplored;
                    for (int dz = -1; dz <= 0; dz++)
                        for (int dx = -1; dx <= 0; dx++)
                        {
                            int cx = x + dx, cz = z + dz;
                            if (cx < 0 || cz < 0 || cx >= Cells || cz >= Cells) continue;
                            int ci = cz * Cells + cx;
                            float a = _visible[ci] ? 0f : _explored[ci] ? AlphaExplored : AlphaUnexplored;
                            if (a < target) target = a;
                        }
                    int vi = z * n + x;
                    _alpha[vi] = Mathf.MoveTowards(_alpha[vi], target, 0.18f);
                    _colors[vi].a = (byte)(_alpha[vi] * 255f);
                }
            _veilMesh.colors32 = _colors;
        }
    }
}
