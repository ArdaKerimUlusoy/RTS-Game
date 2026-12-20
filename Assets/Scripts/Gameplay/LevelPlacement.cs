using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

namespace RTS.Gameplay
{
    /// <summary>
    /// Keeps a group (units or migrating camp buildings) on the SAME walkable level as the clicked spot.
    /// When a formation does not fit sideways (narrow bridge deck, cliff edge, thin plateau), the missing
    /// slots grow BACKWARDS along the NavMesh on that same level instead of dropping to the ground or river below.
    /// </summary>
    public static class LevelPlacement
    {
        /// <summary>Max height difference (m) still treated as "the same level".</summary>
        public const float DefaultMaxStep = 1.0f;

        /// <summary>
        /// Is there walkable NavMesh at <paramref name="candidate"/> (XZ) on the level <paramref name="levelY"/>?
        /// Rejects spots whose nearest NavMesh is on another floor (e.g. the ground under a bridge) or off the edge.
        /// </summary>
        public static bool TrySampleOnLevel(Vector3 candidate, float levelY, out Vector3 snapped,
                                            float maxStep = DefaultMaxStep, int areaMask = NavMesh.AllAreas)
        {
            snapped = candidate;
            Vector3 probe = new Vector3(candidate.x, levelY, candidate.z);
            if (!NavMesh.SamplePosition(probe, out NavMeshHit hit, maxStep + 0.4f, areaMask))
                return false;
            if (Mathf.Abs(hit.position.y - levelY) > maxStep)
                return false;
            float dx = hit.position.x - candidate.x, dz = hit.position.z - candidate.z;
            if (dx * dx + dz * dz > 0.85f * 0.85f)
                return false; // nearest walkable point is the edge, the slot itself hangs in the air
            IslandTerrainRuntime terrain = IslandTerrainRuntime.Instance;
            if (terrain != null && terrain.IsPositionSubmerged(hit.position))
                return false;
            snapped = hit.position;
            return true;
        }

        /// <summary>Same level AND reachable in a straight line along the NavMesh surface from <paramref name="from"/>
        /// (so a slot never "jumps" from the deck to a parallel surface).</summary>
        public static bool TrySampleConnected(Vector3 from, Vector3 candidate, float levelY, out Vector3 snapped,
                                              float maxStep = DefaultMaxStep, int areaMask = NavMesh.AllAreas)
        {
            if (!TrySampleOnLevel(candidate, levelY, out snapped, maxStep, areaMask))
                return false;
            if (NavMesh.SamplePosition(from, out NavMeshHit start, 1.5f, areaMask) &&
                NavMesh.Raycast(start.position, snapped, out NavMeshHit _, areaMask))
                return false;
            return true;
        }

        /// <summary>A building needs its whole footprint on the level, not only its center.</summary>
        public static bool FootprintFits(Vector3 center, Vector3 right, Vector3 forward, float halfSize, float levelY,
                                         float maxStep = DefaultMaxStep, int areaMask = NavMesh.AllAreas)
        {
            if (halfSize <= 0.01f) return true;
            Vector3[] probes =
            {
                center + right * halfSize, center - right * halfSize,
                center + forward * halfSize, center - forward * halfSize
            };
            for (int i = 0; i < probes.Length; i++)
                if (!TrySampleOnLevel(probes[i], levelY, out Vector3 _, maxStep, areaMask))
                    return false;
            return true;
        }

        /// <summary>
        /// Builds <paramref name="count"/> slots on the level of <paramref name="anchor"/>: rows of up to
        /// <paramref name="maxPerRow"/> (as wide as the surface allows), each row further BEHIND the previous one
        /// (opposite to <paramref name="forward"/>), following the NavMesh. Slots closer than
        /// <paramref name="minSeparation"/> to <paramref name="occupied"/> are skipped.
        /// </summary>
        public static List<Vector3> BuildSlots(Vector3 anchor, Vector3 forward, int count, float spacing, float rowSpacing,
                                               int maxPerRow, int firstRow = 0, float footprintHalf = 0f,
                                               List<Vector3> occupied = null, float minSeparation = -1f,
                                               float maxStep = DefaultMaxStep, int areaMask = NavMesh.AllAreas,
                                               int maxRows = 60)
        {
            List<Vector3> slots = new List<Vector3>(Mathf.Max(count, 1));
            if (count <= 0) return slots;

            forward.y = 0f;
            if (forward.sqrMagnitude < 0.01f) forward = Vector3.forward;
            forward.Normalize();
            Vector3 right = new Vector3(forward.z, 0f, -forward.x);
            if (minSeparation < 0f) minSeparation = spacing * 0.8f;

            float levelY = anchor.y;
            if (TrySampleOnLevel(anchor, anchor.y, out Vector3 snappedAnchor, maxStep, areaMask))
            {
                anchor = snappedAnchor;
                levelY = anchor.y;
            }

            // 1) grow backwards from the anchor, 2) only if the surface ends behind us, grow forwards
            for (int pass = 0; pass < 2 && slots.Count < count; pass++)
            {
                float dirSign = pass == 0 ? -1f : 1f;
                Vector3 prevCenter = anchor;
                int startRow = pass == 0 ? firstRow : Mathf.Max(1, -firstRow + 1);
                int misses = 0;
                for (int r = startRow; slots.Count < count && r < startRow + maxRows; r++)
                {
                    Vector3 desired = anchor + forward * (dirSign * r * rowSpacing);
                    if (!TryFindRowCenter(prevCenter, desired, right, spacing, levelY, maxStep, areaMask, out Vector3 center))
                    {
                        if (++misses >= 2) break; // end of this level (bridge end, cliff, water)
                        continue;
                    }
                    misses = 0;
                    prevCenter = center;
                    FillRow(center, right, forward, spacing, maxPerRow, footprintHalf, levelY, maxStep, areaMask,
                            count, slots, occupied, minSeparation);
                }
            }

            // Nothing more fits on this level: stack the rest on the slots we have (never below the level).
            int have = slots.Count;
            for (int i = 0; slots.Count < count; i++)
                slots.Add(have > 0 ? slots[i % have] : anchor);
            return slots;
        }

        private static bool TryFindRowCenter(Vector3 prevCenter, Vector3 desired, Vector3 right, float spacing, float levelY,
                                             float maxStep, int areaMask, out Vector3 center)
        {
            // The row center may slide sideways so the rows follow a bridge or path that is not aligned with "forward".
            float[] shifts = { 0f, 0.5f, -0.5f, 1f, -1f, 1.5f, -1.5f, 2.5f, -2.5f };
            for (int i = 0; i < shifts.Length; i++)
            {
                Vector3 cand = desired + right * (shifts[i] * spacing);
                if (TrySampleConnected(prevCenter, cand, levelY, out center, maxStep, areaMask))
                    return true;
            }
            center = desired;
            return false;
        }

        private static void FillRow(Vector3 center, Vector3 right, Vector3 forward, float spacing, int maxPerRow,
                                    float footprintHalf, float levelY, float maxStep, int areaMask, int count,
                                    List<Vector3> slots, List<Vector3> occupied, float minSeparation)
        {
            int placed = 0;
            int maxK = maxPerRow + 2;
            for (int k = 0; k <= maxK && placed < maxPerRow && slots.Count < count; k++)
            {
                for (int s = 0; s < 2 && placed < maxPerRow && slots.Count < count; s++)
                {
                    if (k == 0 && s == 1) continue;
                    float side = s == 0 ? 1f : -1f;
                    Vector3 cand = center + right * (side * k * spacing);
                    if (!TrySampleConnected(center, cand, levelY, out Vector3 snapped, maxStep, areaMask)) continue;
                    if (!FootprintFits(snapped, right, forward, footprintHalf, levelY, maxStep, areaMask)) continue;
                    if (TooClose(snapped, slots, minSeparation) || TooClose(snapped, occupied, minSeparation)) continue;
                    slots.Add(snapped);
                    placed++;
                }
            }
        }

        private static bool TooClose(Vector3 p, List<Vector3> others, float minSep)
        {
            if (others == null) return false;
            float m2 = minSep * minSep;
            for (int i = 0; i < others.Count; i++)
            {
                float dx = others[i].x - p.x, dz = others[i].z - p.z;
                if (dx * dx + dz * dz < m2) return true;
            }
            return false;
        }
    }
}
