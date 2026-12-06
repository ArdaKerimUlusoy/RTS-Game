using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using RTS.Simulation;

namespace RTS.Gameplay
{
    public class RealtimeSkirmishAI
    {
        public readonly int TeamId;
        public readonly AIArchetype Archetype;

        private readonly System.Random _rng;
        private float _thinkTimer;
        private float _scoutOrderTimer;
        private bool _dispatchedInitialScout;
        private bool _settledInScoutPhase;
        private int _scoutWaypointIdx;

        // ---- Army objective commitment (prevents "march halfway, turn around" flip-flopping) ----
        private bool _hasObjective;
        private Vector3 _objectivePos;
        private AIActionIntent _objectiveIntent;
        private Object _objectiveRef;          // NetworkResourceNode / NetworkBuilding / NetworkSubEventActor
        private float _objectiveSince;
        private float _lastOrderTime = -99f;
        private Vector3 _lastOrderPos;
        private const float SwitchMargin = 32f;
        private const float MinCommitSeconds = 11f;

        public RealtimeSkirmishAI(int teamId, AIArchetype archetype, int seed)
        {
            TeamId = teamId;
            Archetype = archetype;
            _rng = new System.Random(seed);
            _thinkTimer = 0.4f + (float)_rng.NextDouble() * 0.5f;
        }

        public void TickServer(RTSMatchManager mgr, float dt)
        {
            if (IslandTerrainRuntime.Instance == null) return;

            UpdateDedicatedScoutRider(mgr, dt);

            NetworkBuilding myTH = FindMyTownHall();
            if (myTH == null) return;

            if (mgr.CurrentPhase == ClimatePhase.ScoutSetup)
            {
                mgr.ServerSetPlayerIntent(TeamId, AIActionIntent.ScoutingIsland);
                if (!_settledInScoutPhase && mgr.ClimateNet.Value.PhaseTimeRemaining <= mgr.Config.ScoutDuration - 4.5f)
                {
                    _settledInScoutPhase = true;
                    int zoneId = PickInitialScoutZone();
                    Vector3 settlePos = IslandTerrainRuntime.Instance.GetZoneWorldCenter(zoneId);
                    if (zoneId != TeamId)
                        mgr.ServerRelocateNomadCamp(TeamId, settlePos);
                }

                // Once settled during ScoutSetup, immediately capture adjacent uncontested nodes & place outposts!
                _thinkTimer -= dt;
                if (_settledInScoutPhase && myTH.CurrentTHState == TownHallState.Deployed && _thinkTimer <= 0f)
                {
                    _thinkTimer = 1.4f;
                    BuildOutpostsOnOwnedNodes(mgr, floodSoon: false);
                    DispatchScoutPhaseLocalCapture(myTH);
                }
                return;
            }

            _thinkTimer -= dt;
            if (_thinkTimer > 0f) return;
            _thinkTimer = 1.4f + (float)_rng.NextDouble() * 0.4f;

            if (EvaluateNomadFloodEvacuation(mgr, myTH))
            {
                mgr.ServerSetPlayerIntent(TeamId, AIActionIntent.EvacuatingFlood);
            }

            EvaluateEconomyAndBuildings(mgr, myTH);
            EvaluateUpgradesAndUnits(mgr, myTH);
            EvaluateInfantryLineTactics(mgr, myTH);
        }

        private void DispatchScoutPhaseLocalCapture(NetworkBuilding myTH)
        {
            List<NetworkUnit> localSquad = new List<NetworkUnit>();
            for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
            {
                NetworkUnit u = NetworkUnit.AllUnits[i];
                if (u != null && u.IsSpawned && u.OwnerTeamId.Value == TeamId && !u.IsScout.Value && !u.IsFloodMired.Value)
                    localSquad.Add(u);
            }
            if (localSquad.Count == 0) return;

            // Fan starting units onto uncaptured, uncontested nodes right around our settled camp!
            List<NetworkResourceNode> freeNearby = FindUncontestedLocalNodes(myTH.transform.position, 92f);
            if (freeNearby.Count == 0) return;

            for (int i = 0; i < localSquad.Count; i++)
            {
                NetworkResourceNode targetNode = freeNearby[i % freeNearby.Count];
                Vector3 offset = new Vector3((i % 3 - 1) * 1.8f, 0f, ((i / 3) % 2 == 0 ? 1.5f : -1.5f));
                Vector3 dest = targetNode.transform.position + offset;
                localSquad[i].ServerOrderMove(dest, targetNode.transform.position - localSquad[i].transform.position);
            }
        }

        private List<NetworkResourceNode> FindUncontestedLocalNodes(Vector3 origin, float maxRadius)
        {
            List<NetworkResourceNode> result = new List<NetworkResourceNode>();
            float maxSq = maxRadius * maxRadius;

            for (int i = 0; i < NetworkResourceNode.AllNodes.Count; i++)
            {
                NetworkResourceNode n = NetworkResourceNode.AllNodes[i];
                if (n == null || !n.IsSpawned || TeamRelations.AreAllies(TeamId, n.OwnerPlayerId.Value) || n.IsSubmerged()) continue;
                float dSq = (n.transform.position - origin).sqrMagnitude;
                if (dSq > maxSq) continue;
                if (n.IsContestedByEnemyOf(TeamId, 22f)) continue;
                if (!IsReachableOnNavMesh(origin, n.transform.position)) continue;
                result.Add(n);
            }

            result.Sort((a, b) =>
                (a.transform.position - origin).sqrMagnitude.CompareTo((b.transform.position - origin).sqrMagnitude));
            return result;
        }

        private void UpdateDedicatedScoutRider(RTSMatchManager mgr, float dt)
        {
            _scoutOrderTimer -= dt;
            if (_scoutOrderTimer > 0f && _dispatchedInitialScout) return;
            _scoutOrderTimer = 4.5f;
            _dispatchedInitialScout = true;

            NetworkUnit myScout = null;
            for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
            {
                var u = NetworkUnit.AllUnits[i];
                if (u != null && u.IsSpawned && u.OwnerTeamId.Value == TeamId && u.IsScout.Value && !u.IsFloodMired.Value)
                {
                    myScout = u;
                    break;
                }
            }
            if (myScout == null) return;

            // Opportunistic uncontested resource capture: if the Scout Rider finds a free uncontested node nearby,
            // stay inside its ring until captured (~7s) instead of riding right past free resources!
            NetworkResourceNode freeNearScout = null;
            float bestScoutNodeDistSq = 36f * 36f;
            for (int i = 0; i < NetworkResourceNode.AllNodes.Count; i++)
            {
                NetworkResourceNode n = NetworkResourceNode.AllNodes[i];
                if (n == null || !n.IsSpawned || TeamRelations.AreAllies(TeamId, n.OwnerPlayerId.Value) || n.IsSubmerged()) continue;
                if (n.IsContestedByEnemyOf(TeamId, 24f)) continue;

                float dSq = (n.transform.position - myScout.transform.position).sqrMagnitude;
                if (dSq < bestScoutNodeDistSq && IsReachableOnNavMesh(myScout.transform.position, n.transform.position))
                {
                    bestScoutNodeDistSq = dSq;
                    freeNearScout = n;
                }
            }

            if (freeNearScout != null)
            {
                myScout.ServerOrderMove(freeNearScout.transform.position, freeNearScout.transform.position - myScout.transform.position);
                _scoutOrderTimer = 2.5f;
                return;
            }

            // 17-Zone IDs: Shore=0..3, Valley=4..7, ShallowFord=8..9, HighPlateau=10..13, StoneBridge=14..15, Crown=16
            int shore = TeamId;
            int valley = 4 + TeamId;
            int shallowFord = (TeamId == 0 || TeamId == 2) ? 8 : 9;
            int plateau = 10 + TeamId;
            int bridge = (TeamId == 0 || TeamId == 2) ? 14 : 15;

            Vector3 reconTarget;
            NetClimateState c = mgr.ClimateNet.Value;

            if (mgr.CurrentPhase == ClimatePhase.ScoutSetup)
            {
                int[] tour = { shore, valley, plateau, shallowFord };
                int z = tour[_scoutWaypointIdx % tour.Length];
                _scoutWaypointIdx++;
                reconTarget = IslandTerrainRuntime.Instance.GetZoneWorldCenter(z);
            }
            else if ((SubEventType)c.ActiveSubEvent != SubEventType.None && !IslandTerrainRuntime.Instance.IsPositionSubmerged(c.SubEventWorldPos))
            {
                reconTarget = c.SubEventWorldPos;
            }
            else
            {
                int[] patrol = { valley, shallowFord, MatchSimulator.CentralCrownZoneId, bridge, plateau };
                int z = patrol[_scoutWaypointIdx % patrol.Length];
                _scoutWaypointIdx++;
                reconTarget = IslandTerrainRuntime.Instance.GetZoneWorldCenter(z);
                if (IslandTerrainRuntime.Instance.IsPositionSubmerged(reconTarget))
                    reconTarget = IslandTerrainRuntime.Instance.GetZoneWorldCenter(MatchSimulator.CentralCrownZoneId);
            }

            myScout.ServerOrderMove(reconTarget, reconTarget - myScout.transform.position);
        }

        private int PickInitialScoutZone()
        {
            int richOuterShore = TeamId;      // 0..3: 1.65x Shipwreck & Fishery boom!
            int safeHighPlateau = 10 + TeamId; // 10..13: Safe Highland stronghold!

            switch (Archetype)
            {
                case AIArchetype.Outrider:
                case AIArchetype.NomadKing:
                    return richOuterShore;
                case AIArchetype.Highlander:
                case AIArchetype.Warlord:
                default:
                    return safeHighPlateau;
            }
        }

        private NetworkBuilding FindMyTownHall()
        {
            for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
            {
                var b = NetworkBuilding.AllBuildings[i];
                if (b != null && b.IsSpawned && b.OwnerTeamId.Value == TeamId && b.BType == BuildingType.TownHall)
                    return b;
            }
            return null;
        }

        private static float EvaluateUpcomingFloodWaterY(NetClimateState c)
        {
            bool floodWarning = c.EarlyWarningActive && (ClimatePhase)c.NextPhase == ClimatePhase.Flood;
            bool floodActive = (ClimatePhase)c.CurrentPhase == ClimatePhase.Flood;
            if (!floodWarning && !floodActive)
                return c.TargetWaterHeight;

            // On the Last Wave (PermanentWaterTier >= 2 and NextPhase == Flood), water surges to Tier 3 = 9.20m!
            int effectiveTier = (floodWarning && c.PermanentWaterTier >= 2) ? 3 : c.PermanentWaterTier;
            return IslandTerrainRuntime.ComputeTargetWaterHeight(ClimatePhase.Flood, effectiveTier);
        }

        private bool EvaluateNomadFloodEvacuation(RTSMatchManager mgr, NetworkBuilding myTH)
        {
            NetClimateState c = mgr.ClimateNet.Value;
            bool floodWarning = c.EarlyWarningActive && (ClimatePhase)c.NextPhase == ClimatePhase.Flood;
            bool floodActive = (ClimatePhase)c.CurrentPhase == ClimatePhase.Flood;

            if (floodWarning)
                mgr.ServerSalvageLowlandOutposts(TeamId);

            float upcomingWaterY = EvaluateUpcomingFloodWaterY(c);

            if (myTH.CurrentTHState != TownHallState.Deployed)
                return true;

            bool campThreatened = ((floodWarning || floodActive) && myTH.transform.position.y < upcomingWaterY + 0.60f) ||
                                  IslandTerrainRuntime.Instance.IsPositionSubmerged(myTH.transform.position);

            if (campThreatened)
            {
                Vector3 safeSpot = IslandTerrainRuntime.Instance.FindSafeEvacuationSpot(
                    myTH.transform.position, upcomingWaterY, TeamId);

                // Guard against packing up to settle on the same elevation/spot
                Vector2 planar = new Vector2(safeSpot.x - myTH.transform.position.x, safeSpot.z - myTH.transform.position.z);
                if (planar.sqrMagnitude > 9.0f * 9.0f &&
                    (safeSpot.y > myTH.transform.position.y + 0.8f || myTH.IsWaterlogged.Value))
                {
                    mgr.ServerRelocateNomadCamp(TeamId, safeSpot);
                    return true;
                }
            }
            return false;
        }

        private void BuildOutpostsOnOwnedNodes(RTSMatchManager mgr, bool floodSoon)
        {
            float dangerWaterY = floodSoon ? EvaluateUpcomingFloodWaterY(mgr.ClimateNet.Value) + 0.5f : -99f;
            for (int i = 0; i < NetworkResourceNode.AllNodes.Count; i++)
            {
                var n = NetworkResourceNode.AllNodes[i];
                if (n == null || !n.IsSpawned || n.OwnerPlayerId.Value != TeamId || n.HasOutpost.Value || n.IsSubmerged())
                    continue;
                if (floodSoon && n.transform.position.y < dangerWaterY)
                    continue;

                mgr.ServerTryConstructBuilding(TeamId, BuildingType.ResourceOutpost, n.transform.position);
            }
        }

        private float _nextBuildAllowedTime;

        private void EvaluateEconomyAndBuildings(RTSMatchManager mgr, NetworkBuilding myTH)
        {
            NetPlayerEconomyState ps = mgr.PlayersNet[TeamId];
            NetClimateState c = mgr.ClimateNet.Value;

            bool floodSoon = c.EarlyWarningActive && (ClimatePhase)c.NextPhase == ClimatePhase.Flood;
            BuildOutpostsOnOwnedNodes(mgr, floodSoon);

            // Prevent AI from spamming buildings as instant defensive meatshields during an active raid!
            bool baseUnderAttack = false;
            for (int u = 0; u < NetworkUnit.AllUnits.Count; u++)
            {
                var eu = NetworkUnit.AllUnits[u];
                if (eu == null || !eu.IsSpawned || !TeamRelations.AreEnemies(TeamId, eu.OwnerTeamId.Value)) continue;
                if ((eu.transform.position - myTH.transform.position).sqrMagnitude <= 30f * 30f)
                {
                    baseUnderAttack = true;
                    break;
                }
            }

            bool deployed = myTH.CurrentTHState == TownHallState.Deployed;
            if (baseUnderAttack || Time.time < _nextBuildAllowedTime)
                return;

            if (deployed && ps.SupplyCap < mgr.Config.MaxSupplyCap && ps.CurrentSupply + 2.2f >= ps.SupplyCap &&
                BaseLayoutPlanner.TryFindBuildSpot(myTH, BuildingType.NomadYurt, out Vector3 yurtSpot))
            {
                if (mgr.ServerTryConstructBuilding(TeamId, BuildingType.NomadYurt, yurtSpot))
                {
                    _nextBuildAllowedTime = Time.time + 4.5f;
                    return;
                }
            }

            bool winterSoon = mgr.CurrentPhase == ClimatePhase.WinterFreeze ||
                              (c.EarlyWarningActive && (ClimatePhase)c.NextPhase == ClimatePhase.WinterFreeze) ||
                              Archetype == AIArchetype.Highlander;

            if (winterSoon && deployed &&
                !mgr.IsNearFriendlyHearth(TeamId, myTH.transform.position, 26f) &&
                BaseLayoutPlanner.TryFindBuildSpot(myTH, BuildingType.Hearth, out Vector3 hearthSpot))
            {
                if (mgr.ServerTryConstructBuilding(TeamId, BuildingType.Hearth, hearthSpot))
                {
                    _nextBuildAllowedTime = Time.time + 5.0f;
                    return;
                }
            }

            int warCamps = 0, towers = 0;
            for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
            {
                var b = NetworkBuilding.AllBuildings[i];
                if (b == null || b.OwnerTeamId.Value != TeamId) continue;
                if (b.BType == BuildingType.WarCamp) warCamps++;
                else if (b.BType == BuildingType.Watchtower) towers++;
            }

            int desiredCamps = ps.SupplyCap >= 18 && ps.Timber > 85f ? 2 : 1;
            if (warCamps < desiredCamps && deployed &&
                BaseLayoutPlanner.TryFindBuildSpot(myTH, BuildingType.WarCamp, out Vector3 campSpot))
            {
                if (mgr.ServerTryConstructBuilding(TeamId, BuildingType.WarCamp, campSpot))
                {
                    _nextBuildAllowedTime = Time.time + 5.5f;
                    return;
                }
            }

            // Watchtower tradeoffs: expensive in Gold (55G), capped at 3, static around Town Hall, 10s warmup.
            // 1) Demolish abandoned towers left >55m behind after migrating to recover 50% resources & cap slot.
            if (deployed)
            {
                for (int i = NetworkBuilding.AllBuildings.Count - 1; i >= 0; i--)
                {
                    var b = NetworkBuilding.AllBuildings[i];
                    if (b == null || !b.IsSpawned || b.OwnerTeamId.Value != TeamId || b.BType != BuildingType.Watchtower) continue;
                    Vector2 d = new Vector2(b.transform.position.x - myTH.transform.position.x, b.transform.position.z - myTH.transform.position.z);
                    if (d.sqrMagnitude > 55f * 55f)
                    {
                        mgr.ServerTryDemolishBuilding(TeamId, b);
                        towers = Mathf.Max(0, towers - 1);
                    }
                }
            }

            // 2) Only invest 55 Gold in a defensive tower when we already have an army and surplus Gold
            //    so we never starve Rangers/Raiders or line upgrades!
            int maxTowers = Archetype == AIArchetype.Highlander ? Mathf.Min(3, mgr.Config.MaxWatchtowers)
                          : Archetype == AIArchetype.Warlord ? Mathf.Min(2, mgr.Config.MaxWatchtowers)
                          : Archetype == AIArchetype.NomadKing ? 1
                          : 0; // Outrider prefers mobile Raiders over static towers
            float goldReserve = Archetype == AIArchetype.Highlander ? 90f : 135f;
            int myCombatUnits = 0;
            for (int u = 0; u < NetworkUnit.AllUnits.Count; u++)
            {
                var unit = NetworkUnit.AllUnits[u];
                if (unit != null && unit.IsSpawned && unit.OwnerTeamId.Value == TeamId && !unit.IsScout.Value)
                    myCombatUnits++;
            }

            if (maxTowers > 0 && towers < maxTowers && deployed &&
                myCombatUnits >= 4 && ps.Timber >= 90f && ps.GoldCoal >= goldReserve &&
                BaseLayoutPlanner.TryFindBuildSpot(myTH, BuildingType.Watchtower, out Vector3 towerSpot) &&
                mgr.ValidateWatchtowerPlacement(TeamId, towerSpot, out _))
            {
                if (mgr.ServerTryConstructBuilding(TeamId, BuildingType.Watchtower, towerSpot))
                    _nextBuildAllowedTime = Time.time + 6.0f;
            }
        }

        private void EvaluateUpgradesAndUnits(RTSMatchManager mgr, NetworkBuilding myTH)
        {
            if (myTH.CurrentTHState != TownHallState.Deployed) return;

            LineUpgradeFlags prio = Archetype == AIArchetype.Warlord ? LineUpgradeFlags.ShieldwallBrace
                                  : Archetype == AIArchetype.Outrider ? LineUpgradeFlags.TorchRaid
                                  : Archetype == AIArchetype.Highlander ? LineUpgradeFlags.HighGroundVolley
                                  : LineUpgradeFlags.ShieldwallBrace;
            mgr.ServerTryUnlockUpgrade(TeamId, prio);

            int v = 0, r = 0, rd = 0;
            for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
            {
                var u = NetworkUnit.AllUnits[i];
                if (u == null || !u.IsSpawned || u.OwnerTeamId.Value != TeamId || u.IsScout.Value) continue;
                if (u.Role == UnitType.Vanguard) v++;
                else if (u.Role == UnitType.Ranger) r++;
                else rd++;
            }

            float wV = Archetype == AIArchetype.Warlord ? 0.46f : Archetype == AIArchetype.Outrider ? 0.28f : 0.36f;
            float wR = Archetype == AIArchetype.Highlander ? 0.48f : Archetype == AIArchetype.Warlord ? 0.38f : 0.30f;
            float wRd = 1.0f - (wV + wR);

            int leader = mgr.EvaluateLeaderId();
            if (TeamRelations.AreEnemies(TeamId, leader))
            {
                int lv = 0, lr = 0, lrd = 0;
                for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
                {
                    var u = NetworkUnit.AllUnits[i];
                    if (u == null || !u.IsSpawned || u.OwnerTeamId.Value != leader || u.IsScout.Value) continue;
                    if (u.Role == UnitType.Vanguard) lv++;
                    else if (u.Role == UnitType.Ranger) lr++;
                    else lrd++;
                }
                int lt = Mathf.Max(1, lv + lr + lrd);
                wR += 0.25f * lv / lt;
                wRd += 0.25f * lr / lt;
                wV += 0.25f * lrd / lt;
            }

            float sum = wV + wR + wRd;
            wV /= sum; wR /= sum; wRd /= sum;

            int tot = Mathf.Max(1, v + r + rd);
            float dV = wV - (float)v / tot;
            float dR = wR - (float)r / tot;
            float dRd = wRd - (float)rd / tot;

            UnitType pick = UnitType.Vanguard;
            if (dR >= dV && dR >= dRd) pick = UnitType.Ranger;
            else if (dRd >= dV && dRd >= dR) pick = UnitType.Raider;

            if (!mgr.ServerTryQueueUnit(TeamId, pick) && v < 2)
                mgr.ServerTryQueueUnit(TeamId, UnitType.Vanguard);
        }

        private void EvaluateInfantryLineTactics(RTSMatchManager mgr, NetworkBuilding myTH)
        {
            List<NetworkUnit> myArmy = new List<NetworkUnit>();
            for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
            {
                var u = NetworkUnit.AllUnits[i];
                if (u != null && u.IsSpawned && u.OwnerTeamId.Value == TeamId && !u.IsScout.Value && !u.IsFloodMired.Value)
                    myArmy.Add(u);
            }
            if (myArmy.Count == 0) return;

            NetClimateState c = mgr.ClimateNet.Value;
            bool isFinalGreatFloodWarning = c.EarlyWarningActive && (ClimatePhase)c.NextPhase == ClimatePhase.Flood && c.PermanentWaterTier >= 2;
            float armyEvacLead = isFinalGreatFloodWarning ? 60f : 32f;
            bool floodImminent = ((ClimatePhase)c.CurrentPhase == ClimatePhase.Flood) ||
                                 (c.EarlyWarningActive && (ClimatePhase)c.NextPhase == ClimatePhase.Flood && c.PhaseTimeRemaining < armyEvacLead);
            float upcomingWaterY = EvaluateUpcomingFloodWaterY(c);

            // Check if ANY part of the army is standing on ground that is about to drown (including High Plateaus on the Final Wave!)
            bool anySoldierInFloodZone = false;
            Vector3 lowestSoldierPos = myArmy[0].transform.position;
            for (int i = 0; i < myArmy.Count; i++)
            {
                if (myArmy[i].transform.position.y < upcomingWaterY + 0.55f)
                {
                    anySoldierInFloodZone = true;
                    if (myArmy[i].transform.position.y < lowestSoldierPos.y)
                        lowestSoldierPos = myArmy[i].transform.position;
                }
            }

            // Evacuate army BEFORE the Flood drowns them (escorting the Caravan to High Plateau or Central Crown!)
            if (floodImminent && anySoldierInFloodZone)
            {
                mgr.ServerSetPlayerIntent(TeamId, AIActionIntent.EvacuatingFlood);
                Vector3 highGround = myTH.CurrentTHState != TownHallState.Deployed && myTH.SyncedDestination.Value.y >= upcomingWaterY + 0.55f
                    ? myTH.SyncedDestination.Value
                    : IslandTerrainRuntime.Instance.FindSafeEvacuationSpot(lowestSoldierPos, upcomingWaterY, TeamId);
                SetObjective(mgr, AIActionIntent.EvacuatingFlood, highGround, null);
                IssueOrder(myArmy, highGround, myTH, isNodeCapture: false, force: false);
                return;
            }

            // --- Home defence: respond to real enemy squads attacking our camp
            int threats = 0;
            Vector3 threatSum = Vector3.zero;
            for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
            {
                var enemy = NetworkUnit.AllUnits[i];
                if (enemy == null || !enemy.IsSpawned || !TeamRelations.AreEnemies(TeamId, enemy.OwnerTeamId.Value) || enemy.IsScout.Value) continue;
                float dSq = (enemy.transform.position - myTH.transform.position).sqrMagnitude;
                if (dSq <= 32f * 32f)
                {
                    threats += dSq <= 16f * 16f ? 2 : 1;
                    threatSum += enemy.transform.position;
                }
            }
            if (threats >= 2)
            {
                Vector3 threatPos = threatSum / Mathf.Max(1, threats);
                SetObjective(mgr, AIActionIntent.DefendingHome, threatPos, null);
                IssueOrder(myArmy, threatPos, myTH, isNodeCapture: false, force: false);
                return;
            }

            // --- Detach 1-2 units to immediately grab any UNCONTESTED resource node right beside our camp!
            // Never walk the whole army past free uncontested home resources leaving them grey!
            List<NetworkResourceNode> freeHomeNodes = FindUncontestedLocalNodes(myTH.transform.position, 92f);
            if (freeHomeNodes.Count > 0 && (!floodImminent || freeHomeNodes[0].transform.position.y >= upcomingWaterY + 0.55f))
            {
                NetworkResourceNode freeNode = freeHomeNodes[0];

                // If army is still small (< 5), send the whole squad directly onto the free local node!
                if (myArmy.Count < 5)
                {
                    SetObjective(mgr, AIActionIntent.ExpandingNodes, freeNode.transform.position, freeNode);
                    if (myTH.CurrentTHState == TownHallState.Deployed)
                        mgr.ServerSetPlayerIntent(TeamId, AIActionIntent.ExpandingNodes);
                    IssueOrder(myArmy, freeNode.transform.position, myTH, isNodeCapture: true, force: false);
                    return;
                }

                // Otherwise peel off the nearest 1-2 units (prefer Vanguard/Raider) to capture the free home node
                // while the main army pursues its primary objective!
                int detachCount = Mathf.Min(2, myArmy.Count - 3);
                if (detachCount > 0)
                {
                    myArmy.Sort((a, b) =>
                    {
                        float da = (a.transform.position - freeNode.transform.position).sqrMagnitude - (a.Role == UnitType.Vanguard ? 120f : 0f);
                        float db = (b.transform.position - freeNode.transform.position).sqrMagnitude - (b.Role == UnitType.Vanguard ? 120f : 0f);
                        return da.CompareTo(db);
                    });

                    List<NetworkUnit> capperGroup = new List<NetworkUnit>(detachCount);
                    for (int d = 0; d < detachCount; d++)
                        capperGroup.Add(myArmy[d]);

                    InfantryFormationHelper.AssignNodeCaptureTargets(capperGroup, freeNode.transform.position, myTH.transform.position);
                    myArmy.RemoveRange(0, detachCount);
                }
            }

            // --- Small remaining army: expand within reach or regroup
            if (myArmy.Count < 3)
            {
                NetworkResourceNode near = null;
                float nearD = 95f * 95f;
                for (int i = 0; i < NetworkResourceNode.AllNodes.Count; i++)
                {
                    var n = NetworkResourceNode.AllNodes[i];
                    if (n == null || !n.IsSpawned || TeamRelations.AreAllies(TeamId, n.OwnerPlayerId.Value) || n.IsSubmerged()) continue;
                    if (!IsReachableOnNavMesh(myArmy[0].transform.position, n.transform.position)) continue;
                    float dSq = (n.transform.position - myTH.transform.position).sqrMagnitude;
                    if (dSq < nearD) { nearD = dSq; near = n; }
                }
                if (near != null)
                {
                    SetObjective(mgr, AIActionIntent.ExpandingNodes, near.transform.position, near);
                    IssueOrder(myArmy, near.transform.position, myTH, isNodeCapture: true, force: false);
                }
                else
                {
                    Vector3 rally = myTH.transform.position + Vector3.forward * 6f;
                    SetObjective(mgr, AIActionIntent.RegroupingLine, rally, null);
                    IssueOrder(myArmy, rally, myTH, isNodeCapture: false, force: false);
                }
                return;
            }

            // --- Pick the best candidate objective ---
            int leaderId = mgr.EvaluateLeaderId();
            Vector3 armyCenter = Vector3.zero;
            for (int i = 0; i < myArmy.Count; i++) armyCenter += myArmy[i].transform.position;
            armyCenter /= myArmy.Count;

            Vector3 bestTarget = IslandTerrainRuntime.Instance.GetZoneWorldCenter(MatchSimulator.CentralCrownZoneId);
            float bestScore = float.MinValue;
            AIActionIntent chosenIntent = AIActionIntent.ExpandingNodes;
            Object chosenRef = null;

            NetworkSubEventActor actor = NetworkSubEventActor.ActiveInstance;
            if ((SubEventType)c.ActiveSubEvent != SubEventType.None && !c.SubEventIsWarning && actor != null && actor.IsSpawned &&
                !IslandTerrainRuntime.Instance.IsPositionSubmerged(actor.transform.position) &&
                IsReachableOnNavMesh(armyCenter, actor.transform.position))
            {
                float subScore = ScoreSubEvent(myTH, armyCenter, actor.transform.position);
                if (subScore > bestScore)
                {
                    bestScore = subScore;
                    bestTarget = actor.transform.position;
                    chosenIntent = AIActionIntent.ChasingSubEvent;
                    chosenRef = actor;
                }
            }

            for (int i = 0; i < NetworkResourceNode.AllNodes.Count; i++)
            {
                var n = NetworkResourceNode.AllNodes[i];
                if (!TryScoreNode(mgr, n, myTH, armyCenter, leaderId, floodImminent, out float sc, out AIActionIntent ni)) continue;
                if (sc > bestScore)
                {
                    bestScore = sc;
                    bestTarget = n.transform.position;
                    chosenIntent = ni;
                    chosenRef = n;
                }
            }

            for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
            {
                var b = NetworkBuilding.AllBuildings[i];
                if (!TryScoreRaid(b, myTH, armyCenter, leaderId, myArmy.Count, out float rs, out AIActionIntent ri)) continue;
                if (rs > bestScore)
                {
                    bestScore = rs;
                    bestTarget = b.transform.position;
                    chosenIntent = ri;
                    chosenRef = b;
                }
            }

            // --- Commitment: keep current objective unless finished, unreachable, or clearly outscored
            if (_hasObjective && _objectiveIntent != AIActionIntent.DefendingHome && _objectiveIntent != AIActionIntent.RegroupingLine &&
                _objectiveIntent != AIActionIntent.EvacuatingFlood)
            {
                if (TryRescoreCurrent(mgr, myTH, armyCenter, leaderId, floodImminent, myArmy.Count, out float currentScore, out Vector3 curPos))
                {
                    _objectivePos = curPos;
                    float distToObj = Vector3.Distance(armyCenter, curPos);
                    if (distToObj < 16f) currentScore += 36f;

                    NetworkResourceNode curNode = _objectiveRef as NetworkResourceNode;
                    if (curNode != null && curNode.CapturingPlayerId.Value == TeamId && curNode.CaptureProgress.Value > 1f)
                        currentScore += 65f;

                    bool young = Time.time - _objectiveSince < MinCommitSeconds;
                    bool clearlyBetter = bestScore > currentScore + SwitchMargin + (young ? 20f : 0f);
                    if (!clearlyBetter || _objectiveRef == chosenRef)
                    {
                        if (myTH.CurrentTHState == TownHallState.Deployed)
                            mgr.ServerSetPlayerIntent(TeamId, _objectiveIntent);
                        IssueOrder(myArmy, curPos, myTH, isNodeCapture: curNode != null, force: false);
                        return;
                    }
                }
            }

            SetObjective(mgr, chosenIntent, bestTarget, chosenRef);
            if (myTH.CurrentTHState == TownHallState.Deployed)
                mgr.ServerSetPlayerIntent(TeamId, chosenIntent);
            IssueOrder(myArmy, bestTarget, myTH, isNodeCapture: chosenRef is NetworkResourceNode, force: true);
        }

        // =====================================================================
        // OBJECTIVE HELPERS
        // =====================================================================

        private static bool IsReachableOnNavMesh(Vector3 from, Vector3 to)
        {
            int walkableMask = 1 << 0;
            if (!NavMesh.SamplePosition(from, out NavMeshHit hitA, 22f, walkableMask)) return true;
            if (!NavMesh.SamplePosition(to, out NavMeshHit hitB, 22f, walkableMask)) return false;

            NavMeshPath path = new NavMeshPath();
            return NavMesh.CalculatePath(hitA.position, hitB.position, walkableMask, path) &&
                   path.status == NavMeshPathStatus.PathComplete;
        }

        private float ScoreSubEvent(NetworkBuilding myTH, Vector3 armyCenter, Vector3 pos)
        {
            float subScore = (Archetype == AIArchetype.Outrider || Archetype == AIArchetype.NomadKing) ? 108f : 82f;
            float dist = (Vector3.Distance(myTH.transform.position, pos) + Vector3.Distance(armyCenter, pos)) * 0.5f;
            return subScore - dist * 0.22f;
        }

        private bool TryScoreNode(RTSMatchManager mgr, NetworkResourceNode n, NetworkBuilding myTH, Vector3 armyCenter,
                                  int leaderId, bool floodImminent, out float s, out AIActionIntent nodeIntent)
        {
            s = 0f;
            nodeIntent = AIActionIntent.ExpandingNodes;
            if (n == null || !n.IsSpawned || n.IsSubmerged() || TeamRelations.AreAllies(TeamId, n.OwnerPlayerId.Value)) return false;
            float dangerWaterY = EvaluateUpcomingFloodWaterY(mgr.ClimateNet.Value) + 0.5f;
            if (floodImminent && n.transform.position.y < dangerWaterY) return false;
            if (!IsReachableOnNavMesh(armyCenter, n.transform.position)) return false;

            s = n.IsShoreBoomNode.Value ? 74f : (n.IsSpecialContestNode.Value ? 68f : 52f);

            float distHome = Vector3.Distance(myTH.transform.position, n.transform.position);
            float distArmy = Vector3.Distance(armyCenter, n.transform.position);
            bool uncontested = !n.IsContestedByEnemyOf(TeamId, 22f);

            // Huge priority for uncontested resources right beside our camp or army!
            if (uncontested)
            {
                if (distHome < 95f) s += 68f;
                else if (distArmy < 55f) s += 44f;
                else s += 22f;
            }

            if (mgr.CurrentPhase == ClimatePhase.Drought && n.IsSpecialContestNode.Value && n.Type == ResourceType.Food)
            {
                s += 42f;
                nodeIntent = AIActionIntent.ContestingOasis;
            }
            else if (mgr.CurrentPhase == ClimatePhase.WinterFreeze && n.IsSpecialContestNode.Value && n.Type == ResourceType.GoldCoal)
            {
                s += 42f;
                nodeIntent = AIActionIntent.ContestingWinterCoal;
            }
            else if (mgr.CurrentPhase == ClimatePhase.Flood)
            {
                nodeIntent = AIActionIntent.HoldingBridgeChoke;
            }
            else if (mgr.CurrentPhase == ClimatePhase.FloodRetreat2x && n.transform.position.y < IslandTerrainRuntime.HighPlateauY - 1.0f)
            {
                s += 46f;
                nodeIntent = AIActionIntent.FertileValleyRush;
            }

            if (n.OwnerPlayerId.Value == leaderId && TeamRelations.AreEnemies(TeamId, leaderId))
            {
                s += 36f;
                nodeIntent = AIActionIntent.PressuringLeader;
            }

            s -= (distHome * 0.16f + distArmy * 0.14f);
            return true;
        }

        private bool TryScoreRaid(NetworkBuilding b, NetworkBuilding myTH, Vector3 armyCenter, int leaderId, int armyCount,
                                  out float raidScore, out AIActionIntent intent)
        {
            raidScore = 0f;
            intent = AIActionIntent.PressuringLeader;
            if (b == null || !b.IsSpawned || !TeamRelations.AreEnemies(TeamId, b.OwnerTeamId.Value) || b.BType != BuildingType.TownHall) return false;
            if (!(b.CurrentTHState != TownHallState.Deployed || (b.OwnerTeamId.Value == leaderId && armyCount >= 8))) return false;
            if (!IsReachableOnNavMesh(armyCenter, b.transform.position)) return false;

            raidScore = b.CurrentTHState != TownHallState.Deployed ? 104f : 76f;
            raidScore -= (Vector3.Distance(myTH.transform.position, b.transform.position) * 0.12f +
                          Vector3.Distance(armyCenter, b.transform.position) * 0.12f);
            intent = b.CurrentTHState != TownHallState.Deployed ? AIActionIntent.RaidingEnemyCamp : AIActionIntent.PressuringLeader;
            return true;
        }

        private bool TryRescoreCurrent(RTSMatchManager mgr, NetworkBuilding myTH, Vector3 armyCenter, int leaderId,
                                       bool floodImminent, int armyCount, out float score, out Vector3 pos)
        {
            score = 0f;
            pos = _objectivePos;
            if (_objectiveRef == null) return false;

            NetworkResourceNode node = _objectiveRef as NetworkResourceNode;
            if (node != null)
            {
                pos = node.transform.position;
                return TryScoreNode(mgr, node, myTH, armyCenter, leaderId, floodImminent, out score, out _);
            }

            NetworkBuilding hall = _objectiveRef as NetworkBuilding;
            if (hall != null)
            {
                pos = hall.transform.position;
                if (hall.IsSpawned && TeamRelations.AreEnemies(TeamId, hall.OwnerTeamId.Value) && IsReachableOnNavMesh(armyCenter, pos))
                {
                    TryScoreRaid(hall, myTH, armyCenter, leaderId, Mathf.Max(armyCount, 8), out score, out _);
                    return true;
                }
                return false;
            }

            NetworkSubEventActor actor = _objectiveRef as NetworkSubEventActor;
            if (actor != null && actor.IsSpawned && !IslandTerrainRuntime.Instance.IsPositionSubmerged(actor.transform.position) &&
                IsReachableOnNavMesh(armyCenter, actor.transform.position))
            {
                pos = actor.transform.position;
                score = ScoreSubEvent(myTH, armyCenter, pos);
                return true;
            }
            return false;
        }

        private void SetObjective(RTSMatchManager mgr, AIActionIntent intent, Vector3 pos, Object reference)
        {
            bool changed = !_hasObjective || _objectiveIntent != intent || _objectiveRef != reference ||
                           (reference == null && (pos - _objectivePos).sqrMagnitude > 15f * 15f);
            _objectivePos = pos;
            if (!changed) return;

            _hasObjective = true;
            _objectiveIntent = intent;
            _objectiveRef = reference;
            _objectiveSince = Time.time;
            mgr.ServerAnnounce(MatchEventKind.ArmyObjective, TeamId, (int)intent, pos);
        }

        private void IssueOrder(List<NetworkUnit> army, Vector3 target, NetworkBuilding myTH, bool isNodeCapture, bool force)
        {
            bool moved = (target - _lastOrderPos).sqrMagnitude > 5f * 5f;
            bool stale = Time.time - _lastOrderTime > 7.5f;
            if (!force && !moved && !stale) return;
            _lastOrderPos = target;
            _lastOrderTime = Time.time;

            if (isNodeCapture)
                InfantryFormationHelper.AssignNodeCaptureTargets(army, target, myTH.transform.position);
            else
                InfantryFormationHelper.AssignFormationTargets(army, target, myTH.transform.position);
        }
    }
}
