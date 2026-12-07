#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using RTS.Gameplay;

namespace RTS.EditorTools
{
    /// <summary>
    /// Turns the sculpted Unity Terrain into a KayKit "Medieval Hexagon" style island:
    /// hexagonal columns (4 m wide) that follow the terrain height, coloured from the KayKit atlas
    /// (grass / highland / sand beach / rock cliffs / riverbed) with stepped cliff sides.
    /// Visual only: the Terrain stays in the scene (its collider drives the NavMesh, flood & height sampling),
    /// only its heightmap rendering is switched off. Chunks are saved as mesh assets in Generated/.
    /// </summary>
    public static class KayKitHexTerrainBuilder
    {
        public const float HexWidth = 4f;          // flat-to-flat (x)
        public const string TerrainRootName = "KayKitHexTerrain_v3"; // bump to force a rebuild in open scenes
        private const float Quant = 0.1f;          // height terracing step
        private const float VisualDrop = 0.12f;    // hex tops sit just under the real walkable surface so rings, discs & feet never z-fight

        // Flat surfaces in the scene the hex tops must never coincide with (would flicker / z-fight):
        // ocean plane top at every sea tier (-0.4, 1.68, 4.4, 4.8, 9.4), river strip top (1.40), winter ice top (1.62)
        private static readonly float[] Avoid = { -0.4f, 1.40f, 1.62f, 1.68f, 4.40f, 4.80f, 9.40f };
        private const float AvoidMargin = 0.11f;

        private static float VisualHeight(float trueH)
        {
            float h = Mathf.Round(trueH / Quant) * Quant - VisualDrop;
            for (int pass = 0; pass < 2; pass++)
                for (int i = 0; i < Avoid.Length; i++)
                    if (Mathf.Abs(h - Avoid[i]) < AvoidMargin)
                        h = trueH - VisualDrop < Avoid[i] ? Avoid[i] - AvoidMargin : Avoid[i] + AvoidMargin;
            return h;
        }
        private const float SkipBelow = -2.2f;     // deep sea floor: not built
        private const float BottomY = -4.5f;
        private const int ChunkCells = 18;

        private enum Kind : byte { Grass, Highland, Sand, Rock, Riverbed }

        public class Grid
        {
            public float X0, Z0, W, S, Dz;
            public int Cols, Rows;
            public float[,] H;     // NaN = no column
            public byte[,] K;

            public Vector3 Center(int c, int r) =>
                new Vector3(X0 + c * W + ((r & 1) != 0 ? W * 0.5f : 0f), 0f, Z0 + r * Dz);

            public bool Cell(float x, float z, out int c, out int r)
            {
                r = Mathf.RoundToInt((z - Z0) / Dz);
                c = Mathf.RoundToInt((x - X0 - ((r & 1) != 0 ? W * 0.5f : 0f)) / W);
                // refine: check the neighbours for the true nearest centre
                float best = float.MaxValue; int bc = c, br = r;
                for (int dr = -1; dr <= 1; dr++)
                    for (int dc = -1; dc <= 1; dc++)
                    {
                        int rr = r + dr, cc = c + dc;
                        Vector3 p = Center(cc, rr);
                        float d = (p.x - x) * (p.x - x) + (p.z - z) * (p.z - z);
                        if (d < best) { best = d; bc = cc; br = rr; }
                    }
                c = bc; r = br;
                return c >= 0 && r >= 0 && c < Cols && r < Rows;
            }

            public float Height(float x, float z, float fallback)
            {
                if (!Cell(x, z, out int c, out int r)) return fallback;
                float h = H[c, r];
                return float.IsNaN(h) ? fallback : h;
            }
        }

        // Atlas swatches (8 columns x 4 rows in hexagons_medieval.png)
        private static Vector2 Swatch(int col, int row, float t) // t: 0 = top (light) .. 1 = bottom (dark)
        {
            float u = (col + 0.5f) / 8f;
            float vTop = 1f - row / 4f - 0.01f;
            float vBot = 1f - (row + 1) / 4f + 0.01f;
            return new Vector2(u, Mathf.Lerp(vTop, vBot, Mathf.Clamp01(t)));
        }

        private static Vector2 TopUV(Kind k, float jitter)
        {
            switch (k)
            {
                case Kind.Highland: return Swatch(4, 1, 0.55f + jitter * 0.15f);
                case Kind.Sand: return Swatch(5, 1, 0.12f + jitter * 0.2f);
                case Kind.Rock: return Swatch(2, 2, 0.35f + jitter * 0.2f);
                case Kind.Riverbed: return Swatch(6, 1, 0.25f + jitter * 0.2f);
                default: return Swatch(4, 1, 0.22f + jitter * 0.2f);
            }
        }

        private static Vector2 SideUV(Kind k, float t)
        {
            switch (k)
            {
                case Kind.Sand: return Swatch(5, 1, 0.45f + t * 0.5f);
                case Kind.Riverbed: return Swatch(6, 1, 0.4f + t * 0.5f);
                case Kind.Rock: return Swatch(2, 0, 0.35f + t * 0.6f);
                default: return Swatch(7, 1, 0.1f + t * 0.8f); // earthy brown-grey cliff sides
            }
        }

        public static Grid Build(IslandTerrainRuntime rt, Material atlas, Transform parent, string meshAssetPath)
        {
            Terrain ter = rt.SculptedTerrain;
            TerrainData td = ter.terrainData;
            Vector3 o = ter.transform.position;
            Vector3 size = td.size;

            Grid g = new Grid();
            g.W = HexWidth;
            g.S = HexWidth / Mathf.Sqrt(3f);
            g.Dz = 1.5f * g.S;
            g.X0 = o.x + g.W * 0.5f;
            g.Z0 = o.z + g.S;
            g.Cols = Mathf.FloorToInt((size.x - g.W) / g.W);
            g.Rows = Mathf.FloorToInt((size.z - g.S * 2f) / g.Dz) + 1;
            g.H = new float[g.Cols, g.Rows];
            g.K = new byte[g.Cols, g.Rows];

            // Terrain layer lookup (by name, so layer order does not matter)
            int aw = td.alphamapWidth, ah = td.alphamapHeight;
            float[,,] alpha = td.GetAlphamaps(0, 0, aw, ah);
            TerrainLayer[] layers = td.terrainLayers;
            int iSand = -1, iCliff = -1, iHigh = -1;
            for (int i = 0; i < layers.Length; i++)
            {
                string n = layers[i] != null ? layers[i].name.ToLowerInvariant() : "";
                if (n.Contains("sand")) iSand = i;
                else if (n.Contains("cliff")) iCliff = i;
                else if (n.Contains("highland") || n.Contains("plateau")) iHigh = i;
            }

            for (int r = 0; r < g.Rows; r++)
            {
                for (int c = 0; c < g.Cols; c++)
                {
                    Vector3 p = g.Center(c, r);
                    float h = ter.SampleHeight(p) + o.y;
                    if (h < SkipBelow) { g.H[c, r] = float.NaN; continue; }
                    g.H[c, r] = VisualHeight(h);

                    float nx = Mathf.Clamp01((p.x - o.x) / size.x), nz = Mathf.Clamp01((p.z - o.z) / size.z);
                    int ax = Mathf.Clamp((int)(nx * (aw - 1)), 0, aw - 1), az = Mathf.Clamp((int)(nz * (ah - 1)), 0, ah - 1);
                    int dom = 0; float dv = -1f;
                    for (int l = 0; l < layers.Length; l++)
                        if (alpha[az, ax, l] > dv) { dv = alpha[az, ax, l]; dom = l; }
                    float steep = td.GetSteepness(nx, nz);

                    Kind k = Kind.Grass;
                    if (h < 1.25f && Mathf.Abs(p.x) < 62f && Mathf.Abs(p.z) < 200f) k = Kind.Riverbed;
                    else if (steep > 34f || dom == iCliff) k = Kind.Rock;
                    else if (dom == iSand || h < 0.9f) k = Kind.Sand;
                    else if (dom == iHigh || h > 7.6f) k = Kind.Highland;
                    g.K[c, r] = (byte)k;
                }
            }

            SinkColumnsUnderDecks(g);

            // ---------------- Meshes (chunked) ----------------
            Transform root = new GameObject(TerrainRootName).transform;
            root.SetParent(parent, false);

            var meshes = new List<Mesh>();
            int cx = Mathf.CeilToInt(g.Cols / (float)ChunkCells), cz = Mathf.CeilToInt(g.Rows / (float)ChunkCells);
            for (int bz = 0; bz < cz; bz++)
                for (int bx = 0; bx < cx; bx++)
                {
                    Mesh m = BuildChunk(g, bx * ChunkCells, bz * ChunkCells,
                        Mathf.Min(g.Cols, (bx + 1) * ChunkCells), Mathf.Min(g.Rows, (bz + 1) * ChunkCells));
                    if (m == null) continue;
                    m.name = $"HexChunk_{bx}_{bz}";
                    meshes.Add(m);
                }

            // Persist meshes into a single asset so the scene stays small
            AssetDatabase.DeleteAsset(meshAssetPath);
            if (meshes.Count > 0)
            {
                AssetDatabase.CreateAsset(meshes[0], meshAssetPath);
                for (int i = 1; i < meshes.Count; i++) AssetDatabase.AddObjectToAsset(meshes[i], meshAssetPath);
                AssetDatabase.SaveAssets();
            }

            foreach (Mesh m in meshes)
            {
                GameObject go = new GameObject(m.name);
                go.transform.SetParent(root, false);
                go.AddComponent<MeshFilter>().sharedMesh = m;
                MeshRenderer mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = atlas;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                mr.receiveShadows = true;
                GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.OccludeeStatic | StaticEditorFlags.BatchingStatic);
            }

            // Hide the old smooth terrain surface (collider, NavMesh & height sampling stay untouched)
            ter.drawHeightmap = false;
            ter.drawTreesAndFoliage = false;
            EditorUtility.SetDirty(ter);
            return g;
        }

        // Bridge decks, abutment ramps and the crown causeways are straight slabs; where the island rises under
        // them the hex columns used to poke through the road (grass growing out of the bridge). Every column that
        // touches a deck is lowered just below that deck so the road stays visible and continuous.
        private const float DeckClearance = 0.3f;

        private static bool IsDeck(Collider col)
        {
            if (col == null || col is TerrainCollider) return false;
            string n = col.gameObject.name;
            if (n.Contains("Parapet") || n.Contains("Pier") || n.Contains("Ice")) return false;
            if (n.Contains("Deck") || n.Contains("Ramp")) return true;
            Transform p = col.transform.parent;
            return p != null && !p.name.Contains("Ice") && (p.name.Contains("Bridge") || p.name.Contains("Causeway")) && !n.Contains("Sign");
        }

        private static void SinkColumnsUnderDecks(Grid g)
        {
            Physics.SyncTransforms();
            var hits = new RaycastHit[16];
            var probe = new Vector3[7];
            int sunk = 0;
            for (int r = 0; r < g.Rows; r++)
                for (int c = 0; c < g.Cols; c++)
                {
                    float h = g.H[c, r];
                    if (float.IsNaN(h)) continue;
                    Vector3 ctr = g.Center(c, r);
                    probe[0] = ctr;
                    for (int k = 0; k < 6; k++)
                    {
                        float a = (30f + 60f * k) * Mathf.Deg2Rad;
                        probe[k + 1] = ctr + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * (g.S * 0.9f);
                    }

                    float deckTop = float.PositiveInfinity;
                    for (int pi = 0; pi < probe.Length; pi++)
                    {
                        int n = Physics.RaycastNonAlloc(new Vector3(probe[pi].x, 120f, probe[pi].z), Vector3.down, hits, 160f,
                                                        ~0, QueryTriggerInteraction.Ignore);
                        for (int i = 0; i < n; i++)
                            if (IsDeck(hits[i].collider) && hits[i].point.y < deckTop) deckTop = hits[i].point.y;
                    }
                    if (float.IsPositiveInfinity(deckTop)) continue;
                    float cap = deckTop - DeckClearance;
                    if (h > cap)
                    {
                        g.H[c, r] = cap;
                        sunk++;
                    }
                }
            if (sunk > 0) Debug.Log($"[KayKit] {sunk} hex sütunu köprü/geçit yollarının altına indirildi.");
        }

        private static Mesh BuildChunk(Grid g, int c0, int r0, int c1, int r1)
        {
            var v = new List<Vector3>();
            var n = new List<Vector3>();
            var uv = new List<Vector2>();
            var t = new List<int>();

            Vector3[] corner = new Vector3[6];
            Vector3[] outDir = new Vector3[6];
            for (int k = 0; k < 6; k++)
            {
                float a = (30f + 60f * k) * Mathf.Deg2Rad;
                corner[k] = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * (g.S * 1.001f);
                float b = (60f + 60f * k) * Mathf.Deg2Rad;
                outDir[k] = new Vector3(Mathf.Cos(b), 0f, Mathf.Sin(b));
            }

            for (int r = r0; r < r1; r++)
                for (int c = c0; c < c1; c++)
                {
                    float h = g.H[c, r];
                    if (float.IsNaN(h)) continue;
                    Kind kind = (Kind)g.K[c, r];
                    Vector3 ctr = g.Center(c, r);
                    ctr.y = h;
                    float jitter = Mathf.PerlinNoise(c * 0.37f, r * 0.37f) * 0.6f + Hash(c, r) * 0.4f;

                    // Top (fan)
                    int baseIdx = v.Count;
                    Vector2 tuv = TopUV(kind, jitter);
                    v.Add(ctr); n.Add(Vector3.up); uv.Add(tuv);
                    for (int k = 0; k < 6; k++) { v.Add(ctr + corner[k]); n.Add(Vector3.up); uv.Add(tuv); }
                    for (int k = 0; k < 6; k++)
                    {
                        t.Add(baseIdx);
                        t.Add(baseIdx + 1 + (k + 1) % 6);
                        t.Add(baseIdx + 1 + k);
                    }

                    // Sides: only where the neighbour column is lower (or missing)
                    for (int k = 0; k < 6; k++)
                    {
                        Vector3 np = ctr + outDir[k] * g.W;
                        float nh = BottomY;
                        if (g.Cell(np.x, np.z, out int nc, out int nr))
                        {
                            float hh = g.H[nc, nr];
                            if (!float.IsNaN(hh)) nh = hh;
                        }
                        if (nh >= h - 0.01f) continue;
                        float bottom = Mathf.Max(nh, BottomY);
                        float depth = h - bottom;
                        float tb = Mathf.Clamp01(depth / 8f);

                        Vector3 a = ctr + corner[k];
                        Vector3 b = ctr + corner[(k + 1) % 6];
                        Vector3 d = new Vector3(a.x, bottom, a.z);
                        Vector3 e = new Vector3(b.x, bottom, b.z);
                        int s = v.Count;
                        v.Add(a); v.Add(b); v.Add(e); v.Add(d);
                        for (int q = 0; q < 4; q++) n.Add(outDir[k]);
                        Vector2 top = SideUV(kind, 0f), bot = SideUV(kind, tb);
                        uv.Add(top); uv.Add(top); uv.Add(bot); uv.Add(bot);
                        t.Add(s); t.Add(s + 1); t.Add(s + 3);
                        t.Add(s + 1); t.Add(s + 2); t.Add(s + 3);
                    }
                }

            if (v.Count == 0) return null;
            Mesh m = new Mesh();
            if (v.Count > 65000) m.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            m.SetVertices(v);
            m.SetNormals(n);
            m.SetUVs(0, uv);
            m.SetTriangles(t, 0);
            m.RecalculateBounds();
            return m;
        }

        private static float Hash(int x, int y)
        {
            unchecked
            {
                uint h = (uint)(x * 73856093) ^ (uint)(y * 19349663);
                h ^= h >> 13; h *= 0x5bd1e995; h ^= h >> 15;
                return (h & 0xFFFF) / 65535f;
            }
        }
    }
}
#endif
