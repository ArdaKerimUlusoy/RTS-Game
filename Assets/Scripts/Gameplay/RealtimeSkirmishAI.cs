using System.Collections.Generic;
using UnityEngine;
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
        private Object _objectiveRef;          // NetworkResourceNode / NetworkBuilding / null (sub-event)
        private float _objectiveSince;
        private float _lastOrderTime = -99f;
        private Vector3 _lastOrderPos;
        private const float SwitchMargin = 35f;   // a new target must be clearly better to abandon the current one
        private const float MinCommitSeconds = 14f;

        public RealtimeSkirmishAI(int teamId, AIArchetype archetype, int seed)
        {
            TeamId = teamId;
            Archetype = archetype;
            _rng = new System.Random(seed);
            _thinkTimer = 0.5f + (float)_rng.NextDouble() * 0.6f;
        }

        public void TickServer(RTSMatchManager mgr, float dt)
        {
            if (IslandTerrainRuntime.Instance == null) return;

            UpdateDedicatedScoutRider(mgr, dt);

            if (mgr.CurrentPhase == ClimatePhase.ScoutSetup)
            {
                mgr.ServerSetPlayerIntent(TeamId, AIActionIntent.ScoutingIsland);
                if (!_settledInScoutPhase && mgr.ClimateNet.Value.PhaseTimeRemaining <= mgr.Config.ScoutDuration - 10.0f)
                {
                    _settledInScoutPhase = true;
                    int zoneId = PickInitialScoutZone();
                    Vector3 settlePos = IslandTerrainRuntime.Instance.GetZoneWorldCenter(zoneId);
                    if (zoneId != TeamId)
                        mgr.ServerRelocateNomadCamp(TeamId, settlePos);
                }
                return;
            }

            _thinkTimer -= dt;
            if (_thinkTimer > 0f) return;
            _thinkTimer = 1.6f + (float)_rng.NextDouble() * 0.5f;

            NetworkBuilding myTH = FindMyTownHall();
            if (myTH == null) return;

            if (EvaluateNomadFloodEvacuation(mgr, myTH))
            {
                mgr.ServerSetPlayerIntent(TeamId, AIActionIntent.EvacuatingFlood);
            }

            EvaluateEconomyAndBuildings(mgr, myTH);
            EvaluateUpgradesAndUnits(mgr, myTH);
            EvaluateInfantryLineTactics(mgr, myTH);
        }

        private void UpdateDedicatedScoutRider(RTSMatchManager mgr, float dt)
        {
            _scoutOrderTimer -= dt;
            if (_scoutOrderTimer > 0f && _dispatchedInitialScout) return;
            _scoutOrderTimer = 5.5f;
            _dispatchedInitialScout = true;

            NetworkUnit myScout = null;
            for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
            {
                var u = NetworkUnit.AllUnits[i];
                if (u != null && u.IsSpawned && u.OwnerTeamId.Value == TeamId && u.IsScout.Value)
                {
                    myScout = u;
                    break;
                }
            }
            if (myScout == null) return;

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

        private bool EvaluateNomadFloodEvacuation(RTSMatchManager mgr, NetworkBuilding myTH)
        {
            NetClimateState c = mgr.ClimateNet.Value;
            bool floodWarning = c.EarlyWarningActive && (ClimatePhase)c.NextPhase == ClimatePhase.Flood;
            bool floodActive = (ClimatePhase)c.CurrentPhase == ClimatePhase.Flood;

            if (floodWarning)
                mgr.ServerSalvageLowlandOutposts(TeamId);

            float upcomingWaterY = IslandTerrainRuntime.ComputeTargetWaterHeight(
                floodWarning ? ClimatePhase.Flood : (ClimatePhase)c.CurrentPhase,
                c.PermanentWaterTier);

            if (myTH.CurrentTHState != TownHallState.Deployed)
                return true;

            if (((floodWarning || floodActive) && myTH.transform.position.y < upcomingWaterY + 0.5f) ||
                IslandTerrainRuntime.Instance.IsPositionSubmerged(myTH.transform.position))
            {
                Vector3 safeHighground = IslandTerrainRuntime.Instance.FindNearestDryHighground(myTH.transform.position);
                mgr.ServerRelocateNomadCamp(TeamId, safeHighground);
                return true;
            }
            return false;
        }

        private void EvaluateEconomyAndBuildings(RTSMatchManager mgr, NetworkBuilding myTH)
        {
            NetPlayerEconomyState ps = mgr.PlayersNet[TeamId];
            NetClimateState c = mgr.ClimateNet.Value;

            bool deployed = myTH.CurrentTHState == TownHallState.Deployed;
            if (deployed && ps.SupplyCap < mgr.Config.MaxSupplyCap && ps.CurrentSupply + 2.2f >= ps.SupplyCap &&
                BaseLayoutPlanner.TryFindBuildSpot(myTH, BuildingType.NomadYurt, out Vector3 yurtSpot))
            {
                mgr.ServerTryConstructBuilding(TeamId, BuildingType.NomadYurt, yurtSpot);
            }

            bool floodSoon = c.EarlyWarningActive && (ClimatePhase)c.NextPhase == ClimatePhase.Flood;
            for (int i = 0; i < NetworkResourceNode.AllNodes.Count; i++)
            {
                var n = NetworkResourceNode.AllNodes[i];
                if (n == null || !n.IsSpawned || n.OwnerPlayerId.Value != TeamId || n.HasOutpost.Value || n.IsSubmerged())
                    continue;
                if (floodSoon && n.transform.position.y < IslandTerrainRuntime.HighPlateauY - 1.0f)
                    continue;

                mgr.ServerTryConstructBuilding(TeamId, BuildingType.ResourceOutpost, n.transform.position);
            }

            bool winterSoon = mgr.CurrentPhase == ClimatePhase.WinterFreeze ||
                              (c.EarlyWarningActive && (ClimatePhase)c.NextPhase == ClimatePhase.WinterFreeze) ||
                              Archetype == AIArchetype.Highlander;

            if (winterSoon && deployed &&
                !mgr.IsNearFriendlyHearth(TeamId, myTH.transform.position, 26f) &&
                BaseLayoutPlanner.TryFindBuildSpot(myTH, BuildingType.Hearth, out Vector3 hearthSpot))
            {
                mgr.ServerTryConstructBuilding(TeamId, BuildingType.Hearth, hearthSpot);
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
                mgr.ServerTryConstructBuilding(TeamId, BuildingType.WarCamp, campSpot);

            // Previously unlimited and always at TH+(9,0,9): towers piled on top of each other
            int maxTowers = Archetype == AIArchetype.Highlander ? 3 : 2;
            if ((Archetype == AIArchetype.Highlander || Archetype == AIArchetype.Warlord) && ps.Timber > 100f &&
                towers < maxTowers && deployed &&
                BaseLayoutPlanner.TryFindBuildSpot(myTH, BuildingType.Watchtower, out Vector3 towerSpot))
                mgr.ServerTryConstructBuilding(TeamId, BuildingType.Watchtower, towerSpot);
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
            if (leader != TeamId)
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
            bool floodImminent = c.EarlyWarningActive && (ClimatePhase)c.NextPhase == ClimatePhase.Flood && c.PhaseTimeRemaining < 26f;

            // Evacuate army from Lowlands/Shallow Fords BEFORE the Flood drowns them!
            if (floodImminent && myArmy[0].transform.position.y < IslandTerrainRuntime.HighPlateauY - 1.0f)
            {
                mgr.ServerSetPlayerIntent(TeamId, AIActionIntent.EvacuatingFlood);
                Vector3 highGround = IslandTerrainRuntime.Instance.FindNearestDryHighground(myArmy[0].transform.position);
                SetObjective(mgr, AIActionIntent.EvacuatingFlood, highGround, null);
                IssueOrder(myArmy, highGround, myTH, force: false);
                return;
            }

            // --- Home defence: only real threats. A single passing enemy Scout used to recall the WHOLE army.
            int threats = 0;
            Vector3 threatSum = Vector3.zero;
            for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
            {
                var enemy = NetworkUnit.AllUnits[i];
                if (enemy == null || !enemy.IsSpawned || enemy.OwnerTeamId.Value == TeamId || enemy.IsScout.Value) continue;
                float dSq = (enemy.transform.position - myTH.transform.position).sqrMagnitude;
                if (dSq <= 32f * 32f)
                {
                    threats += dSq <= 16f * 16f ? 2 : 1; // units right on the camp count double
                    threatSum += enemy.transform.position;
                }
            }
            if (threats >= 2)
            {
                Vector3 threatPos = threatSum / Mathf.Max(1, threats);
                SetObjective(mgr, AIActionIntent.DefendingHome, threatPos, null);
                IssueOrder(myArmy, threatPos, myTH, force: false);
                return;
            }

            // --- Small army: expand around home only, regroup otherwise
            if (myArmy.Count < 4)
            {
                NetworkResourceNode near = null;
                float nearD = 55f * 55f;
                for (int i = 0; i < NetworkResourceNode.AllNodes.Count; i++)
                {
                    var n = NetworkResourceNode.AllNodes[i];
                    if (n == null || !n.IsSpawned || n.OwnerPlayerId.Value == TeamId || n.IsSubmerged()) continue;
                    float dSq = (n.transform.position - myTH.transform.position).sqrMagnitude;
                    if (dSq < nearD) { nearD = dSq; near = n; }
                }
                if (near != null)
                {
                    SetObjective(mgr, AIActionIntent.ExpandingNodes, near.transform.position, near);
                    IssueOrder(myArmy, near.transform.position, myTH, force: false);
                }
                else
                {
                    Vector3 rally = myTH.transform.position + Vector3.forward * 6f;
                    SetObjective(mgr, AIActionIntent.RegroupingLine, rally, null);
                    IssueOrder(myArmy, rally, myTH, force: false);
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

            // Sub-events only once the herd / cache is actually on the map (not during the 26s "incoming" warning,
            // which made armies abandon a half-finished march toward a spot where nothing existed yet)
            NetworkSubEventActor actor = NetworkSubEventActor.ActiveInstance;
            if ((SubEventType)c.ActiveSubEvent != SubEventType.None && !c.SubEventIsWarning && actor != null && actor.IsSpawned &&
                !IslandTerrainRuntime.Instance.IsPositionSubmerged(actor.transform.position))
            {
                float subScore = ScoreSubEvent(myTH, actor.transform.position);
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
                if (!TryScoreNode(mgr, n, myTH, leaderId, floodImminent, out float sc, out AIActionIntent ni)) continue;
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
                if (!TryScoreRaid(b, myTH, leaderId, myArmy.Count, out float rs, out AIActionIntent ri)) continue;
                if (rs > bestScore)
                {
                    bestScore = rs;
                    bestTarget = b.transform.position;
                    chosenIntent = ri;
                    chosenRef = b;
                }
            }

            // --- Commitment: keep the current objective unless it's gone or something is CLEARLY better
            if (_hasObjective && _objectiveIntent != AIActionIntent.DefendingHome && _objectiveIntent != AIActionIntent.RegroupingLine &&
                _objectiveIntent != AIActionIntent.EvacuatingFlood)
            {
                if (TryRescoreCurrent(mgr, myTH, leaderId, floodImminent, myArmy.Count, out float currentScore, out Vector3 curPos))
                {
                    _objectivePos = curPos;
                    // Already there / already capturing: finish the job
                    float distToObj = Vector3.Distance(armyCenter, curPos);
                    if (distToObj < 20f) currentScore += 40f;
                    NetworkResourceNode curNode = _objectiveRef as NetworkResourceNode;
                    if (curNode != null && curNode.CapturingPlayerId.Value == TeamId && curNode.CaptureProgress.Value > 1f)
                        currentScore += 60f;

                    bool young = Time.time - _objectiveSince < MinCommitSeconds;
                    bool clearlyBetter = bestScore > currentScore + SwitchMargin + (young ? 25f : 0f);
                    if (!clearlyBetter || _objectiveRef == chosenRef)
                    {
                        if (myTH.CurrentTHState == TownHallState.Deployed)
                            mgr.ServerSetPlayerIntent(TeamId, _objectiveIntent);
                        IssueOrder(myArmy, curPos, myTH, force: false);
                        return;
                    }
                }
            }

            SetObjective(mgr, chosenIntent, bestTarget, chosenRef);
            if (myTH.CurrentTHState == TownHallState.Deployed)
                mgr.ServerSetPlayerIntent(TeamId, chosenIntent);
            IssueOrder(myArmy, bestTarget, myTH, force: true);
        }

        // =====================================================================
        // OBJECTIVE HELPERS
        // =====================================================================

        private float ScoreSubEvent(NetworkBuilding myTH, Vector3 pos)
        {
            float subScore = (Archetype == AIArchetype.Outrider || Archetype == AIArchetype.NomadKing) ? 115f : 86f;
            return subScore - Vector3.Distance(myTH.transform.position, pos) * 0.14f;
        }

        private bool TryScoreNode(RTSMatchManager mgr, NetworkResourceNode n, NetworkBuilding myTH, int leaderId, bool floodImminent,
                                  out float s, out AIActionIntent nodeIntent)
        {
            s = 0f;
            nodeIntent = AIActionIntent.ExpandingNodes;
            if (n == null || !n.IsSpawned || n.IsSubmerged() || n.OwnerPlayerId.Value == TeamId) return false;
            if (floodImminent && n.transform.position.y < IslandTerrainRuntime.HighPlateauY - 1.0f) return false;

            s = n.IsShoreBoomNode.Value ? 74f : (n.IsSpecialContestNode.Value ? 68f : 44f);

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

            if (n.OwnerPlayerId.Value == leaderId && leaderId != TeamId)
            {
                s += 38f;
                nodeIntent = AIActionIntent.PressuringLeader;
            }

            s -= Vector3.Distance(myTH.transform.position, n.transform.position) * 0.16f;
            return true;
        }

        private bool TryScoreRaid(NetworkBuilding b, NetworkBuilding myTH, int leaderId, int armyCount, out float raidScore, out AIActionIntent intent)
        {
            raidScore = 0f;
            intent = AIActionIntent.PressuringLeader;
            if (b == null || !b.IsSpawned || b.OwnerTeamId.Value == TeamId || b.BType != BuildingType.TownHall) return false;
            if (!(b.CurrentTHState != TownHallState.Deployed || (b.OwnerTeamId.Value == leaderId && armyCount >= 8))) return false;

            raidScore = b.CurrentTHState != TownHallState.Deployed ? 108f : 78f;
            raidScore -= Vector3.Distance(myTH.transform.position, b.transform.position) * 0.15f;
            intent = b.CurrentTHState != TownHallState.Deployed ? AIActionIntent.RaidingEnemyCamp : AIActionIntent.PressuringLeader;
            return true;
        }

        private bool TryRescoreCurrent(RTSMatchManager mgr, NetworkBuilding myTH, int leaderId, bool floodImminent, int armyCount,
                                       out float score, out Vector3 pos)
        {
            score = 0f;
            pos = _objectivePos;
            if (_objectiveRef == null) return false;

            NetworkResourceNode node = _objectiveRef as NetworkResourceNode;
            if (node != null)
            {
                pos = node.transform.position;
                return TryScoreNode(mgr, node, myTH, leaderId, floodImminent, out score, out _);
            }

            NetworkBuilding hall = _objectiveRef as NetworkBuilding;
            if (hall != null)
            {
                pos = hall.transform.position;
                // A raid that's already rolling stays valid even if the caravan re-deploys
                if (hall.IsSpawned && hall.OwnerTeamId.Value != TeamId)
                {
                    TryScoreRaid(hall, myTH, leaderId, Mathf.Max(armyCount, 8), out score, out _);
                    return true;
                }
                return false;
            }

            NetworkSubEventActor actor = _objectiveRef as NetworkSubEventActor;
            if (actor != null && actor.IsSpawned && !IslandTerrainRuntime.Instance.IsPositionSubmerged(actor.transform.position))
            {
                pos = actor.transform.position;
                score = ScoreSubEvent(myTH, pos);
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

        /// <summary>Re-forming the line every 1.8s made armies stutter; only re-issue when the target moved or the line drifted.</summary>
        private void IssueOrder(List<NetworkUnit> army, Vector3 target, NetworkBuilding myTH, bool force)
        {
            bool moved = (target - _lastOrderPos).sqrMagnitude > 6f * 6f;
            bool stale = Time.time - _lastOrderTime > 9f;
            if (!force && !moved && !stale) return;
            _lastOrderPos = target;
            _lastOrderTime = Time.time;
            InfantryFormationHelper.AssignFormationTargets(army, target, myTH.transform.position);
        }
    }
}
