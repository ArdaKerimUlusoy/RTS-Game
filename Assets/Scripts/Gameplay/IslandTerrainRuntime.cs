using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using Unity.AI.Navigation;
using RTS.Simulation;

namespace RTS.Gameplay
{
    /// <summary>
    /// V4 Sculpted Island Terrain & Dynamic Seasonal Water / Ice / Avalanche NavMesh Controller:
    /// - Rebuilds/updates NavMesh asynchronously whenever Season or Sea Level Tier changes:
    ///   * Temperate (Iliman): Deep River & Central Lake are impassable water; ONLY Shallow Fords (Z=+-88),
    ///     Crown Fords (Z=0), and High Stone Bridges (Z=+-158) can be crossed!
    ///   * Drought (Kuraklik): River & Lake drain completely -> dry riverbed & lakebed become walkable 1.35x shortcuts!
    ///   * Winter (Kis ve Don): Solid Frozen Ice Sheet (Y=1.62m) becomes walkable across Lake & River,
    ///     while Avalanches seal all 4 narrow Mountain Pass Canyons shut on the NavMesh!
    ///   * Flood (Sel) & Rising Sea Tiers (Tier 1..3): Submerged shores, fords, and valleys are carved out of NavMesh!
    /// </summary>
    public class IslandTerrainRuntime : MonoBehaviour
    {
        public static IslandTerrainRuntime Instance { get; private set; }

        public int BuilderVersion = 0;

        [Header("Terrain & Water")]
        public Terrain SculptedTerrain;
        public Transform WaterPlane;
        public Transform RiverWaterStrip;
        public GameObject FrozenIceBridgesRoot;
        public GameObject AvalancheBlockersRoot;
        public GameObject ShallowFordFloodGatesRoot;
        public NavMeshSurface IslandNavSurface;
        public NavMeshModifierVolume OceanSubmersionVolume;
        public NavMeshModifierVolume RiverWaterVolume;
        public Light DirectionalSun;

        [Header("Seasonal Props")]
        public List<GameObject> ForestCanopies = new List<GameObject>();

        public IslandMapTopology Topology { get; private set; }
        public float CurrentWaterY { get; private set; } = -0.6f;
        public float CurrentRiverY { get; private set; } = RiverWaterSurfaceY;

        // V4 Calibrated Elevation Tiers (meters)
        public const float RiverbedY = 0.35f;
        public const float RiverBlockerTopY = 1.18f;
        public const float RiverWaterSurfaceY = 1.32f;
        public const float OuterCoastY = 1.0f;
        public const float FrozenIceSurfaceY = 1.62f;
        public const float ShallowFordY = 1.68f;
        public const float CrownFordY = 1.74f;
        public const float LowlandValleyY = 3.2f;
        public const float HighPlateauY = 8.4f;
        public const float CentralCrownY = 11.2f;
        public const float BlockingRidgeY = 16.5f;

        private float _targetWaterY = -0.6f;
        private float _targetRiverY = RiverWaterSurfaceY;
        private ClimatePhase _visualPhase = ClimatePhase.ScoutSetup;
        private bool _riverHasLiquidWater = true;
        private bool _iceActive;
        private bool _avalancheActive;

        // Runtime NavMesh refresh state
        private NavMeshData _runtimeNavMeshData;
        private AsyncOperation _activeNavUpdateOp;
        private bool _pendingFollowupNavRefresh;
        private ClimatePhase _lastBakedPhase = (ClimatePhase)(-1);
        private int _lastBakedWaterTier = -1;
        private float _lastBakedOceanCutoff = -999f;

        private void Awake()
        {
            Instance = this;
            Topology = new IslandMapTopology();
            if (SculptedTerrain == null)
                SculptedTerrain = GetComponentInChildren<Terrain>();

            EnsureRuntimeNavMeshSetup();
        }

        private void OnDestroy()
        {
            if (Instance == this)
                Instance = null;
        }

        private void EnsureRuntimeNavMeshSetup()
        {
            if (IslandNavSurface == null)
                IslandNavSurface = GetComponent<NavMeshSurface>();
            if (IslandNavSurface == null)
                IslandNavSurface = gameObject.AddComponent<NavMeshSurface>();

            IslandNavSurface.collectObjects = CollectObjects.Children;
            IslandNavSurface.useGeometry = NavMeshCollectGeometry.PhysicsColliders;

            // Ensure purely visual water planes & foliage are never baked as walkable surfaces
            if (WaterPlane != null) MarkIgnoredFromNavBuild(WaterPlane.gameObject);
            if (RiverWaterStrip != null) MarkIgnoredFromNavBuild(RiverWaterStrip.gameObject);
            for (int i = 0; i < ForestCanopies.Count; i++)
            {
                if (ForestCanopies[i] != null && ForestCanopies[i].transform.parent != null)
                    MarkIgnoredFromNavBuild(ForestCanopies[i].transform.parent.gameObject);
            }

            // Ensure FrozenIceBridgesRoot has real physics colliders at Y = FrozenIceSurfaceY so Winter bakes walkable ice!
            if (FrozenIceBridgesRoot != null)
            {
                EnsureIceColliders(FrozenIceBridgesRoot);
            }

            // Ensure AvalancheBlockersRoot has NavMeshModifierVolumes sealing the 4 Mountain Pass canyons
            if (AvalancheBlockersRoot != null)
            {
                EnsureAvalancheModifierVolumes(AvalancheBlockersRoot);
            }

            // Ensure OceanSubmersionVolume (carves ocean floor + rising Flood tiers)
            if (OceanSubmersionVolume == null)
            {
                Transform existing = transform.Find("OceanSubmersionVolume");
                GameObject go = existing != null ? existing.gameObject : new GameObject("OceanSubmersionVolume");
                go.transform.SetParent(transform, false);
                go.transform.localPosition = Vector3.zero;
                OceanSubmersionVolume = go.GetComponent<NavMeshModifierVolume>();
                if (OceanSubmersionVolume == null)
                    OceanSubmersionVolume = go.AddComponent<NavMeshModifierVolume>();
                OceanSubmersionVolume.area = 1; // Not Walkable
            }

            // Ensure RiverWaterVolume (carves deep river gorge & central lake in Temperate; disabled in Drought!)
            if (RiverWaterVolume == null)
            {
                Transform existing = transform.Find("RiverWaterVolume");
                GameObject go = existing != null ? existing.gameObject : new GameObject("RiverWaterVolume");
                go.transform.SetParent(transform, false);
                go.transform.localPosition = Vector3.zero;
                RiverWaterVolume = go.GetComponent<NavMeshModifierVolume>();
                if (RiverWaterVolume == null)
                    RiverWaterVolume = go.AddComponent<NavMeshModifierVolume>();
                RiverWaterVolume.area = 1; // Not Walkable
            }
            RiverWaterVolume.center = new Vector3(0f, (RiverBlockerTopY - 6.0f) * 0.5f, 0f);
            RiverWaterVolume.size = new Vector3(124f, RiverBlockerTopY + 6.0f, 404f);

            // Clone NavMeshData for runtime so Play Mode seasonal rebuilds never mutate Editor scene data
            if (IslandNavSurface.navMeshData != null)
            {
                _runtimeNavMeshData = Instantiate(IslandNavSurface.navMeshData);
                _runtimeNavMeshData.name = "RuntimeIslandNavMeshData";
                IslandNavSurface.RemoveData();
                IslandNavSurface.navMeshData = _runtimeNavMeshData;
                IslandNavSurface.AddData();
            }
            else
            {
                ConfigureVolumesForClimate(ClimatePhase.ScoutSetup, 0, -0.6f);
                IslandNavSurface.BuildNavMesh();
                _runtimeNavMeshData = IslandNavSurface.navMeshData;
            }

            // Apply initial ScoutSetup / Temperate water blockers immediately
            ApplyClimateVisualsAndGeometry(ClimatePhase.ScoutSetup, 0, ComputeTargetWaterHeight(ClimatePhase.ScoutSetup, 0));
        }

        private static void MarkIgnoredFromNavBuild(GameObject go)
        {
            if (go == null) return;
            NavMeshModifier mod = go.GetComponent<NavMeshModifier>();
            if (mod == null)
                mod = go.AddComponent<NavMeshModifier>();
            mod.ignoreFromBuild = true;

            Collider col = go.GetComponent<Collider>();
            if (col != null)
                col.enabled = false;
        }

        private static void EnsureIceColliders(GameObject iceRoot)
        {
            Transform[] children = iceRoot.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < children.Length; i++)
            {
                Transform t = children[i];
                if (t == iceRoot.transform) continue;
                MeshFilter mf = t.GetComponent<MeshFilter>();
                if (mf == null) continue;

                // Position top surface cleanly at FrozenIceSurfaceY (1.62m)
                Vector3 lp = t.localPosition;
                float halfH = Mathf.Max(0.12f, t.localScale.y * 0.5f);
                if (t.name.Contains("Cylinder") || t.name.Contains("Lake"))
                    halfH = t.localScale.y; // Unity primitive Cylinder height is 2.0 * scale.y
                lp.y = FrozenIceSurfaceY - halfH;
                t.localPosition = lp;

                Collider col = t.GetComponent<Collider>();
                if (col == null)
                {
                    BoxCollider bc = t.gameObject.AddComponent<BoxCollider>();
                    if (t.name.Contains("Lake"))
                        bc.size = new Vector3(0.92f, 2.0f, 0.92f);
                    else
                        bc.size = Vector3.one;
                }
                else
                {
                    col.enabled = true;
                }

                NavMeshModifier mod = t.GetComponent<NavMeshModifier>();
                if (mod != null)
                {
                    mod.ignoreFromBuild = false;
                    mod.overrideArea = true;
                    mod.area = 0; // Walkable Ice!
                }
            }
        }

        private static void EnsureAvalancheModifierVolumes(GameObject avRoot)
        {
            for (int i = 0; i < avRoot.transform.childCount; i++)
            {
                GameObject slide = avRoot.transform.GetChild(i).gameObject;
                NavMeshModifierVolume vol = slide.GetComponent<NavMeshModifierVolume>();
                if (vol == null)
                    vol = slide.AddComponent<NavMeshModifierVolume>();
                vol.area = 1; // Not Walkable
                // Local size scaled by slide's localScale (or 1,1,1 if root container)
                Vector3 ls = slide.transform.localScale;
                vol.center = Vector3.zero;
                vol.size = new Vector3(
                    22f / Mathf.Max(0.1f, Mathf.Abs(ls.x)),
                    18f / Mathf.Max(0.1f, Mathf.Abs(ls.y)),
                    22f / Mathf.Max(0.1f, Mathf.Abs(ls.z)));
            }
        }

        public Vector3 GetZoneWorldCenter(int zoneId)
        {
            if (Topology == null) Topology = new IslandMapTopology();
            MapZoneDef z = Topology.Zones[Mathf.Clamp(zoneId, 0, Topology.Zones.Count - 1)];
            Vector3 raw = new Vector3(z.WorldX, GetNominalElevationY(z.Elevation), z.WorldZ);
            raw.y = SampleWalkableSurfaceY(raw);
            if (NavMesh.SamplePosition(raw, out NavMeshHit hit, 22f, NavMesh.AllAreas))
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

        public Vector3 SnapToWalkableNavMesh(Vector3 worldPos, float searchRadius = 28f)
        {
            worldPos.y = SampleWalkableSurfaceY(worldPos);
            // Walkable mask = area 0 (1 << 0) so move orders never snap onto unwalkable water!
            int walkableMask = 1 << 0;
            if (NavMesh.SamplePosition(worldPos, out NavMeshHit hit, searchRadius, walkableMask))
                return hit.position;
            if (NavMesh.SamplePosition(worldPos, out hit, searchRadius * 1.8f, walkableMask))
                return hit.position;
            return worldPos;
        }

        public Vector3 FindNearestDryHighground(Vector3 floodedPos)
        {
            // Used by mired units/buildings escaping immediate water
            float curWater = Mathf.Max(_targetWaterY, CurrentWaterY);
            if (curWater < LowlandValleyY - 0.5f)
            {
                int walkableMask = 1 << 0;
                if (NavMesh.SamplePosition(floodedPos, out NavMeshHit nearDry, 55f, walkableMask))
                {
                    if (!IsPositionSubmerged(nearDry.position) && nearDry.position.y >= curWater + 0.45f)
                        return nearDry.position;
                }
            }
            return FindSafeEvacuationSpot(floodedPos, curWater, -1);
        }

        /// <summary>
        /// Finds a dry, uncrowded, easy-to-reach camp spot strictly above <paramref name="waterLevelToSurvive"/>.
        /// Prevents pack-and-resettle loops during Early Warning (when _targetWaterY hasn't risen yet!)
        /// and assigns each team its own clean quadrant on Central Crown Citadel during the Final Great Flood.
        /// </summary>
        public Vector3 FindSafeEvacuationSpot(Vector3 currentPos, float waterLevelToSurvive, int teamId = -1)
        {
            if (Topology == null) Topology = new IslandMapTopology();
            float minSafeY = Mathf.Max(_targetWaterY, waterLevelToSurvive) + 0.60f;
            int walkableMask = 1 << 0;

            // CASE A: Final Great Flood (Sea Tier 3 = 9.20m) -> ONLY Central Crown Citadel (Y = 11.2m) survives!
            if (minSafeY > HighPlateauY + 0.35f)
            {
                Vector3 crownCenter = GetZoneWorldCenter(MatchSimulator.CentralCrownZoneId);
                Vector3 bestSpot = crownCenter;
                float bestScore = float.MinValue;

                // Evaluate 8 clean landing spots around the 22.8m-radius Crown Plaza so 4 teams never pile on (0,0)
                for (int i = 0; i < 9; i++)
                {
                    Vector3 cand;
                    if (i == 8)
                    {
                        cand = new Vector3(0f, CentralCrownY, 0f);
                    }
                    else
                    {
                        float ang = (i * Mathf.PI * 0.25f) + Mathf.PI * 0.125f;
                        cand = new Vector3(Mathf.Cos(ang) * 10.5f, CentralCrownY, Mathf.Sin(ang) * 10.5f);
                    }

                    cand.y = SampleWalkableSurfaceY(cand);
                    if (NavMesh.SamplePosition(cand, out NavMeshHit hit, 8f, walkableMask))
                        cand = hit.position;

                    if (cand.y < CentralCrownY - 1.0f) continue;

                    // Prefer spot closest to our approach vector (North vs South Causeway) & away from other Town Halls!
                    float score = -Vector3.Distance(currentPos, cand) * 0.45f;
                    if (teamId >= 0 && i == (teamId * 2) % 8)
                        score += 8f; // Deterministic tie-break per team

                    for (int b = 0; b < NetworkBuilding.AllBuildings.Count; b++)
                    {
                        NetworkBuilding bld = NetworkBuilding.AllBuildings[b];
                        if (bld == null || !bld.IsSpawned || bld.BType != BuildingType.TownHall) continue;
                        if (bld.OwnerTeamId.Value == teamId) continue;

                        Vector3 occupiedPos = bld.CurrentTHState == TownHallState.Deployed
                            ? bld.transform.position
                            : bld.SyncedDestination.Value;
                        float d = Vector2.Distance(new Vector2(cand.x, cand.z), new Vector2(occupiedPos.x, occupiedPos.z));
                        if (d < 13.5f)
                            score -= (13.5f - d) * 24f;
                    }

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestSpot = cand;
                    }
                }
                return bestSpot;
            }

            // CASE B: Flood Waves 1 & 2 (4.20m / 4.60m) -> High Plateaus (Zones 10..13, Y=8.4m) & Central Crown (16) are safe!
            // Never settle a Town Hall on narrow Stone Bridges (Zones 14 & 15)!
            int[] candidateZones = { 10, 11, 12, 13, MatchSimulator.CentralCrownZoneId };
            Vector3 bestPlateauSpot = GetZoneWorldCenter(MatchSimulator.CentralCrownZoneId);
            float bestPlatScore = float.MinValue;

            for (int idx = 0; idx < candidateZones.Length; idx++)
            {
                int zid = candidateZones[idx];
                Vector3 c = GetZoneWorldCenter(zid);
                if (c.y < minSafeY) continue;

                float score = -Vector3.Distance(currentPos, c);
                if (teamId >= 0 && zid == 10 + teamId)
                    score += 55f; // Prefer own home quadrant High Plateau!

                for (int b = 0; b < NetworkBuilding.AllBuildings.Count; b++)
                {
                    NetworkBuilding bld = NetworkBuilding.AllBuildings[b];
                    if (bld == null || !bld.IsSpawned || bld.BType != BuildingType.TownHall) continue;
                    if (bld.OwnerTeamId.Value == teamId) continue;

                    Vector3 occupiedPos = bld.CurrentTHState == TownHallState.Deployed
                        ? bld.transform.position
                        : bld.SyncedDestination.Value;
                    if (Vector3.Distance(c, occupiedPos) < 34f)
                        score -= 140f;
                }

                if (score > bestPlatScore)
                {
                    bestPlatScore = score;
                    bestPlateauSpot = c;
                }
            }

            return bestPlateauSpot;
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
                if (col == null || !col.enabled || col.isTrigger || col is TerrainCollider) continue;
                if (col.GetComponentInParent<NetworkUnit>() != null) continue;
                if (col.GetComponentInParent<NetworkBuilding>() != null) continue;
                if (col.GetComponentInParent<NetworkResourceNode>() != null) continue;
                if (WaterPlane != null && col.transform == WaterPlane) continue;
                if (RiverWaterStrip != null && col.transform == RiverWaterStrip) continue;
                if (col.name.StartsWith("CliffBlocker") || col.name.StartsWith("Avalanche") ||
                    col.name.StartsWith("Parapet") || col.name.StartsWith("FordFloodGate"))
                    continue;

                if (hits[i].point.y > highestWalkable)
                    highestWalkable = hits[i].point.y;
            }
            return highestWalkable;
        }

        public bool IsInsideRiverOrLakeBasinXZ(Vector3 worldPos)
        {
            return Mathf.Abs(worldPos.x) <= 62f && Mathf.Abs(worldPos.z) <= 198f;
        }

        public bool IsPositionSubmerged(Vector3 worldPos)
        {
            float surfaceY = SampleWalkableSurfaceY(worldPos);
            // 1. Ocean / Rising Sea / Flood Submersion
            if (surfaceY < CurrentWaterY - 0.15f)
                return true;

            // 2. Deep River & Central Lake Liquid Water (Temperate / FloodRetreat):
            // If units were fighting in the dry riverbed during Drought or on Frozen Ice during Winter
            // and liquid river water returns, deep basin (< 1.18m) is submerged water!
            if (_riverHasLiquidWater && !_iceActive && IsInsideRiverOrLakeBasinXZ(worldPos))
            {
                if (surfaceY < RiverBlockerTopY && CurrentRiverY > surfaceY + 0.15f)
                    return true;
            }
            return false;
        }

        public static float ComputeTargetWaterHeight(ClimatePhase phase, int permanentWaterTier)
        {
            float baseWater = permanentWaterTier == 0 ? -0.60f
                            : permanentWaterTier == 1 ? 1.48f
                            : permanentWaterTier == 2 ? 4.20f
                            : 9.20f;

            if (phase == ClimatePhase.Flood)
            {
                float surgeWater = permanentWaterTier == 0 ? 4.20f
                                 : permanentWaterTier == 1 ? 4.60f
                                 : 9.20f;
                return Mathf.Max(baseWater, surgeWater);
            }

            return baseWater;
        }

        private float ConfigureVolumesForClimate(ClimatePhase phase, int permanentWaterTier, float targetWaterHeight)
        {
            // Ocean cutoff: blocks -3.4m ocean floor at Tier 0 (+0.12m), Shore (1.0m) at Tier 1 (1.40m),
            // Valleys/Fords (3.2m) in Flood/Tier 2 (4.12m), and Plateaus (8.4m) in Final Flood Tier 3 (9.12m)
            float oceanCutoffY = Mathf.Max(0.12f, targetWaterHeight - 0.08f);
            if (OceanSubmersionVolume != null)
            {
                OceanSubmersionVolume.center = new Vector3(0f, (oceanCutoffY - 12.0f) * 0.5f, 0f);
                OceanSubmersionVolume.size = new Vector3(920f, oceanCutoffY + 12.0f, 840f);
                if (!OceanSubmersionVolume.gameObject.activeSelf)
                    OceanSubmersionVolume.gameObject.SetActive(true);
            }

            // Deep River & Central Lake blocker:
            // - ON in ScoutSetup, Temperate (Iliman), Flood, FloodRetreat2x -> units MUST use Fords or Bridges!
            // - OFF in Drought (Kuraklik) -> dry riverbed opens as a walkable shortcut!
            // - In WinterFreeze (Cold): FrozenIceBridgesRoot sits at Y=1.62m ABOVE RiverBlockerTopY (1.18m),
            //   making the Frozen Lake & River solid walkable ice!
            bool blockDeepRiver = (phase != ClimatePhase.Drought);
            if (RiverWaterVolume != null && RiverWaterVolume.gameObject.activeSelf != blockDeepRiver)
            {
                RiverWaterVolume.gameObject.SetActive(blockDeepRiver);
            }

            bool fordsSubmerged = phase == ClimatePhase.Flood || permanentWaterTier >= 2;
            if (ShallowFordFloodGatesRoot != null && ShallowFordFloodGatesRoot.activeSelf != fordsSubmerged)
                ShallowFordFloodGatesRoot.SetActive(fordsSubmerged);

            bool wantIce = phase == ClimatePhase.WinterFreeze && permanentWaterTier < 2;
            if (FrozenIceBridgesRoot != null)
            {
                // Keep physics collider scale at 1.0 immediately so UpdateNavMesh bakes exact ice geometry!
                FrozenIceBridgesRoot.transform.localScale = Vector3.one;
                if (FrozenIceBridgesRoot.activeSelf != wantIce)
                    FrozenIceBridgesRoot.SetActive(wantIce);
            }
            _iceActive = wantIce;

            bool wantAvalanche = phase == ClimatePhase.WinterFreeze;
            if (AvalancheBlockersRoot != null)
            {
                // Keep modifier volume scale at 1.0 immediately so UpdateNavMesh seals all 4 passes!
                AvalancheBlockersRoot.transform.localScale = Vector3.one;
                if (AvalancheBlockersRoot.activeSelf != wantAvalanche)
                    AvalancheBlockersRoot.SetActive(wantAvalanche);
            }
            _avalancheActive = wantAvalanche;

            return oceanCutoffY;
        }

        public void ApplyClimateVisualsAndGeometry(ClimatePhase phase, int permanentWaterTier, float targetWaterHeight)
        {
            _targetWaterY = targetWaterHeight;
            _riverHasLiquidWater = (phase != ClimatePhase.Drought) && (phase != ClimatePhase.WinterFreeze);
            _targetRiverY = phase == ClimatePhase.Drought ? -0.65f : RiverWaterSurfaceY;

            float oceanCutoffY = ConfigureVolumesForClimate(phase, permanentWaterTier, targetWaterHeight);

            bool navNeedsRefresh = _lastBakedPhase != phase ||
                                   _lastBakedWaterTier != permanentWaterTier ||
                                   Mathf.Abs(_lastBakedOceanCutoff - oceanCutoffY) > 0.05f;

            if (navNeedsRefresh)
            {
                _lastBakedPhase = phase;
                _lastBakedWaterTier = permanentWaterTier;
                _lastBakedOceanCutoff = oceanCutoffY;
                TriggerDynamicNavMeshRefresh();
            }

            if (_visualPhase != phase)
            {
                _visualPhase = phase;
                UpdateSeasonalAtmosphereAndTrees(phase);
            }
        }

        public void TriggerDynamicNavMeshRefresh()
        {
            if (IslandNavSurface == null || _runtimeNavMeshData == null) return;

            if (_activeNavUpdateOp != null && !_activeNavUpdateOp.isDone)
            {
                _pendingFollowupNavRefresh = true;
                return;
            }

            _pendingFollowupNavRefresh = false;
            _activeNavUpdateOp = IslandNavSurface.UpdateNavMesh(_runtimeNavMeshData);
            if (_activeNavUpdateOp != null)
            {
                _activeNavUpdateOp.completed += OnNavMeshRefreshCompleted;
            }
        }

        private void OnNavMeshRefreshCompleted(AsyncOperation op)
        {
            _activeNavUpdateOp = null;
            if (_pendingFollowupNavRefresh)
            {
                TriggerDynamicNavMeshRefresh();
                return;
            }

            // Re-validate and re-path all server units & mobile caravans onto the updated seasonal NavMesh!
            for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
            {
                NetworkUnit u = NetworkUnit.AllUnits[i];
                if (u != null && u.IsSpawned && u.IsServer)
                    u.ServerOnSeasonalNavMeshUpdated();
            }
            for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
            {
                NetworkBuilding b = NetworkBuilding.AllBuildings[i];
                if (b != null && b.IsSpawned && b.IsServer)
                    b.ServerOnSeasonalNavMeshUpdated();
            }
        }

        private void UpdateSeasonalAtmosphereAndTrees(ClimatePhase phase)
        {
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

            // KayKit trees are textured, so they get a multiplicative seasonal tint instead of a flat colour
            Color kayKitTint = Color.white;
            switch (phase)
            {
                case ClimatePhase.Drought: kayKitTint = new Color(1.35f, 1.05f, 0.55f); break;
                case ClimatePhase.WinterFreeze: kayKitTint = new Color(1.45f, 1.5f, 1.6f); break;
                case ClimatePhase.Flood: kayKitTint = new Color(0.78f, 0.88f, 0.92f); break;
                case ClimatePhase.FloodRetreat2x: kayKitTint = new Color(1.0f, 1.18f, 0.92f); break;
            }

            for (int i = 0; i < ForestCanopies.Count; i++)
            {
                GameObject c = ForestCanopies[i];
                if (c == null) continue;
                TweenJuice.PlayScaleMultiplier(c, canopyScaleMult, 0.75f);
                if (c.GetComponent<KayKitSkinMarker>() != null)
                {
                    Renderer[] rs = c.GetComponentsInChildren<Renderer>();
                    for (int k = 0; k < rs.Length; k++) RTSTeamColors.ApplyColor(rs[k], kayKitTint);
                    continue;
                }
                Renderer r = c.GetComponent<Renderer>();
                if (r != null) RTSTeamColors.ApplyColor(r, canopyColor);
            }
        }

        private void Update()
        {
            CurrentWaterY = Mathf.MoveTowards(CurrentWaterY, _targetWaterY, 1.35f * Time.deltaTime);
            if (WaterPlane != null)
            {
                Vector3 p = WaterPlane.position;
                p.y = CurrentWaterY;
                WaterPlane.position = p;
            }

            CurrentRiverY = Mathf.MoveTowards(CurrentRiverY, _targetRiverY, 1.25f * Time.deltaTime);
            if (RiverWaterStrip != null)
            {
                Vector3 rp = RiverWaterStrip.position;
                rp.y = CurrentRiverY;
                RiverWaterStrip.position = rp;
            }
        }
    }
}
