using System;
using System.Collections.Generic;

namespace RTS.Simulation
{
    public class ArchetypeUtilityAI
    {
        public readonly AIArchetype Archetype;
        private readonly Random _rng;
        private float _decisionTimer;
        private bool _pickedScoutSettlement;

        public ArchetypeUtilityAI(AIArchetype archetype, int seed)
        {
            Archetype = archetype;
            _rng = new Random(seed);
        }

        public void Think(MatchSimulator sim, SimPlayerState me, float dt)
        {
            if (sim.CurrentClimate == ClimatePhase.ScoutSetup)
            {
                if (!_pickedScoutSettlement)
                {
                    _pickedScoutSettlement = true;
                    int settleZone = ChooseInitialScoutZone(sim, me);
                    sim.StartTownHallRelocation(me, settleZone);
                }
                return;
            }

            _decisionTimer -= dt;
            if (_decisionTimer > 0f)
                return;
            _decisionTimer = 1.2f + (float)_rng.NextDouble() * 0.4f;

            EvaluateNomadicEvacuationAndMigration(sim, me);
            EvaluateEconomyBuildings(sim, me);
            EvaluateLineUpgrades(sim, me);
            EvaluateUnitCrafting(sim, me);
            EvaluateArmyOrders(sim, me);
        }

        private int ChooseInitialScoutZone(MatchSimulator sim, SimPlayerState me)
        {
            // 17-Zone mapping:
            // Outer Shores (1.65x Shipwreck/Fishery boom!): 0..3
            // High Plateaus (Safe fortified highlands): 10..13
            int outerShore = me.PlayerId;
            int highPlateau = 10 + me.PlayerId;

            switch (Archetype)
            {
                case AIArchetype.Outrider:
                case AIArchetype.NomadKing:
                    // Takes the Shore Risk-vs-Reward gamble for massive early 1.65x Shipwreck/Fishery boom, then evacuates before Flood 1!
                    return outerShore;

                case AIArchetype.Highlander:
                case AIArchetype.Warlord:
                default:
                    // Settles safely on High Plateau behind blocking Mountain Ridges!
                    return highPlateau;
            }
        }

        private float ScoreZoneResourcePotential(MatchSimulator sim, int zoneId)
        {
            float score = 0f;
            foreach (ResourceNodeState n in sim.ResourceNodes)
            {
                if (n.ZoneId == zoneId)
                    score += n.BaseYieldMultiplier * (n.IsContestSpecialNode ? 1.35f : 1.0f);
            }
            return score;
        }

        private void EvaluateNomadicEvacuationAndMigration(MatchSimulator sim, SimPlayerState me)
        {
            if (me.THState != TownHallState.Deployed)
                return;

            bool floodImminent = (sim.IsEarlyWarningActive && sim.NextClimate == ClimatePhase.Flood)
                              || sim.CurrentClimate == ClimatePhase.Flood;

            int nextFloodSurgeLevel = Math.Max(2, sim.PermanentWaterTier + 1);
            ZoneElevation myElev = sim.Map.Zones[me.TownHallZoneId].Elevation;

            bool townHallWillSubmerge = floodImminent &&
                                        (int)myElev < nextFloodSurgeLevel &&
                                        me.TownHallZoneId != 14 &&
                                        me.TownHallZoneId != 15 &&
                                        myElev != ZoneElevation.CentralCrown;

            if (sim.IsEarlyWarningActive && sim.NextClimate == ClimatePhase.Flood)
            {
                float salvageSavvy = Archetype == AIArchetype.NomadKing ? 0.98f : 0.78f;
                if (_rng.NextDouble() < salvageSavvy)
                {
                    for (int z = 0; z < sim.Map.Zones.Count; z++)
                    {
                        ZoneElevation zElev = sim.Map.Zones[z].Elevation;
                        if ((int)zElev < nextFloodSurgeLevel && z != 14 && z != 15 && zElev != ZoneElevation.CentralCrown)
                            sim.SalvageZoneOutposts(me, z);
                    }
                }
            }

            if (townHallWillSubmerge || sim.Map.IsZoneSubmerged(me.TownHallZoneId, sim.CurrentClimate, sim.PermanentWaterTier))
            {
                int bestHighland = PickBestSafeMigrationZone(sim, me);
                sim.StartTownHallRelocation(me, bestHighland);
                return;
            }
        }

        private int PickBestSafeMigrationZone(MatchSimulator sim, SimPlayerState me)
        {
            int bestZone = MatchSimulator.CentralCrownZoneId;
            float bestScore = float.MinValue;
            MapZoneDef current = sim.Map.Zones[me.TownHallZoneId];

            foreach (MapZoneDef z in sim.Map.Zones)
            {
                if ((int)z.Elevation < 2) continue;
                if (sim.Map.IsZoneSubmerged(z.Id, ClimatePhase.Flood, sim.PermanentWaterTier)) continue;

                int enemyTHs = 0;
                int enemyUnits = 0;
                foreach (SimPlayerState other in sim.Players)
                {
                    if (other.PlayerId == me.PlayerId || other.IsEliminated) continue;
                    if (other.TownHallZoneId == z.Id) enemyTHs++;
                    if (other.ArmyZoneId == z.Id) enemyUnits += other.TotalUnits;
                }

                float distSq = (z.WorldX - current.WorldX) * (z.WorldX - current.WorldX)
                             + (z.WorldZ - current.WorldZ) * (z.WorldZ - current.WorldZ);

                float score = ScoreZoneResourcePotential(sim, z.Id) * 30f
                            - distSq * 0.002f
                            - enemyTHs * 85f
                            - enemyUnits * 6f;

                if (z.Elevation == ZoneElevation.CentralCrown && sim.PermanentWaterTier >= 2)
                    score += 65f;

                if (score > bestScore)
                {
                    bestScore = score;
                    bestZone = z.Id;
                }
            }
            return bestZone;
        }

        private void EvaluateEconomyBuildings(MatchSimulator sim, SimPlayerState me)
        {
            SimBalanceConfig cfg = sim.Config;

            if (me.SupplyCap(cfg) < cfg.MaxSupplyCap &&
                me.CurrentSupply(cfg) + 2.5f >= me.SupplyCap(cfg) &&
                me.Resources.CanAfford(cfg.YurtCost))
            {
                me.Resources.Spend(cfg.YurtCost);
                me.YurtCount++;
            }

            bool floodSoon = sim.IsEarlyWarningActive && sim.NextClimate == ClimatePhase.Flood;
            foreach (ResourceNodeState node in sim.ResourceNodes)
            {
                if (node.OwnerPlayerId != me.PlayerId || node.HasOutpost)
                    continue;
                if (sim.Map.IsZoneSubmerged(node.ZoneId, sim.CurrentClimate, sim.PermanentWaterTier))
                    continue;
                if (floodSoon && (int)sim.Map.Zones[node.ZoneId].Elevation < 2)
                    continue;

                if (me.Resources.CanAfford(cfg.OutpostCost))
                {
                    me.Resources.Spend(cfg.OutpostCost);
                    node.HasOutpost = true;
                }
            }

            bool winterRelevant = sim.CurrentClimate == ClimatePhase.WinterFreeze ||
                                  (sim.IsEarlyWarningActive && sim.NextClimate == ClimatePhase.WinterFreeze) ||
                                  Archetype == AIArchetype.Highlander;

            if (winterRelevant &&
                me.THState == TownHallState.Deployed &&
                !me.HasHearthInZone[me.TownHallZoneId] &&
                me.Resources.CanAfford(cfg.HearthCost))
            {
                me.Resources.Spend(cfg.HearthCost);
                me.HasHearthInZone[me.TownHallZoneId] = true;
            }

            int desiredWarCamps = (sim.ElapsedTime > 260f && me.Resources.Timber > 85f && me.SupplyCap(cfg) >= 18) ? 2 : 1;
            if (me.WarCampCount < desiredWarCamps && me.Resources.CanAfford(cfg.WarCampCost))
            {
                me.Resources.Spend(cfg.WarCampCost);
                me.WarCampCount++;
            }

            int simTowers = 0;
            for (int z = 0; z < me.HasWatchtowerInZone.Length; z++) if (me.HasWatchtowerInZone[z]) simTowers++;
            float towerGoldReserve = Archetype == AIArchetype.Highlander ? 85f : 125f;
            if ((Archetype == AIArchetype.Highlander || Archetype == AIArchetype.Warlord) &&
                simTowers < cfg.MaxWatchtowers &&
                !me.HasWatchtowerInZone[me.ArmyZoneId] &&
                sim.Map.Zones[me.ArmyZoneId].Elevation >= ZoneElevation.HighPlateau &&
                me.CurrentSupply(cfg) >= 4f &&
                me.Resources.Timber > 95f && me.Resources.GoldCoal >= towerGoldReserve &&
                me.Resources.CanAfford(cfg.WatchtowerCost))
            {
                me.Resources.Spend(cfg.WatchtowerCost);
                me.HasWatchtowerInZone[me.ArmyZoneId] = true;
            }
        }

        private void EvaluateLineUpgrades(MatchSimulator sim, SimPlayerState me)
        {
            if (me.WarCampCount < 1 || !me.Resources.CanAfford(sim.Config.LineUpgradeCost))
                return;

            LineUpgradeFlags priority1, priority2;
            switch (Archetype)
            {
                case AIArchetype.Warlord:
                    priority1 = LineUpgradeFlags.ShieldwallBrace;
                    priority2 = LineUpgradeFlags.HighGroundVolley;
                    break;
                case AIArchetype.Outrider:
                    priority1 = LineUpgradeFlags.TorchRaid;
                    priority2 = LineUpgradeFlags.ShieldwallBrace;
                    break;
                case AIArchetype.Highlander:
                    priority1 = LineUpgradeFlags.HighGroundVolley;
                    priority2 = LineUpgradeFlags.ShieldwallBrace;
                    break;
                default:
                    priority1 = LineUpgradeFlags.ShieldwallBrace;
                    priority2 = LineUpgradeFlags.TorchRaid;
                    break;
            }

            if ((me.Upgrades & priority1) == 0)
            {
                me.Resources.Spend(sim.Config.LineUpgradeCost);
                me.Upgrades |= priority1;
            }
            else if ((me.Upgrades & priority2) == 0 && me.Resources.GoldCoal > 120f)
            {
                me.Resources.Spend(sim.Config.LineUpgradeCost);
                me.Upgrades |= priority2;
            }
        }

        private void EvaluateUnitCrafting(MatchSimulator sim, SimPlayerState me)
        {
            if (me.THState != TownHallState.Deployed) return;

            float wVanguard = 0.36f, wRanger = 0.34f, wRaider = 0.30f;
            switch (Archetype)
            {
                case AIArchetype.Warlord:    wVanguard = 0.46f; wRanger = 0.38f; wRaider = 0.16f; break;
                case AIArchetype.Outrider:   wVanguard = 0.27f; wRanger = 0.25f; wRaider = 0.48f; break;
                case AIArchetype.Highlander: wVanguard = 0.35f; wRanger = 0.48f; wRaider = 0.17f; break;
                case AIArchetype.NomadKing:  wVanguard = 0.35f; wRanger = 0.33f; wRaider = 0.32f; break;
            }

            ClimatePhase focusPhase = sim.IsEarlyWarningActive ? sim.NextClimate : sim.CurrentClimate;
            if (focusPhase == ClimatePhase.Flood) { wVanguard += 0.14f; wRanger += 0.05f; }
            else if (focusPhase == ClimatePhase.Drought) { wRanger += 0.14f; }
            else if (focusPhase == ClimatePhase.WinterFreeze) { wRaider += 0.14f; }

            int leaderId = sim.GetCurrentLeaderId();
            if (leaderId != me.PlayerId && !sim.Players[leaderId].IsEliminated)
            {
                SimPlayerState leader = sim.Players[leaderId];
                int lt = Math.Max(1, leader.TotalUnits);
                float counter = Archetype == AIArchetype.NomadKing ? 0.35f : 0.22f;
                wRanger += ((float)leader.VanguardCount / lt) * counter;
                wRaider += ((float)leader.RangerCount / lt) * counter;
                wVanguard += ((float)leader.RaiderCount / lt) * counter;
            }

            float sum = wVanguard + wRanger + wRaider;
            wVanguard /= sum; wRanger /= sum; wRaider /= sum;

            for (int attempt = 0; attempt < 2; attempt++)
            {
                int total = Math.Max(1, me.TotalUnits);
                float dV = wVanguard - ((float)me.VanguardCount / total);
                float dR = wRanger - ((float)me.RangerCount / total);
                float dRd = wRaider - ((float)me.RaiderCount / total);

                UnitType pick = UnitType.Vanguard;
                if (dR >= dV && dR >= dRd) pick = UnitType.Ranger;
                else if (dRd >= dV && dRd >= dR) pick = UnitType.Raider;

                if (!sim.TryQueueUnit(me, pick))
                {
                    if (me.VanguardCount < 2)
                        sim.TryQueueUnit(me, UnitType.Vanguard);
                    else if (pick == UnitType.Raider && me.Resources.Food > 140f)
                        sim.TryQueueUnit(me, UnitType.Ranger);
                }
            }
        }

        private void EvaluateArmyOrders(MatchSimulator sim, SimPlayerState me)
        {
            if (me.TotalUnits <= 0 || me.IsArmyFloodMired) return;

            // Evacuate Shallow Fords & Shores BEFORE an approaching Flood eats the army!
            bool floodWarning = sim.IsEarlyWarningActive && sim.NextClimate == ClimatePhase.Flood;
            if (floodWarning && (int)sim.Map.Zones[me.ArmyZoneId].Elevation < 2 && sim.PhaseTimer < 24f)
            {
                me.ArmyTargetZoneId = me.TownHallZoneId >= 10 ? me.TownHallZoneId : MatchSimulator.CentralCrownZoneId;
                return;
            }

            foreach (SimPlayerState enemy in sim.Players)
            {
                if (enemy.PlayerId == me.PlayerId || enemy.IsEliminated) continue;
                if (enemy.ArmyZoneId == me.TownHallZoneId && enemy.TotalUnits > 0)
                {
                    me.ArmyTargetZoneId = me.TownHallZoneId;
                    return;
                }
            }

            if (me.TotalUnits < 4 || (me.VanguardCount == 0 && me.RangerCount > 2 && Archetype != AIArchetype.Outrider))
            {
                me.ArmyTargetZoneId = me.TownHallZoneId;
                return;
            }

            int leaderId = sim.GetCurrentLeaderId();
            int bestZone = me.ArmyZoneId;
            float bestUtility = float.MinValue;

            for (int z = 0; z < sim.Map.Zones.Count; z++)
            {
                if (sim.Map.IsZoneSubmerged(z, sim.CurrentClimate, sim.PermanentWaterTier))
                    continue;

                MapZoneDef zone = sim.Map.Zones[z];
                // Avoid walking into Shallow Fords right when Flood is imminent!
                if (floodWarning && (int)zone.Elevation < 2)
                    continue;

                float utility = 0f;

                if (sim.SubEvent.Type != SubEventType.None && sim.SubEvent.ZoneId == z)
                {
                    float subWeight = Archetype == AIArchetype.Outrider ? 92f
                                    : Archetype == AIArchetype.NomadKing ? 95f
                                    : 74f;
                    utility += sim.SubEvent.IsWarningPhase ? subWeight * 0.78f : subWeight;
                }

                // In Temperate weather, Shallow Fords (zones 8 & 9) are lucrative contested crossings!
                if (sim.CurrentClimate == ClimatePhase.Temperate && zone.IsShallowFordChoke)
                    utility += 62f;
                else if (sim.CurrentClimate == ClimatePhase.Drought && zone.IsOasisCandidate)
                    utility += zone.IsShallowFordChoke ? 45f : 76f; // Wary of Shallow Ford cliff ambush in Drought!
                else if (sim.CurrentClimate == ClimatePhase.WinterFreeze && zone.IsCoalCandidate)
                    utility += 74f;
                else if (sim.CurrentClimate == ClimatePhase.Flood && (z == 14 || z == 15 || z == 16))
                    utility += Archetype == AIArchetype.Warlord ? 88f : 65f;
                else if (sim.CurrentClimate == ClimatePhase.FloodRetreat2x && zone.Elevation == ZoneElevation.LowlandValley)
                    utility += 82f;

                if (z == MatchSimulator.CentralCrownZoneId)
                    utility += 28f + sim.PermanentWaterTier * 32f;

                foreach (ResourceNodeState n in sim.ResourceNodes)
                {
                    if (n.ZoneId == z && n.OwnerPlayerId != me.PlayerId)
                    {
                        utility += n.IsShoreBoomNode ? 28f : (n.IsContestSpecialNode ? 25f : 15f);
                        if (n.OwnerPlayerId == leaderId && leaderId != me.PlayerId)
                            utility += 38f;
                    }
                }

                foreach (SimPlayerState enemy in sim.Players)
                {
                    if (enemy.PlayerId == me.PlayerId || enemy.IsEliminated) continue;

                    if (enemy.TownHallZoneId == z)
                    {
                        bool vulnerable = enemy.THState != TownHallState.Deployed;
                        bool unguarded = enemy.ArmyZoneId != z || enemy.TotalUnits * 1.15f < me.TotalUnits;

                        if (vulnerable && (Archetype == AIArchetype.Outrider || unguarded))
                            utility += 88f;
                        else if (enemy.PlayerId == leaderId && unguarded && me.TotalUnits >= 7)
                            utility += 74f;
                    }

                    if (enemy.ArmyZoneId == z && enemy.TotalUnits > 0)
                    {
                        float strengthRatio = (float)me.TotalUnits / Math.Max(1, enemy.TotalUnits);
                        if (strengthRatio < 0.78f && z != me.TownHallZoneId)
                            utility -= 80f;
                        else if (strengthRatio > 1.2f && enemy.PlayerId == leaderId)
                            utility += 35f;
                    }
                }

                MapZoneDef from = sim.Map.Zones[me.ArmyZoneId];
                float dx = zone.WorldX - from.WorldX;
                float dz = zone.WorldZ - from.WorldZ;
                utility -= (float)Math.Sqrt(dx * dx + dz * dz) * 0.11f;

                if (utility > bestUtility)
                {
                    bestUtility = utility;
                    bestZone = z;
                }
            }

            me.ArmyTargetZoneId = bestZone;
        }
    }
}
