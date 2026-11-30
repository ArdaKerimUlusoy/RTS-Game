using UnityEngine;
using RTS.Simulation;

namespace RTS.Gameplay
{
    /// <summary>
    /// Readable base layout for AI (and migrating caravans):
    /// - Every building gets its own ring around the Ana Kamp, nothing stacks on top of anything
    /// - Savas Kampi + Gozcu Kulesi face the island centre (the front), Cadirlar sit behind the camp,
    ///   Ocak sits close beside it
    /// - Keeps clear of resource nodes so outpost labels / income popups don't overlap buildings
    /// </summary>
    public static class BaseLayoutPlanner
    {
        public static float Footprint(BuildingType t)
        {
            switch (t)
            {
                case BuildingType.TownHall: return 7.5f;
                case BuildingType.WarCamp: return 5.5f;
                default: return 4.2f;
            }
        }

        private static void Ring(BuildingType t, out float minR, out float maxR, out float preferFront)
        {
            // preferFront: +1 = toward island centre, -1 = behind the camp, 0 = anywhere
            switch (t)
            {
                case BuildingType.WarCamp: minR = 15f; maxR = 21f; preferFront = 1f; break;
                case BuildingType.Watchtower: minR = 20f; maxR = 27f; preferFront = 1f; break;
                case BuildingType.Hearth: minR = 13.5f; maxR = 18f; preferFront = 0f; break;
                case BuildingType.NomadYurt: minR = 14f; maxR = 26f; preferFront = -1f; break;
                default: minR = 14f; maxR = 22f; preferFront = 0f; break;
            }
        }

        /// <summary>Finds a free, dry, flat-enough spot around the Town Hall. Returns false if the base is full.</summary>
        public static bool TryFindBuildSpot(NetworkBuilding townHall, BuildingType type, out Vector3 spot)
        {
            spot = Vector3.zero;
            if (townHall == null) return false;
            IslandTerrainRuntime terrain = IslandTerrainRuntime.Instance;
            Vector3 center = townHall.transform.position;

            Vector3 toFront = -center;
            toFront.y = 0f;
            toFront = toFront.sqrMagnitude > 1f ? toFront.normalized : Vector3.forward;

            Ring(type, out float minR, out float maxR, out float preferFront);
            float myFoot = Footprint(type);

            float bestScore = float.MinValue;
            bool found = false;
            for (float r = minR; r <= maxR + 0.01f; r += 3f)
            {
                for (int a = 0; a < 24; a++)
                {
                    float ang = a * (Mathf.PI * 2f / 24f);
                    Vector3 dir = new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang));
                    Vector3 p = center + dir * r;

                    if (terrain != null)
                    {
                        Vector3 snapped = terrain.SnapToWalkableNavMesh(p, 4f);
                        Vector3 d = snapped - p;
                        d.y = 0f;
                        if (d.sqrMagnitude > 2.5f * 2.5f) continue;    // off the walkable area (cliff / water)
                        p = snapped;
                        p.y = terrain.SampleWalkableSurfaceY(p);
                        if (terrain.IsPositionSubmerged(p)) continue;
                        if (Mathf.Abs(p.y - center.y) > 3.5f) continue; // different elevation tier = not part of this base
                    }

                    if (!IsClear(p, myFoot)) continue;

                    float score = -r * 0.6f;                         // compact bases
                    score += Vector3.Dot(dir, toFront) * preferFront * 6f;
                    score += (float)((a * 7 + (int)r) % 5) * 0.01f;  // deterministic tie-break
                    if (score > bestScore)
                    {
                        bestScore = score;
                        spot = p;
                        found = true;
                    }
                }
            }
            return found;
        }

        private static bool IsClear(Vector3 p, float myFoot)
        {
            for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
            {
                NetworkBuilding b = NetworkBuilding.AllBuildings[i];
                if (b == null || !b.IsSpawned) continue;
                float minD = myFoot + Footprint(b.BType) + 1.5f;
                Vector3 d = b.transform.position - p;
                d.y = 0f;
                if (d.sqrMagnitude < minD * minD) return false;
                // Also keep clear of where a moving caravan is going to unpack
                if (b.CurrentTHState != TownHallState.Deployed)
                {
                    Vector3 dd = b.SyncedDestination.Value - p;
                    dd.y = 0f;
                    if (dd.sqrMagnitude < minD * minD) return false;
                }
            }
            for (int i = 0; i < NetworkResourceNode.AllNodes.Count; i++)
            {
                NetworkResourceNode n = NetworkResourceNode.AllNodes[i];
                if (n == null || !n.IsSpawned) continue;
                Vector3 d = n.transform.position - p;
                d.y = 0f;
                if (d.sqrMagnitude < (myFoot + 7f) * (myFoot + 7f)) return false;
            }
            return true;
        }

        /// <summary>
        /// Offset for the i-th follower building when a whole camp migrates:
        /// keeps followers strictly on the same dry plateau/citadel tier so Yurts & WarCamps never
        /// spill off a cliff edge into floodwater and get stuck in a force-pack loop!
        /// </summary>
        public static Vector3 MigrationOffset(int index, int total, Vector3 campDestination)
        {
            IslandTerrainRuntime terrain = IslandTerrainRuntime.Instance;
            bool onTightCrown = campDestination.y >= IslandTerrainRuntime.CentralCrownY - 1.2f;

            int perRing = 6;
            int ring = index / perRing;
            int inRing = index % perRing;
            int countInRing = Mathf.Min(perRing, total - ring * perRing);

            Vector3 toCenter = -campDestination;
            toCenter.y = 0f;
            float baseAng = toCenter.sqrMagnitude > 1f ? Mathf.Atan2(toCenter.z, toCenter.x) : 0f;
            float ang = baseAng + (inRing + 0.5f) * (Mathf.PI * 2f / Mathf.Max(1, countInRing)) + ring * 0.45f;

            float baseRadius = onTightCrown ? (6.8f + ring * 4.2f) : (13.0f + ring * 6.5f);
            Vector3 dir = new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang));

            if (terrain != null)
            {
                // Try full radius down to compact radius to guarantee staying on the same dry elevation shelf!
                float[] scales = { 1.0f, 0.72f, 0.50f };
                for (int s = 0; s < scales.Length; s++)
                {
                    Vector3 cand = campDestination + dir * (baseRadius * scales[s]);
                    if (onTightCrown && new Vector2(cand.x, cand.z).sqrMagnitude > 19.0f * 19.0f)
                    {
                        Vector2 clamped = new Vector2(cand.x, cand.z).normalized * 18.0f;
                        cand = new Vector3(clamped.x, campDestination.y, clamped.y);
                    }
                    cand = terrain.SnapToWalkableNavMesh(cand, 10f);
                    if (Mathf.Abs(cand.y - campDestination.y) <= 1.8f && !terrain.IsPositionSubmerged(cand))
                        return cand - campDestination;
                }
            }

            return dir * (onTightCrown ? 6.0f : 11.0f);
        }
    }
}
