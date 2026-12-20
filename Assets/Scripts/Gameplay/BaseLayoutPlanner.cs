using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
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

        // Real overlap distance between two buildings (Footprint() is the generous AI layout radius incl. labels).
        private const float FootScale = 0.85f;
        private const float FootGap = 0.6f;
        public static float BodyRadius(BuildingType t) => Footprint(t) * FootScale;

        /// <summary>
        /// Positions for buildings moving to <paramref name="destination"/> (a migrating camp's Yurts / War Camps, or one
        /// building moved on its own). Nothing overlaps: every building keeps its full body radius from all other
        /// buildings in <paramref name="obstaclePos"/>. Where the normal ring layout does not fit (bridge deck, narrow
        /// plateau), buildings are queued BACKWARDS along the NavMesh route they arrive on (toward
        /// <paramref name="comeFrom"/>): first on the same deck, then on the road behind it — never dropped under the bridge.
        /// </summary>
        public static List<Vector3> PlaceAlongNavMesh(List<BuildingType> types, Vector3 destination, Vector3 comeFrom,
                                                      List<Vector3> obstaclePos, List<float> obstacleRad, bool tryRing)
        {
            int total = types.Count;
            List<Vector3> slots = new List<Vector3>(total);
            if (total == 0) return slots;

            List<Vector3> takenPos = new List<Vector3>(obstaclePos);
            List<float> takenRad = new List<float>(obstacleRad);
            float levelY = destination.y;

            Vector3 fwd = destination - comeFrom; fwd.y = 0f;
            if (fwd.sqrMagnitude < 1f) { fwd = -destination; fwd.y = 0f; }
            if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward;
            fwd.Normalize();
            Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);

            bool[] done = new bool[total];
            for (int i = 0; i < total; i++) slots.Add(destination);

            // 1) Classic ring around the camp, only where the whole building stands on the clicked level
            if (tryRing)
            {
                for (int i = 0; i < total; i++)
                {
                    float r = BodyRadius(types[i]);
                    Vector3 cand = destination + MigrationOffset(i, total, destination);
                    if (LevelPlacement.TrySampleOnLevel(cand, levelY, out Vector3 q) &&
                        LevelPlacement.FootprintFits(q, right, fwd, Mathf.Min(r, 2.2f), levelY) &&
                        IsClear(q, r, takenPos, takenRad))
                    {
                        slots[i] = q; done[i] = true;
                        takenPos.Add(q); takenRad.Add(r);
                    }
                }
            }

            // 2) Everything else queues up behind, following the NavMesh route (bridge deck first, then the road)
            List<Vector3> spine = BuildSpine(destination, comeFrom, fwd, 170f);
            for (int i = 0; i < total; i++)
            {
                if (done[i]) continue;
                float r = BodyRadius(types[i]);
                float w = 2f * r + FootGap;
                bool found = false;
                for (int s = 0; s < spine.Count && !found; s++)
                {
                    Vector3 p = spine[s];
                    Vector3 along = s + 1 < spine.Count ? spine[s + 1] - p : p - spine[Mathf.Max(0, s - 1)];
                    along.y = 0f;
                    Vector3 side = along.sqrMagnitude > 0.001f ? new Vector3(along.z, 0f, -along.x).normalized : right;
                    float[] lat = { 0f, w, -w, 2f * w, -2f * w };
                    for (int k = 0; k < lat.Length && !found; k++)
                    {
                        Vector3 cand = p + side * lat[k];
                        Vector3 q = p;
                        if (k > 0)
                        {
                            if (!LevelPlacement.TrySampleConnected(p, cand, p.y, out q)) continue;
                        }
                        if (!IsClear(q, r, takenPos, takenRad)) continue;
                        slots[i] = q; found = true;
                        takenPos.Add(q); takenRad.Add(r);
                    }
                }
                if (!found && spine.Count > 0)
                {
                    // Route exhausted (very long camp): park at the far end of the route, still on the NavMesh.
                    slots[i] = spine[spine.Count - 1];
                    takenPos.Add(slots[i]); takenRad.Add(r);
                }
            }
            return slots;
        }

        private static bool IsClear(Vector3 p, float r, List<Vector3> pos, List<float> rad)
        {
            for (int i = 0; i < pos.Count; i++)
            {
                float need = r + rad[i] + FootGap;
                float dx = pos[i].x - p.x, dz = pos[i].z - p.z;
                if (dx * dx + dz * dz < need * need) return false;
            }
            return true;
        }

        /// <summary>Points every metre along the NavMesh route destination -> comeFrom (or straight back along the level
        /// when there is no usable route).</summary>
        private static List<Vector3> BuildSpine(Vector3 destination, Vector3 comeFrom, Vector3 fwd, float maxLen)
        {
            List<Vector3> pts = new List<Vector3>();
            Vector3 start = destination;
            if (NavMesh.SamplePosition(destination, out NavMeshHit sh, 3f, NavMesh.AllAreas)) start = sh.position;

            List<Vector3> corners = null;
            if ((comeFrom - destination).sqrMagnitude > 8f * 8f &&
                NavMesh.SamplePosition(comeFrom, out NavMeshHit eh, 8f, NavMesh.AllAreas))
            {
                NavMeshPath path = new NavMeshPath();
                if (NavMesh.CalculatePath(start, eh.position, NavMesh.AllAreas, path) &&
                    path.status != NavMeshPathStatus.PathInvalid && path.corners.Length >= 2)
                    corners = new List<Vector3>(path.corners);
            }

            if (corners != null)
            {
                float len = 0f;
                pts.Add(corners[0]);
                for (int c = 1; c < corners.Count && len < maxLen; c++)
                {
                    Vector3 a = corners[c - 1], b = corners[c];
                    float seg = Vector3.Distance(a, b);
                    for (float d = 1f; d <= seg && len < maxLen; d += 1f, len += 1f)
                        pts.Add(Vector3.Lerp(a, b, d / seg));
                }
            }

            // Too short (camp moved only a little / route ended): continue straight backwards while the NavMesh allows
            Vector3 last = pts.Count > 0 ? pts[pts.Count - 1] : start;
            if (pts.Count == 0) pts.Add(start);
            Vector3 back = corners != null && pts.Count >= 2 ? (pts[pts.Count - 1] - pts[pts.Count - 2]) : -fwd;
            back.y = 0f;
            back = back.sqrMagnitude > 0.0001f ? back.normalized : -fwd;
            for (int k = 1; pts.Count < maxLen + 1 && k <= 80; k++)
            {
                Vector3 cand = last + back * k;
                if (!NavMesh.SamplePosition(new Vector3(cand.x, pts[pts.Count - 1].y, cand.z), out NavMeshHit h, 1.6f, NavMesh.AllAreas)) break;
                if (Mathf.Abs(h.position.y - pts[pts.Count - 1].y) > LevelPlacement.DefaultMaxStep) break;
                if (NavMesh.Raycast(pts[pts.Count - 1], h.position, out NavMeshHit _, NavMesh.AllAreas)) break;
                pts.Add(h.position);
            }
            return pts;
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
