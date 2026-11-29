using System;
using System.Collections.Generic;

namespace RTS.Simulation
{
    [Serializable]
    public class SimPlayerState
    {
        public int PlayerId;
        public AIArchetype Archetype;
        public bool IsEliminated;

        // Economy
        public ResourceBundle Resources;
        public float UpkeepReliefTimer;
        public float PackSpeedBuffTimer;

        // Nomadic Town Hall
        public int TownHallZoneId;
        public int TargetRelocateZoneId = -1;
        public TownHallState THState = TownHallState.Deployed;
        public float THStateTimer;
        public float TownHallHP;
        public float MaxTownHallHP;
        public int RelocationCount;

        // Packable / Rebuildable Infrastructure
        public int YurtCount;
        public int WarCampCount;
        public LineUpgradeFlags Upgrades = LineUpgradeFlags.None;

        // Static Zone Buildings (indexed by ZoneId)
        public bool[] HasHearthInZone;
        public bool[] HasWatchtowerInZone;

        // Army Pool & Deployment
        public int ArmyZoneId;
        public int ArmyTargetZoneId;
        public float ArmyMoveProgress;
        public bool IsArmyFloodMired;

        public int VanguardCount;
        public int RangerCount;
        public int RaiderCount;

        public float VanguardDamageAccumulator;
        public float RangerDamageAccumulator;
        public float RaiderDamageAccumulator;

        public UnitType?[] QueueUnit = new UnitType?[3];
        public float[] QueueTimer = new float[3];

        // Telemetry
        public int TotalVanguardsTrained;
        public int TotalRangersTrained;
        public int TotalRaidersTrained;
        public int SubEventsClaimed;
        public int UnitsDrownedInFlood;

        public SimPlayerState(int id, AIArchetype archetype, int zoneCount, SimBalanceConfig cfg)
        {
            PlayerId = id;
            Archetype = archetype;
            Resources = cfg.StartingResources;
            TownHallHP = cfg.TownHallMaxHP;
            MaxTownHallHP = cfg.TownHallMaxHP;
            HasHearthInZone = new bool[zoneCount];
            HasWatchtowerInZone = new bool[zoneCount];
        }

        public float CurrentSupply(SimBalanceConfig cfg)
        {
            return VanguardCount * cfg.VanguardSupply
                 + RangerCount * cfg.RangerSupply
                 + RaiderCount * cfg.RaiderSupply;
        }

        public int SupplyCap(SimBalanceConfig cfg)
        {
            int cap = cfg.BaseTownHallSupply + YurtCount * cfg.YurtSupplyBonus;
            return Math.Min(cfg.MaxSupplyCap, cap);
        }

        public int TotalUnits => VanguardCount + RangerCount + RaiderCount;

        public float TotalCombatPower(SimBalanceConfig cfg)
        {
            return VanguardCount * 100f + RangerCount * 100f + RaiderCount * 115f;
        }
    }

    [Serializable]
    public class ActiveSubEventState
    {
        public SubEventType Type = SubEventType.None;
        public int ZoneId = -1;
        public int DestinationZoneId = -1;
        public bool IsWarningPhase;
        public float Timer;
        public float RemainingPool;
    }

    [Serializable]
    public class MatchResult
    {
        public int Seed;
        public int WinnerPlayerId;
        public AIArchetype WinnerArchetype;
        public int EarlyLeaderId;
        public int WinnerRankEarly;
        public float MatchDurationSeconds;
        public int FinalWaterTier;
        public int TotalRelocations;
        public int TotalSubEventsClaimed;
        public int TotalUnitsDrowned;
        public int TotalVanguards;
        public int TotalRangers;
        public int TotalRaiders;
    }

    public class MatchSimulator
    {
        public const int CentralCrownZoneId = 16;

        public readonly SimBalanceConfig Config;
        public readonly IslandMapTopology Map;
        public readonly List<ResourceNodeState> ResourceNodes;
        public readonly SimPlayerState[] Players;
        public readonly ActiveSubEventState SubEvent = new ActiveSubEventState();

        public float ElapsedTime { get; private set; }
        public ClimatePhase CurrentClimate { get; private set; } = ClimatePhase.ScoutSetup;
        public ClimatePhase NextClimate { get; private set; } = ClimatePhase.Temperate;
        public float PhaseTimer { get; private set; }
        public bool IsEarlyWarningActive => PhaseTimer <= Config.EarlyWarningLeadTime &&
                                            CurrentClimate != ClimatePhase.ScoutSetup &&
                                            NextClimate != ClimatePhase.Temperate;
        public int PermanentWaterTier { get; private set; }

        private int _climateCycleIndex;
        private float _subEventCooldown = 85f;
        private bool _recordedEarlySnapshot;
        private int _earlyLeaderId = -1;
        private readonly int[] _rankEarly = new int[4];
        private readonly Random _rng;

        // Paced ~20-minute Season Sequence: Calm Temperate build/maneuver windows between Major Crises!
        private readonly ClimatePhase[] _climateOrder = new[]
        {
            ClimatePhase.Temperate,      // ~105s (use Shallow Fords, harvest Shore Shipwrecks)
            ClimatePhase.Drought,        // ~115s (Kuraklik Wave 1: Oases 2x, Shallow Ford cliff ambush!)
            ClimatePhase.Temperate,      // ~105s (regroup, Muffalo Migration)
            ClimatePhase.WinterFreeze,   // ~115s (Kis Wave 1: Avalanches seal Passes, Frozen Lake backdoors!)
            ClimatePhase.Temperate,      // ~105s (50s Flood Warning -> Shore settlers salvage & pack Caravans!)
            ClimatePhase.Flood,          // ~115s (Sel Wave 1: Drowns Shores & Shallow Fords! Shore permanently lost -> Tier 1)
            ClimatePhase.FloodRetreat2x, // ~55s  (2x Fertile Valley Mudflat rush!)
            ClimatePhase.Temperate,      // ~105s (Mid-late maneuver)
            ClimatePhase.Drought,        // ~115s (Kuraklik Wave 2)
            ClimatePhase.WinterFreeze,   // ~115s (Kis Wave 2)
            ClimatePhase.Flood,          // ~115s (Sel Wave 2: Valleys & Fords permanently drown -> Tier 2!)
            ClimatePhase.Temperate,      // ~90s  (Highland Bridge standoff)
            ClimatePhase.Flood           // Final Great Flood: Water rises to Tier 3 -> Central Crown climax!
        };

        public MatchSimulator(int seed, AIArchetype[] archetypes, SimBalanceConfig config = null)
        {
            Config = config ?? new SimBalanceConfig();
            _rng = new Random(seed);
            Map = new IslandMapTopology();
            ResourceNodes = Map.GenerateSeededResources(seed);

            Players = new SimPlayerState[4];
            int[] startShores = { 0, 1, 2, 3 };
            for (int i = 0; i < 4; i++)
            {
                AIArchetype arch = (archetypes != null && i < archetypes.Length)
                    ? archetypes[i]
                    : (AIArchetype)(i % 4);
                Players[i] = new SimPlayerState(i, arch, Map.Zones.Count, Config)
                {
                    TownHallZoneId = startShores[i],
                    ArmyZoneId = startShores[i],
                    ArmyTargetZoneId = startShores[i],
                    VanguardCount = 2,
                    RangerCount = 1,
                    RaiderCount = 1
                };
            }

            CurrentClimate = ClimatePhase.ScoutSetup;
            NextClimate = _climateOrder[0];
            PhaseTimer = Config.ScoutDuration;
        }

        public bool IsMatchOver(out int winnerId)
        {
            int aliveCount = 0;
            int lastAlive = -1;
            for (int i = 0; i < Players.Length; i++)
            {
                if (!Players[i].IsEliminated)
                {
                    aliveCount++;
                    lastAlive = i;
                }
            }

            if (aliveCount <= 1)
            {
                winnerId = lastAlive >= 0 ? lastAlive : 0;
                return true;
            }

            if (ElapsedTime >= Config.MaxMatchDuration)
            {
                winnerId = GetCurrentLeaderId();
                return true;
            }

            winnerId = -1;
            return false;
        }

        public void Step(float dt, ArchetypeUtilityAI[] controllers)
        {
            ElapsedTime += dt;

            // Record early-midgame leader at Minute 6 (360s, ~30% into a 20-min match)
            if (!_recordedEarlySnapshot && ElapsedTime >= 360f)
            {
                RecordEarlySnapshot();
            }

            UpdateClimateDirector(dt);
            UpdateSubEvents(dt);

            if (controllers != null)
            {
                for (int i = 0; i < Players.Length; i++)
                {
                    if (!Players[i].IsEliminated && controllers[i] != null)
                        controllers[i].Think(this, Players[i], dt);
                }
            }

            UpdateNomadicTownHalls(dt);
            UpdateUnitCrafting(dt);
            UpdateArmyMovementAndFloodDrowning(dt);
            UpdateNodeCapture(dt);
            UpdateEconomyAndUpkeep(dt);
            ResolveInfantryLineBattles(dt);
        }

        private void RecordEarlySnapshot()
        {
            _recordedEarlySnapshot = true;
            float[] scores = new float[4];
            int[] order = { 0, 1, 2, 3 };
            for (int i = 0; i < 4; i++)
                scores[i] = ComputePlayerStandingScore(Players[i]);

            Array.Sort(order, (a, b) => scores[b].CompareTo(scores[a]));
            _earlyLeaderId = order[0];
            for (int rank = 0; rank < 4; rank++)
                _rankEarly[order[rank]] = rank;
        }

        public float ComputePlayerStandingScore(SimPlayerState p)
        {
            if (p.IsEliminated) return -1000f;
            int ownedOutposts = 0;
            int centerNodes = 0;
            foreach (ResourceNodeState n in ResourceNodes)
            {
                if (n.OwnerPlayerId == p.PlayerId && n.HasOutpost)
                {
                    ownedOutposts++;
                    if (Map.Zones[n.ZoneId].IsCenterContestBelt)
                        centerNodes++;
                }
            }

            float crownBonus = (p.ArmyZoneId == CentralCrownZoneId || p.TownHallZoneId == CentralCrownZoneId) ? 240f : 0f;
            return p.Resources.TotalValue * 0.45f
                 + p.TotalCombatPower(Config) * 1.15f
                 + ownedOutposts * 95f
                 + centerNodes * 130f
                 + p.TownHallHP * 0.12f
                 + crownBonus;
        }

        public int GetCurrentLeaderId()
        {
            int bestId = 0;
            float best = float.MinValue;
            for (int i = 0; i < Players.Length; i++)
            {
                float s = ComputePlayerStandingScore(Players[i]);
                if (s > best)
                {
                    best = s;
                    bestId = i;
                }
            }
            return bestId;
        }

        public bool IsUnderdog(int playerId)
        {
            float myScore = ComputePlayerStandingScore(Players[playerId]);
            int aheadCount = 0;
            for (int i = 0; i < Players.Length; i++)
            {
                if (i != playerId && !Players[i].IsEliminated && ComputePlayerStandingScore(Players[i]) > myScore * 1.14f)
                    aheadCount++;
            }
            return aheadCount >= 2;
        }

        private float GetDurationForPhase(ClimatePhase p)
        {
            if (p == ClimatePhase.Temperate) return Config.TemperateDuration;
            if (p == ClimatePhase.FloodRetreat2x) return Config.FloodRetreatDuration;
            return Config.CrisisDuration;
        }

        private void UpdateClimateDirector(float dt)
        {
            PhaseTimer -= dt;
            if (PhaseTimer > 0f)
                return;

            ClimatePhase prev = CurrentClimate;
            CurrentClimate = NextClimate;

            if (prev == ClimatePhase.Flood)
            {
                PermanentWaterTier = Math.Min(2, PermanentWaterTier + 1);
            }
            else if (CurrentClimate == ClimatePhase.Flood && _climateCycleIndex >= _climateOrder.Length - 1)
            {
                PermanentWaterTier = 3; // Final Great Flood pushes everyone to Central Crown!
            }

            _climateCycleIndex++;
            NextClimate = _climateOrder[Math.Min(_climateCycleIndex, _climateOrder.Length - 1)];
            PhaseTimer = GetDurationForPhase(CurrentClimate);

            // Flood eats all unsalvaged static structures in submerged zones!
            for (int z = 0; z < Map.Zones.Count; z++)
            {
                if (Map.IsZoneSubmerged(z, CurrentClimate, PermanentWaterTier))
                {
                    foreach (ResourceNodeState node in ResourceNodes)
                    {
                        if (node.ZoneId == z)
                        {
                            node.HasOutpost = false;
                            node.OwnerPlayerId = -1;
                        }
                    }

                    foreach (SimPlayerState p in Players)
                    {
                        p.HasHearthInZone[z] = false;
                        p.HasWatchtowerInZone[z] = false;
                    }
                }
            }
        }

        private void UpdateSubEvents(float dt)
        {
            if (CurrentClimate == ClimatePhase.ScoutSetup)
                return;

            if (SubEvent.Type == SubEventType.None)
            {
                _subEventCooldown -= dt;
                if (_subEventCooldown <= 0f)
                    SpawnSubEvent();
                return;
            }

            SubEvent.Timer -= dt;
            if (SubEvent.IsWarningPhase)
            {
                if (SubEvent.Timer <= 0f)
                {
                    SubEvent.IsWarningPhase = false;
                    SubEvent.Timer = 48f;
                }
                return;
            }

            if (SubEvent.Type == SubEventType.MuffaloMigration && SubEvent.Timer < 24f && SubEvent.DestinationZoneId >= 0)
            {
                SubEvent.ZoneId = SubEvent.DestinationZoneId;
            }

            int contestingPlayers = 0;
            int solePlayer = -1;
            for (int i = 0; i < Players.Length; i++)
            {
                if (!Players[i].IsEliminated && Players[i].ArmyZoneId == SubEvent.ZoneId && Players[i].TotalUnits > 0 && !Players[i].IsArmyFloodMired)
                {
                    contestingPlayers++;
                    solePlayer = i;
                }
            }

            if (contestingPlayers == 1 && solePlayer >= 0 && SubEvent.RemainingPool > 0f)
            {
                SimPlayerState claimer = Players[solePlayer];
                float extract = Math.Min(SubEvent.RemainingPool, 14f * dt);
                SubEvent.RemainingPool -= extract;

                switch (SubEvent.Type)
                {
                    case SubEventType.MuffaloMigration:
                        claimer.Resources.Food += extract * 1.45f;
                        claimer.Resources.GoldCoal += extract * 0.35f;
                        claimer.UpkeepReliefTimer = Math.Max(claimer.UpkeepReliefTimer, 40f);
                        break;
                    case SubEventType.FrozenCaravan:
                        claimer.Resources.GoldCoal += extract * 1.40f;
                        claimer.Resources.Timber += extract * 0.55f;
                        break;
                    case SubEventType.HighTideDriftwood:
                        claimer.Resources.Timber += extract * 1.30f;
                        claimer.Resources.GoldCoal += extract * 0.75f;
                        claimer.PackSpeedBuffTimer = Math.Max(claimer.PackSpeedBuffTimer, 50f);
                        break;
                }

                if (SubEvent.RemainingPool <= 0.5f)
                {
                    claimer.SubEventsClaimed++;
                    ClearSubEvent();
                    return;
                }
            }

            if (SubEvent.Timer <= 0f)
                ClearSubEvent();
        }

        private void SpawnSubEvent()
        {
            if (CurrentClimate == ClimatePhase.WinterFreeze)
            {
                SubEvent.Type = SubEventType.FrozenCaravan;
                SubEvent.ZoneId = CentralCrownZoneId;
                SubEvent.DestinationZoneId = CentralCrownZoneId;
                SubEvent.RemainingPool = 165f;
            }
            else if (CurrentClimate == ClimatePhase.Flood)
            {
                SubEvent.Type = SubEventType.HighTideDriftwood;
                SubEvent.ZoneId = _rng.NextDouble() < 0.5 ? 14 : 15; // North or South Stone Bridge
                SubEvent.DestinationZoneId = SubEvent.ZoneId;
                SubEvent.RemainingPool = 155f;
            }
            else
            {
                SubEvent.Type = SubEventType.MuffaloMigration;
                int[] valleyCandidates = { 4, 5, 6, 7 };
                int pick = valleyCandidates[_rng.Next(valleyCandidates.Length)];
                if (Map.IsZoneSubmerged(pick, CurrentClimate, PermanentWaterTier))
                    pick = CentralCrownZoneId;
                SubEvent.ZoneId = pick;
                SubEvent.DestinationZoneId = CentralCrownZoneId;
                SubEvent.RemainingPool = 175f;
            }

            SubEvent.IsWarningPhase = true;
            SubEvent.Timer = 28f;
        }

        private void ClearSubEvent()
        {
            SubEvent.Type = SubEventType.None;
            SubEvent.ZoneId = -1;
            SubEvent.DestinationZoneId = -1;
            _subEventCooldown = 78f + (float)_rng.NextDouble() * 25f;
        }

        private void UpdateNomadicTownHalls(float dt)
        {
            foreach (SimPlayerState p in Players)
            {
                if (p.IsEliminated) continue;

                if (p.UpkeepReliefTimer > 0f) p.UpkeepReliefTimer -= dt;
                if (p.PackSpeedBuffTimer > 0f) p.PackSpeedBuffTimer -= dt;

                bool inFloodWater = Map.IsZoneSubmerged(p.TownHallZoneId, CurrentClimate, PermanentWaterTier);

                // WHAT HAPPENS WHEN FLOOD EATS YOUR TOWN HALL / CARAVAN:
                // Heavy hull flood damage (38 HP/s) + Forced Waterlogged Evacuation (-40% speed)!
                if (inFloodWater)
                {
                    p.TownHallHP -= Config.FloodTownHallDamagePerSec * dt;
                    if (p.THState == TownHallState.Deployed)
                    {
                        int safeZone = FindNearestSafeZone(p.TownHallZoneId);
                        StartTownHallRelocation(p, safeZone);
                    }
                }
                else if (p.THState == TownHallState.Deployed && p.TownHallHP < p.MaxTownHallHP)
                {
                    if (p.Resources.Food > 15f)
                        p.TownHallHP = Math.Min(p.MaxTownHallHP, p.TownHallHP + 6.5f * dt);
                }

                if (p.TownHallHP <= 0f)
                {
                    EliminatePlayer(p);
                    continue;
                }

                float speedMult = 1.0f;
                if (IsUnderdog(p.PlayerId)) speedMult *= Config.UnderdogRelocateSpeedMult;
                if (p.PackSpeedBuffTimer > 0f) speedMult *= 1.25f;
                if (inFloodWater) speedMult *= Config.FloodCaravanSpeedPenalty; // Waterlogged mire!

                switch (p.THState)
                {
                    case TownHallState.Packing:
                        p.THStateTimer -= dt * speedMult;
                        if (p.THStateTimer <= 0f)
                        {
                            p.THState = TownHallState.Mobile;
                            p.THStateTimer = Config.TownHallMoveTimePerHop;
                        }
                        break;

                    case TownHallState.Mobile:
                        p.THStateTimer -= dt * speedMult;
                        if (p.THStateTimer <= 0f)
                        {
                            if (p.TargetRelocateZoneId < 0 || p.TownHallZoneId == p.TargetRelocateZoneId)
                            {
                                p.THState = TownHallState.Unpacking;
                                p.THStateTimer = Config.TownHallUnpackTime;
                            }
                            else
                            {
                                // Even if flooded, waterlogged caravan scrambles uphill to nearest dry neighbor!
                                int nextHop = inFloodWater
                                    ? FindNearestSafeZone(p.TownHallZoneId)
                                    : Map.FindNextHop(p.TownHallZoneId, p.TargetRelocateZoneId, CurrentClimate, PermanentWaterTier, out _);

                                if (nextHop == p.TownHallZoneId)
                                {
                                    p.TargetRelocateZoneId = p.TownHallZoneId;
                                    p.THState = TownHallState.Unpacking;
                                    p.THStateTimer = Config.TownHallUnpackTime;
                                }
                                else
                                {
                                    p.TownHallZoneId = nextHop;
                                    if (p.TownHallZoneId == p.TargetRelocateZoneId)
                                    {
                                        p.THState = TownHallState.Unpacking;
                                        p.THStateTimer = Config.TownHallUnpackTime;
                                    }
                                    else
                                    {
                                        p.THStateTimer = Config.TownHallMoveTimePerHop;
                                    }
                                }
                            }
                        }
                        break;

                    case TownHallState.Unpacking:
                        p.THStateTimer -= dt * speedMult;
                        if (p.THStateTimer <= 0f)
                        {
                            p.THState = TownHallState.Deployed;
                            p.RelocationCount++;
                        }
                        break;
                }
            }
        }

        public void StartTownHallRelocation(SimPlayerState p, int targetZoneId)
        {
            if (targetZoneId < 0 || targetZoneId == p.TownHallZoneId)
                return;
            if (CurrentClimate == ClimatePhase.ScoutSetup)
            {
                p.TownHallZoneId = targetZoneId;
                p.ArmyZoneId = targetZoneId;
                p.ArmyTargetZoneId = targetZoneId;
                return;
            }

            if (p.THState == TownHallState.Deployed)
            {
                p.TargetRelocateZoneId = targetZoneId;
                p.THState = TownHallState.Packing;
                p.THStateTimer = Config.TownHallPackTime;
            }
        }

        public void SalvageZoneOutposts(SimPlayerState p, int zoneId)
        {
            foreach (ResourceNodeState n in ResourceNodes)
            {
                if (n.ZoneId == zoneId && n.OwnerPlayerId == p.PlayerId && n.HasOutpost)
                {
                    n.HasOutpost = false;
                    p.Resources.Timber += Config.OutpostCost.Timber * 0.5f;
                    p.Resources.GoldCoal += Config.OutpostCost.GoldCoal * 0.5f;
                }
            }
        }

        private int FindNearestSafeZone(int fromZone)
        {
            int bestZone = CentralCrownZoneId;
            float bestDist = float.MaxValue;
            MapZoneDef origin = Map.Zones[fromZone];
            foreach (MapZoneDef z in Map.Zones)
            {
                if (!Map.IsZoneSubmerged(z.Id, CurrentClimate, PermanentWaterTier) && (int)z.Elevation > PermanentWaterTier)
                {
                    float dx = z.WorldX - origin.WorldX;
                    float dz = z.WorldZ - origin.WorldZ;
                    float d = dx * dx + dz * dz;
                    if (d < bestDist)
                    {
                        bestDist = d;
                        bestZone = z.Id;
                    }
                }
            }
            return bestZone;
        }

        private void EliminatePlayer(SimPlayerState p)
        {
            p.IsEliminated = true;
            p.VanguardCount = 0;
            p.RangerCount = 0;
            p.RaiderCount = 0;
            foreach (ResourceNodeState n in ResourceNodes)
            {
                if (n.OwnerPlayerId == p.PlayerId)
                {
                    n.OwnerPlayerId = -1;
                    n.HasOutpost = false;
                }
            }
        }

        private void UpdateUnitCrafting(float dt)
        {
            if (CurrentClimate == ClimatePhase.ScoutSetup)
                return;

            foreach (SimPlayerState p in Players)
            {
                if (p.IsEliminated || p.THState != TownHallState.Deployed)
                    continue;
                if (Map.IsZoneSubmerged(p.TownHallZoneId, CurrentClimate, PermanentWaterTier))
                    continue;

                int activeQueues = 1 + Math.Min(Config.MaxWarCamps, p.WarCampCount);
                for (int q = 0; q < activeQueues; q++)
                {
                    if (!p.QueueUnit[q].HasValue)
                        continue;

                    p.QueueTimer[q] -= dt;
                    if (p.QueueTimer[q] <= 0f)
                    {
                        UnitType completed = p.QueueUnit[q].Value;
                        p.QueueUnit[q] = null;
                        switch (completed)
                        {
                            case UnitType.Vanguard:
                                p.VanguardCount++;
                                p.TotalVanguardsTrained++;
                                break;
                            case UnitType.Ranger:
                                p.RangerCount++;
                                p.TotalRangersTrained++;
                                break;
                            case UnitType.Raider:
                                p.RaiderCount++;
                                p.TotalRaidersTrained++;
                                break;
                        }
                    }
                }
            }
        }

        public bool TryQueueUnit(SimPlayerState p, UnitType type)
        {
            if (p.IsEliminated || p.THState != TownHallState.Deployed)
                return false;

            float neededSupply = type == UnitType.Raider ? Config.RaiderSupply : 1.0f;
            float queuedSupply = 0f;
            int activeQueues = 1 + Math.Min(Config.MaxWarCamps, p.WarCampCount);
            int freeSlot = -1;

            for (int q = 0; q < activeQueues; q++)
            {
                if (p.QueueUnit[q].HasValue)
                    queuedSupply += p.QueueUnit[q].Value == UnitType.Raider ? Config.RaiderSupply : 1.0f;
                else if (freeSlot == -1)
                    freeSlot = q;
            }

            if (freeSlot == -1) return false;
            if (p.CurrentSupply(Config) + queuedSupply + neededSupply > p.SupplyCap(Config)) return false;

            ResourceBundle cost = type == UnitType.Vanguard ? Config.VanguardCost
                                : type == UnitType.Ranger ? Config.RangerCost
                                : Config.RaiderCost;

            if (!p.Resources.CanAfford(cost)) return false;

            p.Resources.Spend(cost);
            p.QueueUnit[freeSlot] = type;
            p.QueueTimer[freeSlot] = type == UnitType.Vanguard ? Config.VanguardTrainTime
                                   : type == UnitType.Ranger ? Config.RangerTrainTime
                                   : Config.RaiderTrainTime;
            return true;
        }

        private void UpdateArmyMovementAndFloodDrowning(float dt)
        {
            foreach (SimPlayerState p in Players)
            {
                if (p.IsEliminated || p.TotalUnits <= 0)
                {
                    p.IsArmyFloodMired = false;
                    continue;
                }

                // WHAT HAPPENS WHEN FLOOD EATS AN ARMY (e.g. caught on Shallow Ford or Shore!):
                // Units do NOT magically teleport for free! They get MIRED (-55% speed, 0 DPS) and DROWN while scrambling uphill!
                bool submerged = Map.IsZoneSubmerged(p.ArmyZoneId, CurrentClimate, PermanentWaterTier);
                p.IsArmyFloodMired = submerged;

                if (submerged)
                {
                    float drownDmg = Config.FloodUnitDrownDPS * dt * Math.Max(1, p.TotalUnits * 0.35f);
                    if (p.VanguardCount > 0) p.VanguardDamageAccumulator += drownDmg * 0.45f;
                    if (p.RangerCount > 0) p.RangerDamageAccumulator += drownDmg * 0.35f;
                    if (p.RaiderCount > 0) p.RaiderDamageAccumulator += drownDmg * 0.20f;

                    int beforeUnits = p.TotalUnits;
                    ApplyPlayerCasualties(p);
                    p.UnitsDrownedInFlood += Math.Max(0, beforeUnits - p.TotalUnits);
                    if (p.TotalUnits <= 0) continue;

                    int escapeZone = FindNearestSafeZone(p.ArmyZoneId);
                    p.ArmyTargetZoneId = escapeZone;
                    p.ArmyMoveProgress += (dt * Config.FloodMireSpeedMultiplier) / 8.5f;
                    if (p.ArmyMoveProgress >= 1.0f)
                    {
                        p.ArmyZoneId = escapeZone;
                        p.ArmyMoveProgress = 0f;
                        p.IsArmyFloodMired = false;
                    }
                    continue;
                }

                if (p.ArmyZoneId == p.ArmyTargetZoneId)
                {
                    p.ArmyMoveProgress = 0f;
                    continue;
                }

                int nextHop = Map.FindNextHop(p.ArmyZoneId, p.ArmyTargetZoneId, CurrentClimate, PermanentWaterTier, out float edgeSpeed);
                if (nextHop == p.ArmyZoneId)
                {
                    p.ArmyMoveProgress = 0f;
                    continue;
                }

                // Larger 520x460m map travel time (~8.5s per zone hop)
                float raiderShare = (float)p.RaiderCount / Math.Max(1, p.TotalUnits);
                float vanguardShare = (float)p.VanguardCount / Math.Max(1, p.TotalUnits);
                float baseHopSeconds = 8.4f + vanguardShare * 2.2f - raiderShare * 2.4f;
                if ((p.Upgrades & LineUpgradeFlags.TorchRaid) != 0)
                    baseHopSeconds -= raiderShare * 0.9f;

                float starvationMult = p.Resources.Food <= 0.1f ? Config.StarvationCombatPenalty : 1.0f;
                p.ArmyMoveProgress += (dt * edgeSpeed * starvationMult) / Math.Max(3.8f, baseHopSeconds);

                if (p.ArmyMoveProgress >= 1.0f)
                {
                    p.ArmyZoneId = nextHop;
                    p.ArmyMoveProgress = 0f;
                }
            }
        }

        private void UpdateNodeCapture(float dt)
        {
            if (CurrentClimate == ClimatePhase.ScoutSetup)
                return;

            for (int z = 0; z < Map.Zones.Count; z++)
            {
                if (Map.IsZoneSubmerged(z, CurrentClimate, PermanentWaterTier))
                    continue;

                int presentCount = 0;
                int solePlayer = -1;
                float capturePower = 0f;

                for (int i = 0; i < Players.Length; i++)
                {
                    SimPlayerState p = Players[i];
                    if (p.IsEliminated) continue;

                    bool hasArmyHere = p.ArmyZoneId == z && p.TotalUnits > 0 && !p.IsArmyFloodMired;
                    bool hasDeployedTH = p.TownHallZoneId == z && p.THState == TownHallState.Deployed;

                    if (hasArmyHere || hasDeployedTH)
                    {
                        presentCount++;
                        solePlayer = i;
                        capturePower = (hasDeployedTH ? 18f : 0f)
                                     + p.VanguardCount * 16f
                                     + p.RangerCount * 9f
                                     + p.RaiderCount * 10f;
                    }
                }

                if (presentCount != 1 || solePlayer < 0)
                    continue;

                foreach (ResourceNodeState node in ResourceNodes)
                {
                    if (node.ZoneId != z || node.OwnerPlayerId == solePlayer)
                        continue;

                    if (node.CapturingPlayerId != solePlayer)
                    {
                        node.CapturingPlayerId = solePlayer;
                        node.CaptureProgress = 0f;
                    }

                    node.CaptureProgress += capturePower * dt;
                    if (node.CaptureProgress >= 100f)
                    {
                        node.OwnerPlayerId = solePlayer;
                        node.HasOutpost = false;
                        node.CaptureProgress = 0f;
                    }
                }
            }
        }

        private void UpdateEconomyAndUpkeep(float dt)
        {
            if (CurrentClimate == ClimatePhase.ScoutSetup)
                return;

            int leaderId = GetCurrentLeaderId();

            foreach (SimPlayerState p in Players)
            {
                if (p.IsEliminated) continue;

                if (p.THState == TownHallState.Deployed && !Map.IsZoneSubmerged(p.TownHallZoneId, CurrentClimate, PermanentWaterTier))
                {
                    float scavengerMult = IsUnderdog(p.PlayerId) ? 1.38f : 1.0f;
                    p.Resources.Food += 1.5f * scavengerMult * dt;
                    p.Resources.Timber += 1.4f * scavengerMult * dt;
                    p.Resources.GoldCoal += 1.25f * scavengerMult * dt;
                }

                int centerNodesHeld = 0;

                foreach (ResourceNodeState node in ResourceNodes)
                {
                    if (node.OwnerPlayerId != p.PlayerId || !node.HasOutpost)
                        continue;
                    if (Map.IsZoneSubmerged(node.ZoneId, CurrentClimate, PermanentWaterTier))
                        continue;

                    MapZoneDef zone = Map.Zones[node.ZoneId];
                    if (zone.IsCenterContestBelt)
                        centerNodesHeld++;

                    float baseRate = node.Type == ResourceType.Food ? Config.BaseFoodYield
                                   : node.Type == ResourceType.Timber ? Config.BaseTimberYield
                                   : Config.BaseGoldCoalYield;

                    float climateMult = EvaluateClimateNodeMultiplier(p, zone, node);
                    float gain = baseRate * node.BaseYieldMultiplier * climateMult * dt;

                    switch (node.Type)
                    {
                        case ResourceType.Food: p.Resources.Food += gain; break;
                        case ResourceType.Timber: p.Resources.Timber += gain; break;
                        case ResourceType.GoldCoal: p.Resources.GoldCoal += gain; break;
                    }
                }

                if (CurrentClimate == ClimatePhase.WinterFreeze)
                {
                    int activeHearths = 0;
                    for (int z = 0; z < Map.Zones.Count; z++)
                        if (p.HasHearthInZone[z]) activeHearths++;

                    if (activeHearths > 0)
                    {
                        float fuelCost = activeHearths * 0.45f * dt;
                        if (p.Resources.GoldCoal >= fuelCost)
                            p.Resources.GoldCoal -= fuelCost;
                        else
                            p.Resources.Timber = Math.Max(0f, p.Resources.Timber - fuelCost * 1.3f);
                    }
                }

                float supply = p.CurrentSupply(Config);
                float bracketMult = supply <= Config.Bracket1Supply ? 1.0f
                                  : supply <= Config.Bracket2Supply ? Config.Bracket2Multiplier
                                  : Config.Bracket3Multiplier;

                float winterUpkeepMult = 1.0f;
                if (CurrentClimate == ClimatePhase.WinterFreeze)
                {
                    bool armyWarmed = p.HasHearthInZone[p.ArmyZoneId] || p.Resources.GoldCoal > 65f;
                    winterUpkeepMult = armyWarmed ? 1.15f : 1.50f;
                }

                float reliefMult = p.UpkeepReliefTimer > 0f ? 0.55f : 1.0f;
                float underdogMult = IsUnderdog(p.PlayerId) ? Config.UnderdogUpkeepDiscount : 1.0f;
                float yurtRelief = Math.Max(0.85f, 1.0f - p.YurtCount * 0.025f);

                float foodUpkeep = supply * Config.BaseUpkeepPerSupply * bracketMult * winterUpkeepMult * reliefMult * underdogMult * yurtRelief * dt;
                p.Resources.Food = Math.Max(0f, p.Resources.Food - foodUpkeep);

                if (centerNodesHeld >= 2 && p.PlayerId == leaderId)
                {
                    float tax = (centerNodesHeld - 1) * Config.CenterNodeMaintenancePerSec * dt;
                    p.Resources.GoldCoal = Math.Max(0f, p.Resources.GoldCoal - tax * 0.6f);
                    p.Resources.Food = Math.Max(0f, p.Resources.Food - tax * 0.6f);
                }
            }
        }

        private float EvaluateClimateNodeMultiplier(SimPlayerState owner, MapZoneDef zone, ResourceNodeState node)
        {
            switch (CurrentClimate)
            {
                case ClimatePhase.Drought:
                    if (node.IsContestSpecialNode && zone.IsOasisCandidate && node.Type == ResourceType.Food)
                        return 2.0f;
                    // Coastal fisheries hold up slightly better than inland dry farms in Drought!
                    if (node.IsShoreBoomNode && node.Type == ResourceType.Food)
                        return 0.70f;
                    if (node.Type == ResourceType.Food)
                        return 0.25f;
                    if (node.Type == ResourceType.Timber)
                        return 0.65f;
                    return 1.0f;

                case ClimatePhase.WinterFreeze:
                    if (node.IsContestSpecialNode && zone.IsCoalCandidate && node.Type == ResourceType.GoldCoal)
                        return 2.0f;
                    bool hasHearthWarmth = owner.HasHearthInZone[zone.Id] ||
                                           (zone.Id == owner.TownHallZoneId && owner.HasHearthInZone[owner.TownHallZoneId]);
                    return hasHearthWarmth ? 0.95f : 0.50f;

                case ClimatePhase.Flood:
                    return (zone.Elevation == ZoneElevation.HighPlateau || zone.Elevation == ZoneElevation.CentralCrown)
                        ? 1.45f
                        : 0.0f;

                case ClimatePhase.FloodRetreat2x:
                    if (zone.Elevation == ZoneElevation.LowlandValley)
                        return 2.0f;
                    return 1.0f;

                default:
                    return 1.0f;
            }
        }

        private void ResolveInfantryLineBattles(float dt)
        {
            if (CurrentClimate == ClimatePhase.ScoutSetup)
                return;

            List<int> contenders = new List<int>(4);

            for (int z = 0; z < Map.Zones.Count; z++)
            {
                MapZoneDef zone = Map.Zones[z];
                contenders.Clear();
                for (int i = 0; i < Players.Length; i++)
                {
                    if (!Players[i].IsEliminated &&
                        ((Players[i].ArmyZoneId == z && Players[i].TotalUnits > 0) || Players[i].TownHallZoneId == z))
                    {
                        contenders.Add(i);
                    }
                }

                if (contenders.Count < 2)
                    continue;

                float pairScale = 1.0f / (contenders.Count - 1);
                for (int idxA = 0; idxA < contenders.Count; idxA++)
                {
                    for (int idxB = idxA + 1; idxB < contenders.Count; idxB++)
                    {
                        SimPlayerState a = Players[contenders[idxA]];
                        SimPlayerState b = Players[contenders[idxB]];
                        ResolvePairwiseEngagement(zone, a, b, dt * pairScale);
                        ResolvePairwiseEngagement(zone, b, a, dt * pairScale);
                    }
                }

                for (int i = 0; i < Players.Length; i++)
                {
                    if (!Players[i].IsEliminated && Players[i].ArmyZoneId == z)
                        ApplyPlayerCasualties(Players[i]);
                }
            }
        }

        private void ResolvePairwiseEngagement(MapZoneDef zone, SimPlayerState attacker, SimPlayerState defender, float dt)
        {
            // Flood-mired units are waterlogged and CANNOT attack!
            bool attackerArmyHere = attacker.ArmyZoneId == zone.Id && attacker.TotalUnits > 0 && !attacker.IsArmyFloodMired;
            bool attackerTowerHere = attacker.HasWatchtowerInZone[zone.Id];
            if (!attackerArmyHere && !attackerTowerHere)
                return;

            bool defenderArmyHere = defender.ArmyZoneId == zone.Id && defender.TotalUnits > 0;
            bool defenderTHHere = defender.TownHallZoneId == zone.Id;

            float starvationMult = attacker.Resources.Food <= 0.1f ? Config.StarvationCombatPenalty : 1.0f;
            float defenderResilience = (defenderTHHere && defender.THState == TownHallState.Deployed)
                ? Config.DefenderHomeAuraBonus
                : 1.0f;

            float towerDPS = attackerTowerHere ? 15f : 0f;

            if (!defenderArmyHere)
            {
                if (defenderTHHere && attackerArmyHere)
                {
                    float raidMult = (attacker.Upgrades & LineUpgradeFlags.TorchRaid) != 0 ? 1.30f : 1.0f;
                    float vulnerableTHMult = defender.THState != TownHallState.Deployed ? 1.65f : 1.0f;

                    float structDmg = (attacker.VanguardCount * Config.VanguardDPS * 0.65f
                                     + attacker.RangerCount * Config.RangerDPS * 0.50f
                                     + attacker.RaiderCount * Config.RaiderDPS * 2.15f * raidMult)
                                     * starvationMult * vulnerableTHMult * dt;

                    defender.TownHallHP -= structDmg / defenderResilience;
                }

                if (attackerArmyHere && attacker.RaiderCount >= 2 && defender.HasWatchtowerInZone[zone.Id])
                {
                    if (_rng.NextDouble() < 0.25 * dt * attacker.RaiderCount)
                        defender.HasWatchtowerInZone[zone.Id] = false;
                }
                return;
            }

            int width = zone.FrontageWidth;
            float effVanguard = EffectiveLineUnits(attacker.VanguardCount, width, 0.22f);
            float effRanger = EffectiveLineUnits(attacker.RangerCount, (int)(width * 1.35f), 0.30f);
            float effRaider = EffectiveLineUnits(attacker.RaiderCount, width, 0.25f);

            float braceBonus = (defender.Upgrades & LineUpgradeFlags.ShieldwallBrace) != 0 ? 1.30f : 1.0f;
            float defenderScreenRatio = 0f;
            if (defender.VanguardCount > 0 && !defender.IsArmyFloodMired)
            {
                float screenDemand = Math.Max(1.5f, effRaider * 0.9f + effVanguard * 0.35f);
                defenderScreenRatio = Clamp01((defender.VanguardCount * braceBonus) / screenDemand);
            }

            float shieldwallFrontalMitigation = (defender.Upgrades & LineUpgradeFlags.ShieldwallBrace) != 0 ? 0.62f : 0.80f;
            float attackerBraceMeleeBonus = (attacker.Upgrades & LineUpgradeFlags.ShieldwallBrace) != 0 ? 1.22f : 1.0f;

            // High-Ground + Shallow Ford Cliff Ambush in Drought!
            float rangerTerrainMult = 1.0f;
            if (zone.Elevation == ZoneElevation.HighPlateau || zone.Elevation == ZoneElevation.CentralCrown)
                rangerTerrainMult += 0.22f;
            if (CurrentClimate == ClimatePhase.Drought && (zone.IsShallowFordChoke || zone.Elevation == ZoneElevation.LowlandValley))
                rangerTerrainMult += zone.IsShallowFordChoke ? 0.35f : 0.18f;
            if ((attacker.Upgrades & LineUpgradeFlags.HighGroundVolley) != 0)
                rangerTerrainMult += 0.18f;

            float vanguardRaw = effVanguard * Config.VanguardDPS * attackerBraceMeleeBonus * starvationMult * dt;
            float rangerRaw = (effRanger * Config.RangerDPS * rangerTerrainMult * starvationMult + towerDPS) * dt;
            float raiderRaw = effRaider * Config.RaiderDPS * starvationMult * dt;

            float dmgToVanguard = 0f, dmgToRanger = 0f, dmgToRaider = 0f;

            if (defender.RaiderCount > 0 && defender.VanguardCount == 0)
                dmgToRaider += vanguardRaw * 2.15f;
            else if (defender.VanguardCount > 0)
            {
                dmgToVanguard += vanguardRaw * 0.75f * shieldwallFrontalMitigation;
                if (defender.RaiderCount > 0) dmgToRaider += vanguardRaw * 0.55f * 2.15f;
            }
            else
                dmgToRanger += vanguardRaw * 1.15f;

            if (defender.VanguardCount > 0)
            {
                dmgToVanguard += rangerRaw * 1.65f * 0.75f;
                if (defender.RaiderCount > 0) dmgToRaider += rangerRaw * 0.25f;
            }
            else if (defender.RangerCount > 0)
                dmgToRanger += rangerRaw;
            else
                dmgToRaider += rangerRaw * 0.85f;

            float blockedShare = defenderScreenRatio;
            float flankBreakthroughShare = 1.0f - defenderScreenRatio;

            if (defender.VanguardCount > 0)
                dmgToVanguard += raiderRaw * blockedShare * 0.48f * shieldwallFrontalMitigation;

            if (defender.RangerCount > 0)
                dmgToRanger += raiderRaw * flankBreakthroughShare * 2.25f;
            else if (defender.RaiderCount > 0)
                dmgToRaider += raiderRaw * flankBreakthroughShare;
            else if (defender.VanguardCount > 0)
                dmgToVanguard += raiderRaw * flankBreakthroughShare * 0.55f;

            if (defenderTHHere && flankBreakthroughShare > 0.4f && defender.THState != TownHallState.Deployed)
            {
                float raidMult = (attacker.Upgrades & LineUpgradeFlags.TorchRaid) != 0 ? 1.3f : 1.0f;
                defender.TownHallHP -= raiderRaw * flankBreakthroughShare * 0.85f * raidMult;
            }

            defender.VanguardDamageAccumulator += dmgToVanguard / defenderResilience;
            defender.RangerDamageAccumulator += dmgToRanger / defenderResilience;
            defender.RaiderDamageAccumulator += dmgToRaider / defenderResilience;
        }

        private void ApplyPlayerCasualties(SimPlayerState p)
        {
            if (p.VanguardCount > 0 && p.VanguardDamageAccumulator >= Config.VanguardHP)
            {
                int lost = Math.Min(p.VanguardCount, (int)(p.VanguardDamageAccumulator / Config.VanguardHP));
                p.VanguardCount -= lost;
                p.VanguardDamageAccumulator -= lost * Config.VanguardHP;
            }
            else if (p.VanguardCount == 0) p.VanguardDamageAccumulator = 0f;

            if (p.RangerCount > 0 && p.RangerDamageAccumulator >= Config.RangerHP)
            {
                int lost = Math.Min(p.RangerCount, (int)(p.RangerDamageAccumulator / Config.RangerHP));
                p.RangerCount -= lost;
                p.RangerDamageAccumulator -= lost * Config.RangerHP;
            }
            else if (p.RangerCount == 0) p.RangerDamageAccumulator = 0f;

            if (p.RaiderCount > 0 && p.RaiderDamageAccumulator >= Config.RaiderHP)
            {
                int lost = Math.Min(p.RaiderCount, (int)(p.RaiderDamageAccumulator / Config.RaiderHP));
                p.RaiderCount -= lost;
                p.RaiderDamageAccumulator -= lost * Config.RaiderHP;
            }
            else if (p.RaiderCount == 0) p.RaiderDamageAccumulator = 0f;
        }

        private static float EffectiveLineUnits(int count, int frontageWidth, float reserveEfficiency)
        {
            if (count <= frontageWidth) return count;
            return frontageWidth + (count - frontageWidth) * reserveEfficiency;
        }

        private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);

        public MatchResult BuildResult(int seed, int winnerId)
        {
            int relocs = 0, subs = 0, drowned = 0, v = 0, r = 0, rd = 0;
            foreach (SimPlayerState p in Players)
            {
                relocs += p.RelocationCount;
                subs += p.SubEventsClaimed;
                drowned += p.UnitsDrownedInFlood;
                v += p.TotalVanguardsTrained;
                r += p.TotalRangersTrained;
                rd += p.TotalRaidersTrained;
            }

            return new MatchResult
            {
                Seed = seed,
                WinnerPlayerId = winnerId,
                WinnerArchetype = Players[winnerId].Archetype,
                EarlyLeaderId = _earlyLeaderId >= 0 ? _earlyLeaderId : winnerId,
                WinnerRankEarly = _recordedEarlySnapshot ? _rankEarly[winnerId] : 0,
                MatchDurationSeconds = ElapsedTime,
                FinalWaterTier = PermanentWaterTier,
                TotalRelocations = relocs,
                TotalSubEventsClaimed = subs,
                TotalUnitsDrowned = drowned,
                TotalVanguards = v,
                TotalRangers = r,
                TotalRaiders = rd
            };
        }
    }
}
