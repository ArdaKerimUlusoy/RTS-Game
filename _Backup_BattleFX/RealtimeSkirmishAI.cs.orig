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

            if (ps.SupplyCap < mgr.Config.MaxSupplyCap && ps.CurrentSupply + 2.2f >= ps.SupplyCap)
            {
                Vector2 offset = Random.insideUnitCircle.normalized * 9.0f;
                mgr.ServerTryConstructBuilding(TeamId, BuildingType.NomadYurt, myTH.transform.position + new Vector3(offset.x, 0f, offset.y));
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

            if (winterSoon && myTH.CurrentTHState == TownHallState.Deployed &&
                !mgr.IsNearFriendlyHearth(TeamId, myTH.transform.position, 26f))
            {
                mgr.ServerTryConstructBuilding(TeamId, BuildingType.Hearth, myTH.transform.position + new Vector3(6.5f, 0f, -6.5f));
            }

            int warCamps = 0;
            for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
            {
                var b = NetworkBuilding.AllBuildings[i];
                if (b != null && b.OwnerTeamId.Value == TeamId && b.BType == BuildingType.WarCamp)
                    warCamps++;
            }

            int desiredCamps = ps.SupplyCap >= 18 && ps.Timber > 85f ? 2 : 1;
            if (warCamps < desiredCamps && myTH.CurrentTHState == TownHallState.Deployed)
                mgr.ServerTryConstructBuilding(TeamId, BuildingType.WarCamp, myTH.transform.position + new Vector3(-8.5f, 0f, 5.5f));

            if ((Archetype == AIArchetype.Highlander || Archetype == AIArchetype.Warlord) && ps.Timber > 100f)
                mgr.ServerTryConstructBuilding(TeamId, BuildingType.Watchtower, myTH.transform.position + new Vector3(9f, 0f, 9f));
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
                InfantryFormationHelper.AssignFormationTargets(myArmy, highGround, myTH.transform.position);
                return;
            }

            for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
            {
                var enemy = NetworkUnit.AllUnits[i];
                if (enemy != null && enemy.IsSpawned && enemy.OwnerTeamId.Value != TeamId)
                {
                    if ((enemy.transform.position - myTH.transform.position).sqrMagnitude <= 34f * 34f)
                    {
                        mgr.ServerSetPlayerIntent(TeamId, AIActionIntent.DefendingHome);
                        InfantryFormationHelper.AssignFormationTargets(myArmy, enemy.transform.position, myTH.transform.position);
                        return;
                    }
                }
            }

            if (myArmy.Count < 4)
            {
                for (int i = 0; i < NetworkResourceNode.AllNodes.Count; i++)
                {
                    var n = NetworkResourceNode.AllNodes[i];
                    if (n != null && n.OwnerPlayerId.Value != TeamId && !n.IsSubmerged() &&
                        (n.transform.position - myTH.transform.position).sqrMagnitude <= 55f * 55f)
                    {
                        mgr.ServerSetPlayerIntent(TeamId, AIActionIntent.ExpandingNodes);
                        InfantryFormationHelper.AssignFormationTargets(myArmy, n.transform.position, myTH.transform.position);
                        return;
                    }
                }
                mgr.ServerSetPlayerIntent(TeamId, AIActionIntent.RegroupingLine);
                InfantryFormationHelper.AssignFormationTargets(myArmy, myTH.transform.position + Vector3.forward * 6f, myTH.transform.position);
                return;
            }

            Vector3 bestTarget = IslandTerrainRuntime.Instance.GetZoneWorldCenter(MatchSimulator.CentralCrownZoneId);
            float bestScore = float.MinValue;
            AIActionIntent chosenIntent = AIActionIntent.ExpandingNodes;
            int leaderId = mgr.EvaluateLeaderId();

            if ((SubEventType)c.ActiveSubEvent != SubEventType.None && !IslandTerrainRuntime.Instance.IsPositionSubmerged(c.SubEventWorldPos))
            {
                float subScore = (Archetype == AIArchetype.Outrider || Archetype == AIArchetype.NomadKing) ? 115f : 86f;
                subScore -= Vector3.Distance(myTH.transform.position, c.SubEventWorldPos) * 0.14f;
                if (subScore > bestScore)
                {
                    bestScore = subScore;
                    bestTarget = c.SubEventWorldPos;
                    chosenIntent = AIActionIntent.ChasingSubEvent;
                }
            }

            for (int i = 0; i < NetworkResourceNode.AllNodes.Count; i++)
            {
                var n = NetworkResourceNode.AllNodes[i];
                if (n == null || !n.IsSpawned || n.IsSubmerged() || n.OwnerPlayerId.Value == TeamId)
                    continue;
                if (floodImminent && n.transform.position.y < IslandTerrainRuntime.HighPlateauY - 1.0f)
                    continue;

                float s = n.IsShoreBoomNode.Value ? 74f : (n.IsSpecialContestNode.Value ? 68f : 44f);
                AIActionIntent nodeIntent = AIActionIntent.ExpandingNodes;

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
                if (s > bestScore)
                {
                    bestScore = s;
                    bestTarget = n.transform.position;
                    chosenIntent = nodeIntent;
                }
            }

            for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
            {
                var b = NetworkBuilding.AllBuildings[i];
                if (b == null || !b.IsSpawned || b.OwnerTeamId.Value == TeamId || b.BType != BuildingType.TownHall)
                    continue;
                if (b.CurrentTHState != TownHallState.Deployed || (b.OwnerTeamId.Value == leaderId && myArmy.Count >= 8))
                {
                    float raidScore = b.CurrentTHState != TownHallState.Deployed ? 108f : 78f;
                    raidScore -= Vector3.Distance(myTH.transform.position, b.transform.position) * 0.15f;
                    if (raidScore > bestScore)
                    {
                        bestScore = raidScore;
                        bestTarget = b.transform.position;
                        chosenIntent = b.CurrentTHState != TownHallState.Deployed
                            ? AIActionIntent.RaidingEnemyCamp
                            : AIActionIntent.PressuringLeader;
                    }
                }
            }

            if (myTH.CurrentTHState == TownHallState.Deployed)
                mgr.ServerSetPlayerIntent(TeamId, chosenIntent);

            InfantryFormationHelper.AssignFormationTargets(myArmy, bestTarget, myTH.transform.position);
        }
    }
}
