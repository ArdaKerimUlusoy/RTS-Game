using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using RTS.Simulation;

namespace RTS.Gameplay
{
    /// <summary>
    /// Controls the expanded 520m x 460m Sculpted Island Terrain & Dynamic NavMesh Obstacles:
    /// - Outer Shore Peninsulas (Y=1.0m, 1.65x Shipwreck/Fishery boom, drowns at Flood Wave 1!)
    /// - Bridge-less Shallow River Fords (Y=1.65m, walkable in Temperate, Cliff Ambush in Drought, drowns in Flood!)
    /// - Mid Lowland Valleys (Y=3.2m, 2x Fertility on Flood Retreat, drowns permanently at Flood Wave 2!)
    /// - Towering High Plateaus (Y=8.4m) & High Stone Choke Bridges (Y=8.5m) behind 16m Blocking Mountain Walls
    /// - Central Crown Citadel (Y=11.2m)
    /// </summary>
    public class IslandTerrainRuntime : MonoBehaviour
    {
        public static IslandTerrainRuntime Instance { get; private set; }

        [Header("Terrain & Water")]
        public Terrain SculptedTerrain;
        public Transform WaterPlane;
        public Transform RiverWaterStrip;
        public GameObject FrozenIceBridgesRoot;
        public GameObject AvalancheBlockersRoot;
        public GameObject ShallowFordFloodGatesRoot; // Carves Shallow Fords off NavMesh during Floods!
        public Light DirectionalSun;

        [Header("Seasonal Props")]
        public List<GameObject> ForestCanopies = new List<GameObject>();

        public IslandMapTopology Topology { get; private set; }
        public float CurrentWaterY { get; private set; } = -0.6f;

        // Expanded dramatic elevation tiers (meters)
        public const float OuterCoastY = 1.0f;
        public const float ShallowFordY = 1.65f;
        public const float LowlandValleyY = 3.2f;
        public const float HighPlateauY = 8.4f;
        public const float CentralCrownY = 11.2f;
        public const float BlockingRidgeY = 16.5f;

        private float _targetWaterY = -0.6f;
        private float _targetRiverY = 1.45f;
        private ClimatePhase _visualPhase = ClimatePhase.ScoutSetup;
        private bool _iceActive;
        private bool _avalancheActive;

        private void Awake()
        {
            Instance = this;
            Topology = new IslandMapTopology();
            if (SculptedTerrain == null)
                SculptedTerrain = GetComponentInChildren<Terrain>();
        }

        public Vector3 GetZoneWorldCenter(int zoneId)
        {
            if (Topology == null) Topology = new IslandMapTopology();
            MapZoneDef z = Topology.Zones[Mathf.Clamp(zoneId, 0, Topology.Zones.Count - 1)];
            Vector3 raw = new Vector3(z.WorldX, GetNominalElevationY(z.Elevation), z.WorldZ);
            raw.y = SampleWalkableSurfaceY(raw);
            if (NavMesh.SamplePosition(raw, out NavMeshHit hit, 18f, NavMesh.AllAreas))
                return hit.position;
            return raw;
        }

        public static float GetNominalElevationY(ZoneElevation elev)
        {
            switch (elev)
            {
                case ZoneElevation.OuterCoast: return OuterCoastY;
                case ZoneElevation.LowlandValley: return LowlandValleyY;
                case ZoneElevation.HighPlateau: return HighPlateauY;
                case ZoneElevation.CentralCrown: return CentralCrownY;
                default: return LowlandValleyY;
            }
        }

        public Vector3 SnapToWalkableNavMesh(Vector3 worldPos, float searchRadius = 24f)
        {
            worldPos.y = SampleWalkableSurfaceY(worldPos);
            if (NavMesh.SamplePosition(worldPos, out NavMeshHit hit, searchRadius, NavMesh.AllAreas))
                return hit.position;
            return worldPos;
        }

        public Vector3 FindNearestDryHighground(Vector3 floodedPos)
        {
            if (Topology == null) Topology = new IslandMapTopology();
            Vector3 best = GetZoneWorldCenter(MatchSimulator.CentralCrownZoneId);
            float bestDistSq = float.MaxValue;

            for (int i = 0; i < Topology.Zones.Count; i++)
            {
                MapZoneDef z = Topology.Zones[i];
                if ((int)z.Elevation < 2) continue; // HighPlateau, StoneBridge, or CentralCrown
                Vector3 c = GetZoneWorldCenter(i);
                if (c.y < _targetWaterY + 0.5f) continue;

                float dSq = (c - floodedPos).sqrMagnitude;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    best = c;
                }
            }
            return best;
        }

        public float SampleWalkableSurfaceY(Vector3 pos)
        {
            float baseTerrainY = OuterCoastY;
            if (SculptedTerrain != null)
                baseTerrainY = SculptedTerrain.SampleHeight(pos) + SculptedTerrain.transform.position.y;

            RaycastHit[] hits = Physics.RaycastAll(new Vector3(pos.x, 35f, pos.z), Vector3.down, 50f);
            float highestWalkable = baseTerrainY;
            for (int i = 0; i < hits.Length; i++)
            {
                Collider col = hits[i].collider;
                if (col == null || col.isTrigger || col is TerrainCollider) continue;
                if (col.GetComponentInParent<NetworkUnit>() != null) continue;
                if (col.GetComponentInParent<NetworkBuilding>() != null) continue;
                if (col.GetComponentInParent<NetworkResourceNode>() != null) continue;
                if (WaterPlane != null && col.transform == WaterPlane) continue;
                if (RiverWaterStrip != null && col.transform == RiverWaterStrip) continue;
                if (col.name.StartsWith("CliffBlocker") || col.name.StartsWith("Avalanche") || col.name.StartsWith("Parapet") || col.name.StartsWith("FordFloodGate"))
                    continue;

                if (hits[i].point.y > highestWalkable)
                    highestWalkable = hits[i].point.y;
            }
            return highestWalkable;
        }

        public bool IsPositionSubmerged(Vector3 worldPos)
        {
            float surfaceY = SampleWalkableSurfaceY(worldPos);
            return surfaceY < CurrentWaterY - 0.15f;
        }

        public static float ComputeTargetWaterHeight(ClimatePhase phase, int permanentWaterTier)
        {
            // Tier 0 => -0.6m (All dry; Shallow Fords at 1.65m are walkable!)
            // Tier 1 => +1.50m (Outer Shores at 1.0m DROWN permanently; Shallow Fords at 1.65m barely stay walkable in Temperate!)
            // Tier 2 => +4.20m (Shallow Fords 1.65m & Lowland Valleys 3.2m DROWN permanently!)
            // Tier 3 => +9.20m (Even High Plateaus 8.4m submerge -> Final showdown on Central Crown 11.2m!)
            float baseWater = permanentWaterTier == 0 ? -0.60f
                            : permanentWaterTier == 1 ? 1.48f
                            : permanentWaterTier == 2 ? 4.20f
                            : 9.20f;

            if (phase == ClimatePhase.Flood)
            {
                float surgeWater = permanentWaterTier == 0 ? 4.20f  // Wave 1 Surge drowns Shores (1.0m), Fords (1.65m) & Valleys (3.2m)!
                                 : permanentWaterTier == 1 ? 4.60f
                                 : 9.20f;
                return Mathf.Max(baseWater, surgeWater);
            }

            return baseWater;
        }

        public void ApplyClimateVisualsAndGeometry(ClimatePhase phase, int permanentWaterTier, float targetWaterHeight)
        {
            _targetWaterY = targetWaterHeight;
            // In Temperate: shallow water (1.45m) flows just beneath Shallow Fords (1.65m); in Drought: drains completely (-0.5m)!
            _targetRiverY = phase == ClimatePhase.Drought ? -0.50f : 1.45f;

            // Block Shallow River Fords on NavMesh whenever Flood is active or PermanentWaterTier >= 2!
            bool fordsSubmerged = phase == ClimatePhase.Flood || permanentWaterTier >= 2;
            if (ShallowFordFloodGatesRoot != null && ShallowFordFloodGatesRoot.activeSelf != fordsSubmerged)
                ShallowFordFloodGatesRoot.SetActive(fordsSubmerged);

            bool wantIce = phase == ClimatePhase.WinterFreeze && permanentWaterTier < 2;
            if (wantIce != _iceActive && FrozenIceBridgesRoot != null)
            {
                _iceActive = wantIce;
                if (wantIce) TweenJuice.PlayPopIn(FrozenIceBridgesRoot, 0.55f);
                else TweenJuice.PlayShrinkOut(FrozenIceBridgesRoot, 0.45f, true);
            }

            bool wantAvalanche = phase == ClimatePhase.WinterFreeze;
            if (wantAvalanche != _avalancheActive && AvalancheBlockersRoot != null)
            {
                _avalancheActive = wantAvalanche;
                if (wantAvalanche) TweenJuice.PlayPopIn(AvalancheBlockersRoot, 0.45f);
                else TweenJuice.PlayShrinkOut(AvalancheBlockersRoot, 0.40f, true);
            }

            if (_visualPhase != phase)
            {
                _visualPhase = phase;
                UpdateSeasonalAtmosphereAndTrees(phase);
            }
        }

        private void UpdateSeasonalAtmosphereAndTrees(ClimatePhase phase)
        {
            // Matte, natural daylight intensities (no harsh specular blowout!)
            Color sunColor = new Color(0.98f, 0.95f, 0.88f);
            float sunIntensity = 0.95f;
            Color canopyColor = new Color(0.20f, 0.44f, 0.22f);
            Vector3 canopyScaleMult = Vector3.one;

            switch (phase)
            {
                case ClimatePhase.Drought:
                    sunColor = new Color(1.0f, 0.88f, 0.68f);
                    sunIntensity = 1.05f;
                    canopyColor = new Color(0.62f, 0.50f, 0.22f);
                    canopyScaleMult = new Vector3(0.55f, 0.58f, 0.55f);
                    break;

                case ClimatePhase.WinterFreeze:
                    sunColor = new Color(0.80f, 0.89f, 0.98f);
                    sunIntensity = 0.85f;
                    canopyColor = new Color(0.82f, 0.89f, 0.94f);
                    canopyScaleMult = new Vector3(0.95f, 1.0f, 0.95f);
                    break;

                case ClimatePhase.Flood:
                    sunColor = new Color(0.66f, 0.75f, 0.86f);
                    sunIntensity = 0.78f;
                    canopyColor = new Color(0.16f, 0.36f, 0.22f);
                    break;

                case ClimatePhase.FloodRetreat2x:
                    sunColor = new Color(0.98f, 0.96f, 0.84f);
                    sunIntensity = 1.0f;
                    canopyColor = new Color(0.22f, 0.58f, 0.26f);
                    canopyScaleMult = new Vector3(1.14f, 1.16f, 1.14f);
                    break;
            }

            if (DirectionalSun != null)
            {
                DirectionalSun.color = sunColor;
                DirectionalSun.intensity = sunIntensity;
            }

            for (int i = 0; i < ForestCanopies.Count; i++)
            {
                GameObject c = ForestCanopies[i];
                if (c == null) continue;
                TweenJuice.PlayScaleMultiplier(c, canopyScaleMult, 0.75f);
                Renderer r = c.GetComponent<Renderer>();
                if (r != null) RTSTeamColors.ApplyColor(r, canopyColor);
            }
        }

        private void Update()
        {
            CurrentWaterY = Mathf.MoveTowards(CurrentWaterY, _targetWaterY, 1.15f * Time.deltaTime);
            if (WaterPlane != null)
            {
                Vector3 p = WaterPlane.position;
                p.y = CurrentWaterY;
                WaterPlane.position = p;
            }

            if (RiverWaterStrip != null)
            {
                Vector3 rp = RiverWaterStrip.position;
                rp.y = Mathf.MoveTowards(rp.y, _targetRiverY, 1.1f * Time.deltaTime);
                RiverWaterStrip.position = rp;
            }
        }
    }
}
