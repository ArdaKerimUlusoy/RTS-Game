using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using RTS.Simulation;

namespace RTS.Gameplay
{
    /// <summary>
    /// Server-authoritative NGO Match & Climate Director:
    /// - Syncs 4-player 3-resource economies, Upkeep brackets, Starvation & Line Upgrades
    /// - Runs the 2-3 min Climate Cycle (Scout -> Temperate -> Drought -> Winter -> Flood -> 2x Retreat)
    /// - Emits Northgard-style 45s Early Warnings & raises baseline Island Sea Level each Flood
    /// - Spawns dynamic Sub-Events (Muffalo Migration, Frozen Caravan, High-Tide Driftwood)
    /// - Handles RPC commands from Host & Multiplayer Clients + drives RealtimeSkirmishAI for AI slots
    /// </summary>
    public class RTSMatchManager : NetworkBehaviour
    {
        public static RTSMatchManager Instance { get; private set; }

        [Header("Registered NGO Prefabs")]
        public GameObject UnitPrefab;
        public GameObject TownHallPrefab;
        public GameObject YurtPrefab;
        public GameObject WarCampPrefab;
        public GameObject HearthPrefab;
        public GameObject WatchtowerPrefab;
        public GameObject ResourceNodePrefab;
        public GameObject SubEventPrefab;

        [Header("Match Settings")]
        public int MatchSeed = 2026;
        public bool SpectateAllAI = false;

        public NetworkList<NetPlayerEconomyState> PlayersNet;
        public NetworkVariable<NetClimateState> ClimateNet = new NetworkVariable<NetClimateState>();

        public SimBalanceConfig Config { get; private set; } = new SimBalanceConfig();
        public ClimatePhase CurrentPhase => (ClimatePhase)ClimateNet.Value.CurrentPhase;

        private readonly Dictionary<ulong, int> _clientToTeam = new Dictionary<ulong, int>();
        private RealtimeSkirmishAI[] _skirmishAIs;
        private int _climateCycleIdx;
        private float _subEventCooldown = 78f;
        private bool _matchInitialized;
        private int _lastHarvestAnnouncedTeam = -1;

        // ~20-Minute Paced Season Sequence: Temperate breathing windows between Major Crisis Waves!
        private readonly ClimatePhase[] _climateSequence =
        {
            ClimatePhase.Temperate,
            ClimatePhase.Drought,
            ClimatePhase.Temperate,
            ClimatePhase.WinterFreeze,
            ClimatePhase.Temperate,
            ClimatePhase.Flood,
            ClimatePhase.FloodRetreat2x,
            ClimatePhase.Temperate,
            ClimatePhase.Drought,
            ClimatePhase.WinterFreeze,
            ClimatePhase.Flood,
            ClimatePhase.Temperate,
            ClimatePhase.Flood
        };

        private void Awake()
        {
            Instance = this;
            PlayersNet = new NetworkList<NetPlayerEconomyState>();
        }

        public override void OnNetworkSpawn()
        {
            Instance = this;
            ClimateNet.OnValueChanged += OnClimateStateChanged;

            if (IsServer)
            {
                NetworkManager.Singleton.OnClientConnectedCallback += OnClientConnected;
                InitializeServerMatch();
            }
            else
            {
                ApplyClimateToTerrain(ClimateNet.Value);
            }
        }

        public override void OnNetworkDespawn()
        {
            ClimateNet.OnValueChanged -= OnClimateStateChanged;
            if (IsServer && NetworkManager.Singleton != null)
            {
                NetworkManager.Singleton.OnClientConnectedCallback -= OnClientConnected;
            }
        }

        private void OnClimateStateChanged(NetClimateState prev, NetClimateState next)
        {
            ApplyClimateToTerrain(next);
        }

        private void ApplyClimateToTerrain(NetClimateState state)
        {
            if (IslandTerrainRuntime.Instance != null)
            {
                IslandTerrainRuntime.Instance.ApplyClimateVisualsAndGeometry(
                    (ClimatePhase)state.CurrentPhase,
                    state.PermanentWaterTier,
                    state.TargetWaterHeight);
            }
        }

        private void OnClientConnected(ulong clientId)
        {
            if (!IsServer || !_matchInitialized) return;
            if (_clientToTeam.ContainsKey(clientId)) return;

            // BUGFIX: the Host's own connect callback arrives AFTER InitializeServerMatch().
            // In "Watch 4 AI" mode the host is a spectator, so it must NOT steal an AI slot
            // (previously it converted T1 into an uncontrolled "human" team that never played).
            if (clientId == Unity.Netcode.NetworkManager.ServerClientId) return;

            // Convert the next available AI slot into a Human Multiplayer slot!
            for (int i = 0; i < PlayersNet.Count; i++)
            {
                NetPlayerEconomyState p = PlayersNet[i];
                if (p.IsAI && !p.IsEliminated)
                {
                    p.IsAI = false;
                    PlayersNet[i] = p;
                    _clientToTeam[clientId] = i;
                    _skirmishAIs[i] = null;
                    break;
                }
            }
        }

        public int GetLocalPlayerTeamId()
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsListening)
                return 0;
            if (SpectateAllAI && IsServer)
                return -1; // Spectator camera
            ulong localId = NetworkManager.Singleton.LocalClientId;
            if (IsServer && _clientToTeam.TryGetValue(localId, out int serverMapped))
                return serverMapped;
            return Mathf.Clamp((int)localId, 0, 3);
        }

        private void InitializeServerMatch()
        {
            _matchInitialized = true;
            PlayersNet.Clear();
            _clientToTeam.Clear();
            _skirmishAIs = new RealtimeSkirmishAI[4];

            // Map currently connected clients (e.g. Host = slot 0 unless SpectateAllAI)
            int nextHumanSlot = 0;
            if (!SpectateAllAI)
            {
                foreach (ulong cid in NetworkManager.Singleton.ConnectedClientsIds)
                {
                    if (nextHumanSlot < 4)
                    {
                        _clientToTeam[cid] = nextHumanSlot++;
                    }
                }
            }

            AIArchetype[] defaultArchetypes =
            {
                AIArchetype.Warlord,
                AIArchetype.Outrider,
                AIArchetype.Highlander,
                AIArchetype.NomadKing
            };

            for (int i = 0; i < 4; i++)
            {
                bool isHuman = _clientToTeam.ContainsValue(i);
                AIArchetype arch = defaultArchetypes[i];
                PlayersNet.Add(new NetPlayerEconomyState
                {
                    PlayerId = i,
                    IsAI = !isHuman,
                    Archetype = (int)arch,
                    IsEliminated = false,
                    Food = Config.StartingResources.Food,
                    Timber = Config.StartingResources.Timber,
                    GoldCoal = Config.StartingResources.GoldCoal,
                    CurrentSupply = 4.25f,
                    SupplyCap = Config.BaseTownHallSupply,
                    UpkeepMultiplier = 1.0f,
                    IsStarving = false,
                    UpgradesMask = 0
                });

                if (!isHuman)
                {
                    _skirmishAIs[i] = new RealtimeSkirmishAI(i, arch, MatchSeed + i * 131);
                }
            }

            // Initialize Climate State (00 Scout & Free Setup)
            NetClimateState initClimate = new NetClimateState
            {
                CurrentPhase = (int)ClimatePhase.ScoutSetup,
                NextPhase = (int)_climateSequence[0],
                PhaseDuration = Config.ScoutDuration,
                PhaseTimeRemaining = Config.ScoutDuration,
                EarlyWarningActive = false,
                PermanentWaterTier = 0,
                TargetWaterHeight = IslandTerrainRuntime.ComputeTargetWaterHeight(ClimatePhase.ScoutSetup, 0),
                ActiveSubEvent = (int)SubEventType.None,
                WinnerPlayerId = -1
            };
            ClimateNet.Value = initClimate;
            ApplyClimateToTerrain(initClimate);

            ServerSpawnSeededResourceNodes();
            ServerSpawnStartingForces();
        }

        private void ServerSpawnSeededResourceNodes()
        {
            if (ResourceNodePrefab == null || IslandTerrainRuntime.Instance == null) return;

            List<ResourceNodeState> seeded = IslandTerrainRuntime.Instance.Topology.GenerateSeededResources(MatchSeed);
            foreach (ResourceNodeState s in seeded)
            {
                Vector3 zoneCenter = IslandTerrainRuntime.Instance.GetZoneWorldCenter(s.ZoneId);
                Vector3 pos = zoneCenter + new Vector3(s.LocalOffsetX, 0f, s.LocalOffsetZ);
                pos = IslandTerrainRuntime.Instance.SnapToWalkableNavMesh(pos, 26f);

                GameObject go = Instantiate(ResourceNodePrefab, pos, Quaternion.identity);
                NetworkObject netObj = go.GetComponent<NetworkObject>();
                NetworkResourceNode node = go.GetComponent<NetworkResourceNode>();
                netObj.Spawn(true);

                node.ZoneId.Value = s.ZoneId;
                node.NodeResourceType.Value = (int)s.Type;
                node.YieldMultiplier.Value = s.BaseYieldMultiplier;
                node.IsSpecialContestNode.Value = s.IsContestSpecialNode;
                node.IsShoreBoomNode.Value = s.IsShoreBoomNode;
                node.RefreshVisuals();
            }
        }

        private void ServerSpawnStartingForces()
        {
            if (IslandTerrainRuntime.Instance == null) return;

            int[] startZones = { 0, 1, 2, 3 }; // NW, SW, NE, SE Outer Coast scout starts
            for (int pid = 0; pid < 4; pid++)
            {
                Vector3 basePos = IslandTerrainRuntime.Instance.GetZoneWorldCenter(startZones[pid]);
                basePos.y = IslandTerrainRuntime.Instance.SampleWalkableSurfaceY(basePos);

                if (TownHallPrefab != null)
                {
                    GameObject thGo = Instantiate(TownHallPrefab, basePos, Quaternion.identity);
                    thGo.GetComponent<NetworkObject>().Spawn(true);
                    thGo.GetComponent<NetworkBuilding>().ServerInitialize(pid, BuildingType.TownHall, basePos);
                }

                // Starting Squad: 1 Fast Scout Rider (with Radar Ring & Pennant!) + 2 Kalkanli + 1 Okcu
                ServerSpawnUnit(pid, UnitType.Raider, basePos + new Vector3(0f, 0f, 5.2f), isScout: true);
                ServerSpawnUnit(pid, UnitType.Vanguard, basePos + new Vector3(3.5f, 0f, 2f));
                ServerSpawnUnit(pid, UnitType.Vanguard, basePos + new Vector3(3.5f, 0f, -2f));
                ServerSpawnUnit(pid, UnitType.Ranger, basePos + new Vector3(-3.0f, 0f, 2f));
            }
        }

        public NetworkUnit ServerSpawnUnit(int teamId, UnitType role, Vector3 pos, bool isScout = false)
        {
            if (!IsServer || UnitPrefab == null) return null;
            if (IslandTerrainRuntime.Instance != null)
                pos.y = IslandTerrainRuntime.Instance.SampleWalkableSurfaceY(pos);

            GameObject go = Instantiate(UnitPrefab, pos, Quaternion.identity);
            go.GetComponent<NetworkObject>().Spawn(true);
            NetworkUnit unit = go.GetComponent<NetworkUnit>();
            unit.ServerInitialize(teamId, role, pos, isScout);
            return unit;
        }

        // =====================================================================
        // SPECTATOR NARRATION: server tells every client "what just happened"
        // (training, construction, captures, outposts, upgrades, migrations...)
        // =====================================================================

        public void ServerAnnounce(MatchEventKind kind, int teamId, int arg, Vector3 worldPos)
        {
            if (!IsServer || !IsSpawned) return;
            AnnounceRpc((int)kind, teamId, arg, worldPos);
        }

        [Rpc(SendTo.ClientsAndHost)]
        private void AnnounceRpc(int kind, int teamId, int arg, Vector3 worldPos)
        {
            if (MatchNarrator.Instance != null)
                MatchNarrator.Instance.OnMatchEvent((MatchEventKind)kind, teamId, arg, worldPos);
        }

        public void ServerSetPlayerIntent(int teamId, AIActionIntent intent)
        {
            if (!IsServer || teamId < 0 || teamId >= PlayersNet.Count) return;
            NetPlayerEconomyState ps = PlayersNet[teamId];
            if (ps.IntentCode != (int)intent)
            {
                ps.IntentCode = (int)intent;
                PlayersNet[teamId] = ps;
            }
        }

        private void Update()
        {
            if (!IsServer || !IsSpawned || !_matchInitialized) return;
            if (ClimateNet.Value.WinnerPlayerId >= 0) return;

            float dt = Time.deltaTime;
            ServerTickClimateAndSubEvents(dt);
            ServerTickResourceNodesAndEconomy(dt);
            ServerTickSkirmishAIs(dt);
            ServerCheckWinCondition();
        }

        private void ServerTickClimateAndSubEvents(float dt)
        {
            NetClimateState c = ClimateNet.Value;
            c.PhaseTimeRemaining -= dt;

            // Give extra 62s Early Warning before the Final Great Flood (Sea Tier 3 = 9.20m)
            // so High Plateau teams have plenty of time to cross the Stone Bridges & Causeways to Central Crown!
            bool nextIsFinalGreatFlood = ((ClimatePhase)c.NextPhase == ClimatePhase.Flood) && (c.PermanentWaterTier >= 2);
            float warningLead = nextIsFinalGreatFlood ? Mathf.Max(Config.EarlyWarningLeadTime, 62f) : Config.EarlyWarningLeadTime;

            c.EarlyWarningActive = ((ClimatePhase)c.CurrentPhase != ClimatePhase.ScoutSetup) &&
                                   ((ClimatePhase)c.NextPhase != ClimatePhase.Temperate) &&
                                   (c.PhaseTimeRemaining <= warningLead);

            if (c.PhaseTimeRemaining <= 0f)
            {
                ClimatePhase prev = (ClimatePhase)c.CurrentPhase;
                ClimatePhase next = (ClimatePhase)c.NextPhase;
                c.CurrentPhase = (int)next;

                if (prev == ClimatePhase.Flood)
                {
                    c.PermanentWaterTier = Mathf.Min(2, c.PermanentWaterTier + 1);
                }
                else if (next == ClimatePhase.Flood && _climateCycleIdx >= _climateSequence.Length - 1)
                {
                    c.PermanentWaterTier = 3;
                }

                _climateCycleIdx++;
                c.NextPhase = (int)_climateSequence[Mathf.Min(_climateCycleIdx, _climateSequence.Length - 1)];
                c.PhaseDuration = next == ClimatePhase.Temperate ? Config.TemperateDuration
                                : next == ClimatePhase.FloodRetreat2x ? Config.FloodRetreatDuration
                                : Config.CrisisDuration;
                c.PhaseTimeRemaining = c.PhaseDuration;
                c.EarlyWarningActive = false;
                c.TargetWaterHeight = IslandTerrainRuntime.ComputeTargetWaterHeight(next, c.PermanentWaterTier);
            }

            // Dynamic Sub-Events (Muffalo Migration, Frozen Caravan, High-Tide Driftwood)
            if ((ClimatePhase)c.CurrentPhase != ClimatePhase.ScoutSetup)
            {
                if ((SubEventType)c.ActiveSubEvent == SubEventType.None)
                {
                    _subEventCooldown -= dt;
                    if (_subEventCooldown <= 0f)
                    {
                        ServerTriggerSubEvent(ref c);
                    }
                }
                else
                {
                    c.SubEventTimer -= dt;
                    if (c.SubEventIsWarning)
                    {
                        if (c.SubEventTimer <= 0f)
                        {
                            c.SubEventIsWarning = false;
                            c.SubEventTimer = 42f;
                            ServerSpawnSubEventActor(ref c);
                        }
                    }
                    else
                    {
                        if (NetworkSubEventActor.ActiveInstance != null)
                        {
                            c.SubEventWorldPos = NetworkSubEventActor.ActiveInstance.transform.position;
                            ServerHarvestSubEvent(ref c, dt);
                        }

                        if (c.SubEventTimer <= 0f || (NetworkSubEventActor.ActiveInstance != null && NetworkSubEventActor.ActiveInstance.RemainingValue.Value <= 0.5f))
                        {
                            if (NetworkSubEventActor.ActiveInstance != null && NetworkSubEventActor.ActiveInstance.IsSpawned)
                                NetworkSubEventActor.ActiveInstance.NetworkObject.Despawn(true);

                            c.ActiveSubEvent = (int)SubEventType.None;
                            _subEventCooldown = 78f;
                            _lastHarvestAnnouncedTeam = -1;
                        }
                    }
                }
            }

            ClimateNet.Value = c;
        }

        private void ServerTriggerSubEvent(ref NetClimateState c)
        {
            ClimatePhase phase = (ClimatePhase)c.CurrentPhase;
            int spawnZone = MatchSimulator.CentralCrownZoneId;

            if (phase == ClimatePhase.WinterFreeze)
            {
                c.ActiveSubEvent = (int)SubEventType.FrozenCaravan;
                spawnZone = MatchSimulator.CentralCrownZoneId;
            }
            else if (phase == ClimatePhase.Flood)
            {
                c.ActiveSubEvent = (int)SubEventType.HighTideDriftwood;
                spawnZone = Random.value < 0.5f ? 14 : 15; // North or South Stone Bridge
            }
            else
            {
                c.ActiveSubEvent = (int)SubEventType.MuffaloMigration;
                int[] valleys = { 4, 5, 6, 7 };
                spawnZone = c.PermanentWaterTier >= 2 ? MatchSimulator.CentralCrownZoneId : valleys[Random.Range(0, valleys.Length)];
            }

            c.SubEventIsWarning = true;
            c.SubEventTimer = 26f;
            if (IslandTerrainRuntime.Instance != null)
                c.SubEventWorldPos = IslandTerrainRuntime.Instance.GetZoneWorldCenter(spawnZone);
        }

        private void ServerSpawnSubEventActor(ref NetClimateState c)
        {
            if (SubEventPrefab == null || IslandTerrainRuntime.Instance == null) return;

            Vector3 spawnPos = IslandTerrainRuntime.Instance.SnapToWalkableNavMesh(c.SubEventWorldPos, 28f);

            GameObject go = Instantiate(SubEventPrefab, spawnPos, Quaternion.identity);
            go.GetComponent<NetworkObject>().Spawn(true);
            NetworkSubEventActor actor = go.GetComponent<NetworkSubEventActor>();
            actor.EventType.Value = c.ActiveSubEvent;
            actor.RemainingValue.Value = 175f;
            actor.SyncedDestination.Value = IslandTerrainRuntime.Instance.GetZoneWorldCenter(MatchSimulator.CentralCrownZoneId);
        }

        private void ServerHarvestSubEvent(ref NetClimateState c, float dt)
        {
            NetworkSubEventActor actor = NetworkSubEventActor.ActiveInstance;
            if (actor == null) return;

            int teamsPresent = 0;
            int soleTeam = -1;
            float rSq = actor.HarvestRadius * actor.HarvestRadius;

            for (int p = 0; p < 4; p++)
            {
                bool hasUnit = false;
                for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
                {
                    NetworkUnit u = NetworkUnit.AllUnits[i];
                    if (u != null && u.IsSpawned && u.OwnerTeamId.Value == p &&
                        (u.transform.position - actor.transform.position).sqrMagnitude <= rSq)
                    {
                        hasUnit = true;
                        break;
                    }
                }
                if (hasUnit)
                {
                    teamsPresent++;
                    soleTeam = p;
                }
            }

            if (teamsPresent != 1 || soleTeam < 0) return;

            if (soleTeam != _lastHarvestAnnouncedTeam)
            {
                _lastHarvestAnnouncedTeam = soleTeam;
                ServerAnnounce(MatchEventKind.SubEventHarvest, soleTeam, c.ActiveSubEvent, actor.transform.position);
            }

            float extract = Mathf.Min(actor.RemainingValue.Value, 15f * dt);
            actor.RemainingValue.Value -= extract;

            NetPlayerEconomyState ps = PlayersNet[soleTeam];
            SubEventType sType = (SubEventType)c.ActiveSubEvent;
            if (sType == SubEventType.MuffaloMigration)
            {
                ps.Food += extract * 1.4f;
                ps.GoldCoal += extract * 0.35f;
                ps.UpkeepReliefTimer = Mathf.Max(ps.UpkeepReliefTimer, 35f);
            }
            else if (sType == SubEventType.FrozenCaravan)
            {
                ps.GoldCoal += extract * 1.35f;
                ps.Timber += extract * 0.5f;
            }
            else if (sType == SubEventType.HighTideDriftwood)
            {
                ps.Timber += extract * 1.25f;
                ps.GoldCoal += extract * 0.7f;
                ps.PackSpeedTimer = Mathf.Max(ps.PackSpeedTimer, 45f);
            }
            PlayersNet[soleTeam] = ps;
        }

        private void ServerTickResourceNodesAndEconomy(float dt)
        {
            for (int i = 0; i < NetworkResourceNode.AllNodes.Count; i++)
            {
                if (NetworkResourceNode.AllNodes[i] != null)
                    NetworkResourceNode.AllNodes[i].ServerTickCapture(dt);
            }

            if (CurrentPhase == ClimatePhase.ScoutSetup)
                return;

            int leaderId = EvaluateLeaderId();

            for (int pid = 0; pid < PlayersNet.Count; pid++)
            {
                NetPlayerEconomyState ps = PlayersNet[pid];
                if (ps.IsEliminated) continue;

                if (ps.UpkeepReliefTimer > 0f) ps.UpkeepReliefTimer = Mathf.Max(0f, ps.UpkeepReliefTimer - dt);
                if (ps.PackSpeedTimer > 0f) ps.PackSpeedTimer = Mathf.Max(0f, ps.PackSpeedTimer - dt);

                // Recompute live Supply & SupplyCap
                int yurtCount = 0;
                int hearthCount = 0;
                bool hasDeployedTH = false;

                for (int b = 0; b < NetworkBuilding.AllBuildings.Count; b++)
                {
                    NetworkBuilding bld = NetworkBuilding.AllBuildings[b];
                    if (bld == null || !bld.IsSpawned || bld.OwnerTeamId.Value != pid) continue;
                    if (bld.BType == BuildingType.TownHall && bld.CurrentTHState == TownHallState.Deployed)
                        hasDeployedTH = true;
                    else if (bld.BType == BuildingType.NomadYurt && bld.CurrentTHState == TownHallState.Deployed)
                        yurtCount++;
                    else if (bld.BType == BuildingType.Hearth)
                        hearthCount++;
                }

                float supply = 0f;
                for (int u = 0; u < NetworkUnit.AllUnits.Count; u++)
                {
                    NetworkUnit unit = NetworkUnit.AllUnits[u];
                    if (unit == null || !unit.IsSpawned || unit.OwnerTeamId.Value != pid) continue;
                    supply += unit.Role == UnitType.Raider ? Config.RaiderSupply : 1.0f;
                }

                ps.CurrentSupply = supply;
                ps.SupplyCap = Mathf.Min(Config.MaxSupplyCap, Config.BaseTownHallSupply + yurtCount * Config.YurtSupplyBonus);

                bool isUnderdog = IsTeamUnderdog(pid);

                // Base Town Hall trickle + Underdog Nomad Scavenger bonus
                if (hasDeployedTH)
                {
                    float scav = isUnderdog ? 1.35f : 1.0f;
                    ps.Food += 1.6f * scav * dt;
                    ps.Timber += 1.5f * scav * dt;
                    ps.GoldCoal += 1.35f * scav * dt;
                }

                // Workerless Resource Outpost Income
                int centerNodes = 0;
                for (int n = 0; n < NetworkResourceNode.AllNodes.Count; n++)
                {
                    NetworkResourceNode node = NetworkResourceNode.AllNodes[n];
                    if (node == null || !node.IsSpawned || node.OwnerPlayerId.Value != pid || !node.HasOutpost.Value)
                        continue;
                    if (node.IsSubmerged())
                        continue;

                    if (node.IsSpecialContestNode.Value)
                        centerNodes++;

                    float baseRate = node.Type == ResourceType.Food ? Config.BaseFoodYield
                                   : node.Type == ResourceType.Timber ? Config.BaseTimberYield
                                   : Config.BaseGoldCoalYield;

                    float mult = ComputeNodeClimateMultiplier(pid, node);
                    float gain = baseRate * node.YieldMultiplier.Value * mult * dt;

                    if (node.Type == ResourceType.Food) ps.Food += gain;
                    else if (node.Type == ResourceType.Timber) ps.Timber += gain;
                    else ps.GoldCoal += gain;
                }

                // Hearth Winter fuel burn
                if (CurrentPhase == ClimatePhase.WinterFreeze && hearthCount > 0)
                {
                    float burn = hearthCount * 0.45f * dt;
                    if (ps.GoldCoal >= burn) ps.GoldCoal -= burn;
                    else ps.Timber = Mathf.Max(0f, ps.Timber - burn * 1.3f);
                }

                // Anti-Snowball Tiered Army Upkeep
                float bracket = supply <= Config.Bracket1Supply ? 1.0f
                              : supply <= Config.Bracket2Supply ? Config.Bracket2Multiplier
                              : Config.Bracket3Multiplier;

                float winterMult = CurrentPhase == ClimatePhase.WinterFreeze
                    ? (hearthCount > 0 || ps.GoldCoal > 60f ? 1.15f : 1.50f)
                    : 1.0f;

                float relief = ps.UpkeepReliefTimer > 0f ? 0.55f : 1.0f;
                float underdogMult = isUnderdog ? Config.UnderdogUpkeepDiscount : 1.0f;
                float yurtRelief = Mathf.Max(0.85f, 1.0f - yurtCount * 0.025f);

                ps.UpkeepMultiplier = bracket * winterMult * relief * underdogMult;
                float upkeep = supply * Config.BaseUpkeepPerSupply * ps.UpkeepMultiplier * yurtRelief * dt;
                ps.Food = Mathf.Max(0f, ps.Food - upkeep);

                // Leader N-1 Center Maintenance Overhead
                if (centerNodes >= 2 && pid == leaderId)
                {
                    float tax = (centerNodes - 1) * Config.CenterNodeMaintenancePerSec * dt;
                    ps.GoldCoal = Mathf.Max(0f, ps.GoldCoal - tax * 0.6f);
                    ps.Food = Mathf.Max(0f, ps.Food - tax * 0.6f);
                }

                ps.IsStarving = ps.Food <= 0.05f && supply > 0.5f;
                PlayersNet[pid] = ps;
            }
        }

        public float ComputeNodeClimateMultiplier(int ownerId, NetworkResourceNode node)
        {
            switch (CurrentPhase)
            {
                case ClimatePhase.Drought:
                    if (node.IsSpecialContestNode.Value && node.Type == ResourceType.Food)
                        return 2.0f; // Oasis 2x!
                    if (node.Type == ResourceType.Food)
                        return 0.25f; // Home farms dry up!
                    if (node.Type == ResourceType.Timber)
                        return 0.65f;
                    return 1.0f;

                case ClimatePhase.WinterFreeze:
                    if (node.IsSpecialContestNode.Value && node.Type == ResourceType.GoldCoal)
                        return 2.0f; // Coal / Frozen Island 2x!
                    bool nearHearth = IsNearFriendlyHearth(ownerId, node.transform.position, 22f);
                    return nearHearth ? 0.95f : 0.50f;

                case ClimatePhase.Flood:
                    return node.transform.position.y >= IslandTerrainRuntime.HighPlateauY - 0.5f ? 1.45f : 0.0f;

                case ClimatePhase.FloodRetreat2x:
                    if (node.transform.position.y < IslandTerrainRuntime.HighPlateauY - 0.5f)
                        return 2.0f; // 2x Fertile Valley Retreat!
                    return 1.0f;

                default:
                    return 1.0f;
            }
        }

        public bool IsNearFriendlyHearth(int teamId, Vector3 pos, float radius)
        {
            float rSq = radius * radius;
            for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
            {
                NetworkBuilding b = NetworkBuilding.AllBuildings[i];
                if (b != null && b.IsSpawned && b.OwnerTeamId.Value == teamId && b.BType == BuildingType.Hearth)
                {
                    if ((b.transform.position - pos).sqrMagnitude <= rSq)
                        return true;
                }
            }
            return false;
        }

        private void ServerTickSkirmishAIs(float dt)
        {
            if (_skirmishAIs == null) return;
            for (int i = 0; i < _skirmishAIs.Length; i++)
            {
                if (_skirmishAIs[i] != null && !PlayersNet[i].IsEliminated)
                {
                    _skirmishAIs[i].TickServer(this, dt);
                }
            }
        }

        private void ServerCheckWinCondition()
        {
            int alive = 0;
            int lastTeam = -1;
            for (int i = 0; i < PlayersNet.Count; i++)
            {
                if (!PlayersNet[i].IsEliminated)
                {
                    alive++;
                    lastTeam = i;
                }
            }

            if (alive <= 1)
            {
                NetClimateState c = ClimateNet.Value;
                c.WinnerPlayerId = lastTeam >= 0 ? lastTeam : 0;
                ClimateNet.Value = c;
            }
        }

        public void ServerNotifyTownHallDestroyed(int teamId)
        {
            if (!IsServer || teamId < 0 || teamId >= PlayersNet.Count) return;
            NetPlayerEconomyState ps = PlayersNet[teamId];
            ps.IsEliminated = true;
            PlayersNet[teamId] = ps;
            ServerAnnounce(MatchEventKind.TeamEliminated, teamId, 0, Vector3.zero);

            // Despawn eliminated team's remaining units & buildings
            for (int i = NetworkUnit.AllUnits.Count - 1; i >= 0; i--)
            {
                if (NetworkUnit.AllUnits[i] != null && NetworkUnit.AllUnits[i].OwnerTeamId.Value == teamId)
                    NetworkUnit.AllUnits[i].NetworkObject.Despawn(true);
            }
            for (int i = NetworkBuilding.AllBuildings.Count - 1; i >= 0; i--)
            {
                if (NetworkBuilding.AllBuildings[i] != null && NetworkBuilding.AllBuildings[i].OwnerTeamId.Value == teamId)
                    NetworkBuilding.AllBuildings[i].NetworkObject.Despawn(true);
            }
        }

        public int EvaluateLeaderId()
        {
            int bestId = 0;
            float best = float.MinValue;
            for (int i = 0; i < PlayersNet.Count; i++)
            {
                float s = EvaluateTeamStanding(i);
                if (s > best)
                {
                    best = s;
                    bestId = i;
                }
            }
            return bestId;
        }

        public float EvaluateTeamStanding(int teamId)
        {
            if (teamId < 0 || teamId >= PlayersNet.Count || PlayersNet[teamId].IsEliminated)
                return -1000f;
            NetPlayerEconomyState ps = PlayersNet[teamId];
            float outposts = 0f;
            for (int i = 0; i < NetworkResourceNode.AllNodes.Count; i++)
            {
                var n = NetworkResourceNode.AllNodes[i];
                if (n != null && n.OwnerPlayerId.Value == teamId && n.HasOutpost.Value)
                    outposts += n.IsSpecialContestNode.Value ? 150f : 85f;
            }
            return (ps.Food + ps.Timber + ps.GoldCoal * 1.3f) * 0.4f + ps.CurrentSupply * 110f + outposts;
        }

        public bool IsTeamUnderdog(int teamId)
        {
            float myScore = EvaluateTeamStanding(teamId);
            int ahead = 0;
            for (int i = 0; i < PlayersNet.Count; i++)
            {
                if (i != teamId && !PlayersNet[i].IsEliminated && EvaluateTeamStanding(i) > myScore * 1.15f)
                    ahead++;
            }
            return ahead >= 2;
        }

        public float GetPlayerFood(int teamId) => (teamId >= 0 && teamId < PlayersNet.Count) ? PlayersNet[teamId].Food : 0f;
        public bool IsPlayerStarving(int teamId) => (teamId >= 0 && teamId < PlayersNet.Count) && PlayersNet[teamId].IsStarving;
        public LineUpgradeFlags GetPlayerUpgrades(int teamId) => (teamId >= 0 && teamId < PlayersNet.Count) ? (LineUpgradeFlags)PlayersNet[teamId].UpgradesMask : LineUpgradeFlags.None;

        public float GetNomadSpeedMultiplier(int teamId)
        {
            if (teamId < 0 || teamId >= PlayersNet.Count) return 1.0f;
            float mult = IsTeamUnderdog(teamId) ? Config.UnderdogRelocateSpeedMult : 1.0f;
            if (PlayersNet[teamId].PackSpeedTimer > 0f) mult *= 1.25f;
            return mult;
        }

        public float GetTrainTime(UnitType t)
        {
            return t == UnitType.Vanguard ? Config.VanguardTrainTime
                 : t == UnitType.Ranger ? Config.RangerTrainTime
                 : Config.RaiderTrainTime;
        }

        // =====================================================================
        // DETAILED REQUIREMENT & AFFORDABILITY DIAGNOSTICS (UI + SERVER)
        // =====================================================================

        public static string FormatMissingResources(NetPlayerEconomyState ps, ResourceBundle cost)
        {
            List<string> missing = new List<string>(3);
            if (ps.Food + 0.01f < cost.Food)
                missing.Add($"{Mathf.CeilToInt(cost.Food - ps.Food)} Erzak");
            if (ps.Timber + 0.01f < cost.Timber)
                missing.Add($"{Mathf.CeilToInt(cost.Timber - ps.Timber)} Odun");
            if (ps.GoldCoal + 0.01f < cost.GoldCoal)
                missing.Add($"{Mathf.CeilToInt(cost.GoldCoal - ps.GoldCoal)} Altın");
            return string.Join(", ", missing);
        }

        public bool CanQueueUnitDetailed(int teamId, UnitType unitType, out ResourceBundle cost, out string failReason)
        {
            cost = unitType == UnitType.Vanguard ? Config.VanguardCost
                 : unitType == UnitType.Ranger ? Config.RangerCost
                 : Config.RaiderCost;
            failReason = "";

            if (teamId < 0 || teamId >= PlayersNet.Count)
            {
                failReason = "İzleyici modundasın.";
                return false;
            }

            NetPlayerEconomyState ps = PlayersNet[teamId];
            if (ps.IsEliminated)
            {
                failReason = "Takımın elendi!";
                return false;
            }

            if (ps.Food < cost.Food || ps.Timber < cost.Timber || ps.GoldCoal < cost.GoldCoal)
            {
                failReason = $"Yetersiz Kaynak! Eksik: {FormatMissingResources(ps, cost)}";
                return false;
            }

            float neededSupply = unitType == UnitType.Raider ? Config.RaiderSupply : 1.0f;
            if (ps.CurrentSupply + neededSupply > ps.SupplyCap)
            {
                failReason = $"Nüfus Dolu ({ps.CurrentSupply:F0}/{ps.SupplyCap})! Nüfus sınırı için [Q] Çadır (35 Odun, +5 Nüfus) kur.";
                return false;
            }

            bool hasAnyProducer = false;
            bool hasDeployedProducer = false;
            bool hasQueueSlot = false;
            for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
            {
                NetworkBuilding b = NetworkBuilding.AllBuildings[i];
                if (b == null || !b.IsSpawned || b.OwnerTeamId.Value != teamId) continue;
                if (b.BType == BuildingType.TownHall || b.BType == BuildingType.WarCamp)
                {
                    hasAnyProducer = true;
                    if (b.CurrentTHState == TownHallState.Deployed)
                    {
                        hasDeployedProducer = true;
                        if (b.CraftQueueCount.Value < 4)
                            hasQueueSlot = true;
                    }
                }
            }

            if (!hasAnyProducer)
            {
                failReason = "Ana Kamp veya Savaş Kampı yok!";
                return false;
            }
            if (!hasDeployedProducer)
            {
                failReason = "Ana Kamp şu an göç halinde! Asker eğitmek için kampın kurulmasını bekle.";
                return false;
            }
            if (!hasQueueSlot)
            {
                failReason = "Üretim sırası dolu (4/4)! Ek sıra için [T] Savaş Kampı kur.";
                return false;
            }

            return true;
        }

        public bool CanConstructBuildingDetailed(int teamId, BuildingType bType, out ResourceBundle cost, out string failReason)
        {
            cost = bType == BuildingType.NomadYurt ? Config.YurtCost
                 : bType == BuildingType.ResourceOutpost ? Config.OutpostCost
                 : bType == BuildingType.WarCamp ? Config.WarCampCost
                 : bType == BuildingType.Hearth ? Config.HearthCost
                 : Config.WatchtowerCost;
            failReason = "";

            if (teamId < 0 || teamId >= PlayersNet.Count)
            {
                failReason = "İzleyici modundasın.";
                return false;
            }

            NetPlayerEconomyState ps = PlayersNet[teamId];
            if (ps.IsEliminated)
            {
                failReason = "Takımın elendi!";
                return false;
            }

            if (bType == BuildingType.WarCamp)
            {
                int currentCamps = 0;
                for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
                {
                    var b = NetworkBuilding.AllBuildings[i];
                    if (b != null && b.IsSpawned && b.OwnerTeamId.Value == teamId && b.BType == BuildingType.WarCamp)
                        currentCamps++;
                }
                if (currentCamps >= Config.MaxWarCamps)
                {
                    failReason = $"Maksimum {Config.MaxWarCamps} Savaş Kampı kurulabilir ({currentCamps}/{Config.MaxWarCamps})!";
                    return false;
                }
            }

            if (ps.Food < cost.Food || ps.Timber < cost.Timber || ps.GoldCoal < cost.GoldCoal)
            {
                failReason = $"Yetersiz Kaynak! Eksik: {FormatMissingResources(ps, cost)}";
                return false;
            }

            if (bType == BuildingType.ResourceOutpost)
            {
                int ownedTotal = 0;
                int freeOwned = 0;
                for (int i = 0; i < NetworkResourceNode.AllNodes.Count; i++)
                {
                    var n = NetworkResourceNode.AllNodes[i];
                    if (n == null || !n.IsSpawned || n.OwnerPlayerId.Value != teamId || n.IsSubmerged()) continue;
                    ownedTotal++;
                    if (!n.HasOutpost.Value)
                        freeOwned++;
                }

                if (freeOwned == 0)
                {
                    failReason = ownedTotal == 0
                        ? "Önce askerlerinle bir Kaynak Noktasında durup bölgeyi ele geçirmelisin!"
                        : "Ele geçirdiğin tüm kaynaklarda zaten Kaynak Kampı kurulu! Yeni bir kaynak noktası ele geçir.";
                    return false;
                }
            }

            return true;
        }

        public bool CanUnlockUpgradeDetailed(int teamId, LineUpgradeFlags flag, out ResourceBundle cost, out string failReason)
        {
            cost = Config.LineUpgradeCost;
            failReason = "";

            if (teamId < 0 || teamId >= PlayersNet.Count)
            {
                failReason = "İzleyici modundasın.";
                return false;
            }

            NetPlayerEconomyState ps = PlayersNet[teamId];
            if (((LineUpgradeFlags)ps.UpgradesMask & flag) != 0)
            {
                failReason = "Bu geliştirme zaten açıldı!";
                return false;
            }

            bool hasWarCamp = false;
            for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
            {
                var b = NetworkBuilding.AllBuildings[i];
                if (b != null && b.IsSpawned && b.OwnerTeamId.Value == teamId && b.BType == BuildingType.WarCamp)
                {
                    hasWarCamp = true;
                    break;
                }
            }
            if (!hasWarCamp)
            {
                failReason = "Geliştirme açmak için önce [T] Savaş Kampı (20 Erzak, 65 Odun, 25 Altın) kurmalısın!";
                return false;
            }

            if (ps.Food < cost.Food || ps.Timber < cost.Timber || ps.GoldCoal < cost.GoldCoal)
            {
                failReason = $"Yetersiz Kaynak! Eksik: {FormatMissingResources(ps, cost)}";
                return false;
            }

            return true;
        }

        [Rpc(SendTo.ClientsAndHost)]
        private void PlayerActionFeedbackRpc(int teamId, string message, bool isError)
        {
            if (GetLocalPlayerTeamId() == teamId && NorthgardHUD.Instance != null)
            {
                NorthgardHUD.Instance.ShowPlayerToast(message, isError);
            }
        }

        // =====================================================================
        // MULTIPLAYER NGO SERVER RPC COMMANDS (Used by Host, Clients & AI!)
        // =====================================================================

        [Rpc(SendTo.Server, RequireOwnership = false)]
        public void OrderFormationMoveRpc(int teamId, ulong[] unitNetworkIds, Vector3 destination)
        {
            List<NetworkUnit> selected = new List<NetworkUnit>();
            for (int i = 0; i < unitNetworkIds.Length; i++)
            {
                if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(unitNetworkIds[i], out NetworkObject no))
                {
                    NetworkUnit u = no.GetComponent<NetworkUnit>();
                    if (u != null && u.OwnerTeamId.Value == teamId)
                        selected.Add(u);
                }
            }

            // If right-clicking directly near a ResourceNode, form a tight capture perimeter inside the ring!
            bool nearNode = false;
            Vector3 nodePos = destination;
            for (int i = 0; i < NetworkResourceNode.AllNodes.Count; i++)
            {
                NetworkResourceNode n = NetworkResourceNode.AllNodes[i];
                if (n != null && n.IsSpawned && (n.transform.position - destination).sqrMagnitude <= 11f * 11f)
                {
                    nearNode = true;
                    nodePos = n.transform.position;
                    break;
                }
            }

            if (nearNode)
                InfantryFormationHelper.AssignNodeCaptureTargets(selected, nodePos);
            else
                InfantryFormationHelper.AssignFormationTargets(selected, destination);
        }

        [Rpc(SendTo.Server, RequireOwnership = false)]
        public void QueueUnitRpc(int teamId, int unitTypeInt)
        {
            UnitType uType = (UnitType)unitTypeInt;
            if (!CanQueueUnitDetailed(teamId, uType, out _, out string reason))
            {
                PlayerActionFeedbackRpc(teamId, reason, true);
                return;
            }
            if (ServerTryQueueUnit(teamId, uType) && CurrentPhase == ClimatePhase.ScoutSetup)
            {
                PlayerActionFeedbackRpc(teamId, "Asker sıraya alındı — 00 Keşif bitince üretim başlar!", false);
            }
        }

        public bool ServerTryQueueUnit(int teamId, UnitType unitType)
        {
            if (!IsServer || teamId < 0 || teamId >= PlayersNet.Count) return false;
            NetPlayerEconomyState ps = PlayersNet[teamId];
            if (ps.IsEliminated) return false;

            float neededSupply = unitType == UnitType.Raider ? Config.RaiderSupply : 1.0f;
            if (ps.CurrentSupply + neededSupply > ps.SupplyCap) return false;

            ResourceBundle cost = unitType == UnitType.Vanguard ? Config.VanguardCost
                                : unitType == UnitType.Ranger ? Config.RangerCost
                                : Config.RaiderCost;

            if (ps.Food < cost.Food || ps.Timber < cost.Timber || ps.GoldCoal < cost.GoldCoal)
                return false;

            // Pick least-busy Deployed Town Hall or War Camp
            NetworkBuilding bestProducer = null;
            int minQueue = int.MaxValue;
            for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
            {
                NetworkBuilding b = NetworkBuilding.AllBuildings[i];
                if (b == null || !b.IsSpawned || b.OwnerTeamId.Value != teamId) continue;
                if ((b.BType == BuildingType.TownHall || b.BType == BuildingType.WarCamp) &&
                    b.CurrentTHState == TownHallState.Deployed &&
                    b.QueuedCount < minQueue && b.QueuedCount < 4)
                {
                    minQueue = b.QueuedCount;
                    bestProducer = b;
                }
            }

            if (bestProducer == null) return false;

            if (!bestProducer.ServerEnqueueUnit(unitType, GetTrainTime(unitType)))
                return false;

            ps.Food -= cost.Food;
            ps.Timber -= cost.Timber;
            ps.GoldCoal -= cost.GoldCoal;
            PlayersNet[teamId] = ps;
            ServerAnnounce(MatchEventKind.UnitQueued, teamId, (int)unitType, bestProducer.transform.position);
            return true;
        }

        [Rpc(SendTo.Server, RequireOwnership = false)]
        public void ConstructBuildingRpc(int teamId, int buildingTypeInt, Vector3 targetPos)
        {
            BuildingType bType = (BuildingType)buildingTypeInt;
            if (!CanConstructBuildingDetailed(teamId, bType, out _, out string reason))
            {
                PlayerActionFeedbackRpc(teamId, reason, true);
                return;
            }
            if (!ServerTryConstructBuilding(teamId, bType, targetPos))
            {
                string posErr = bType == BuildingType.ResourceOutpost
                    ? "Tıkladığın yerin 25m yakınında ele geçirdiğin boş bir Kaynak Noktası yok!"
                    : "Bu noktaya bina kurulamaz (su altında veya geçersiz zemin)!";
                PlayerActionFeedbackRpc(teamId, posErr, true);
            }
        }

        public bool ServerTryConstructBuilding(int teamId, BuildingType bType, Vector3 targetPos)
        {
            if (!IsServer || teamId < 0 || teamId >= PlayersNet.Count) return false;
            NetPlayerEconomyState ps = PlayersNet[teamId];
            if (ps.IsEliminated) return false;

            if (bType == BuildingType.ResourceOutpost)
            {
                // Build Outpost on nearest owned un-outposted ResourceNode!
                NetworkResourceNode bestNode = null;
                float bestDist = 25f * 25f;
                for (int i = 0; i < NetworkResourceNode.AllNodes.Count; i++)
                {
                    var n = NetworkResourceNode.AllNodes[i];
                    if (n == null || !n.IsSpawned || n.OwnerPlayerId.Value != teamId || n.HasOutpost.Value || n.IsSubmerged())
                        continue;
                    float dSq = (n.transform.position - targetPos).sqrMagnitude;
                    if (dSq < bestDist)
                    {
                        bestDist = dSq;
                        bestNode = n;
                    }
                }

                if (bestNode == null) return false;
                if (ps.Timber < Config.OutpostCost.Timber || ps.GoldCoal < Config.OutpostCost.GoldCoal)
                    return false;

                ps.Timber -= Config.OutpostCost.Timber;
                ps.GoldCoal -= Config.OutpostCost.GoldCoal;
                PlayersNet[teamId] = ps;
                bestNode.HasOutpost.Value = true;
                ServerAnnounce(MatchEventKind.OutpostBuilt, teamId, (int)bestNode.Type, bestNode.transform.position);
                return true;
            }

            if (bType == BuildingType.WarCamp)
            {
                int currentCamps = 0;
                for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
                {
                    var b = NetworkBuilding.AllBuildings[i];
                    if (b != null && b.OwnerTeamId.Value == teamId && b.BType == BuildingType.WarCamp)
                        currentCamps++;
                }
                if (currentCamps >= Config.MaxWarCamps) return false;
            }

            ResourceBundle cost = bType == BuildingType.NomadYurt ? Config.YurtCost
                                : bType == BuildingType.WarCamp ? Config.WarCampCost
                                : bType == BuildingType.Hearth ? Config.HearthCost
                                : Config.WatchtowerCost;

            if (ps.Food < cost.Food || ps.Timber < cost.Timber || ps.GoldCoal < cost.GoldCoal)
                return false;

            GameObject prefab = bType == BuildingType.NomadYurt ? YurtPrefab
                              : bType == BuildingType.WarCamp ? WarCampPrefab
                              : bType == BuildingType.Hearth ? HearthPrefab
                              : WatchtowerPrefab;

            if (prefab == null) return false;

            if (IslandTerrainRuntime.Instance != null)
            {
                targetPos.y = IslandTerrainRuntime.Instance.SampleWalkableSurfaceY(targetPos);
                if (IslandTerrainRuntime.Instance.IsPositionSubmerged(targetPos))
                    return false;
            }

            ps.Food -= cost.Food;
            ps.Timber -= cost.Timber;
            ps.GoldCoal -= cost.GoldCoal;
            PlayersNet[teamId] = ps;

            GameObject go = Instantiate(prefab, targetPos, Quaternion.identity);
            go.GetComponent<NetworkObject>().Spawn(true);
            NetworkBuilding built = go.GetComponent<NetworkBuilding>();
            built.ServerInitialize(teamId, bType, targetPos);
            ServerAnnounce(MatchEventKind.BuildingBuilt, teamId, (int)bType, built.transform.position);
            return true;
        }

        [Rpc(SendTo.Server, RequireOwnership = false)]
        public void RelocateNomadCampRpc(int teamId, Vector3 destination)
        {
            ServerRelocateNomadCamp(teamId, destination);
        }

        public void ServerRelocateNomadCamp(int teamId, Vector3 destination)
        {
            if (!IsServer) return;
            if (IslandTerrainRuntime.Instance != null)
                destination = IslandTerrainRuntime.Instance.SnapToWalkableNavMesh(destination, 35f);

            NetworkBuilding hall = RTSPlayerController.FindTeamTownHall(teamId);
            if (hall != null)
            {
                if (hall.CurrentTHState == TownHallState.Deployed)
                {
                    Vector2 delta = new Vector2(hall.transform.position.x - destination.x, hall.transform.position.z - destination.z);
                    if (delta.sqrMagnitude < 9.0f * 9.0f && !hall.IsWaterlogged.Value)
                        return; // Already settled here: never pack up and resettle on the same spot!

                    ServerAnnounce(MatchEventKind.CampRelocating, teamId, 0, destination);
                }
                else
                {
                    Vector2 destDelta = new Vector2(hall.SyncedDestination.Value.x - destination.x, hall.SyncedDestination.Value.z - destination.z);
                    if (destDelta.sqrMagnitude < 7.5f * 7.5f)
                        return; // Already migrating to this destination!
                }
            }

            int followerTotal = 0;
            for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
            {
                NetworkBuilding fb = NetworkBuilding.AllBuildings[i];
                if (fb != null && fb.IsSpawned && fb.OwnerTeamId.Value == teamId &&
                    (fb.BType == BuildingType.NomadYurt || fb.BType == BuildingType.WarCamp))
                    followerTotal++;
            }

            int packIndex = 0;
            for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
            {
                NetworkBuilding b = NetworkBuilding.AllBuildings[i];
                if (b == null || !b.IsSpawned || b.OwnerTeamId.Value != teamId) continue;

                // Town Hall, Nomad Yurts & War Camps pack up with shrink/pop tweens and roll as a Caravan!
                if (b.BType == BuildingType.TownHall || b.BType == BuildingType.NomadYurt || b.BType == BuildingType.WarCamp)
                {
                    Vector3 offset = Vector3.zero;
                    if (b.BType != BuildingType.TownHall)
                    {
                        // Spread followers on rings around the new camp (old 6.5 m circle piled them on top of each other)
                        offset = BaseLayoutPlanner.MigrationOffset(packIndex, followerTotal, destination);
                        packIndex++;
                    }
                    b.ServerOrderRelocate(destination + offset, instantPlacement: false);
                }
            }

            if (CurrentPhase == ClimatePhase.ScoutSetup)
            {
                // Escort non-scout starting units alongside the rolling Nomad Caravan!
                List<NetworkUnit> escort = new List<NetworkUnit>();
                for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
                {
                    var u = NetworkUnit.AllUnits[i];
                    if (u != null && u.OwnerTeamId.Value == teamId && !u.IsScout.Value)
                        escort.Add(u);
                }
                InfantryFormationHelper.AssignFormationTargets(escort, destination + Vector3.forward * 4f, destination);
            }
        }

        [Rpc(SendTo.Server, RequireOwnership = false)]
        public void SalvageLowlandOutpostsRpc(int teamId)
        {
            int count = ServerSalvageLowlandOutposts(teamId);
            if (count > 0)
                PlayerActionFeedbackRpc(teamId, $"{count} alçak Kaynak Kampı söküldü (+%50 Odun ve Altın iade edildi)!", false);
            else
                PlayerActionFeedbackRpc(teamId, "Sökülecek alçak vadi/kıyı Kaynak Kampı bulunamadı.", true);
        }

        public int ServerSalvageLowlandOutposts(int teamId)
        {
            if (!IsServer || teamId < 0 || teamId >= PlayersNet.Count) return 0;
            NetPlayerEconomyState ps = PlayersNet[teamId];
            int salvaged = 0;

            // On Final Great Flood warning (PermanentWaterTier >= 2), even High Plateau outposts (8.4m) will drown at 9.2m!
            NetClimateState c = ClimateNet.Value;
            bool finalFloodSoon = c.PermanentWaterTier >= 2 &&
                                  ((ClimatePhase)c.CurrentPhase == ClimatePhase.Flood || (ClimatePhase)c.NextPhase == ClimatePhase.Flood);
            float salvageBelowY = finalFloodSoon
                ? IslandTerrainRuntime.CentralCrownY - 0.8f
                : IslandTerrainRuntime.HighPlateauY - 0.5f;

            for (int i = 0; i < NetworkResourceNode.AllNodes.Count; i++)
            {
                var n = NetworkResourceNode.AllNodes[i];
                if (n == null || !n.IsSpawned || n.OwnerPlayerId.Value != teamId || !n.HasOutpost.Value)
                    continue;
                if (n.transform.position.y < salvageBelowY)
                {
                    n.HasOutpost.Value = false;
                    ps.Timber += Config.OutpostCost.Timber * 0.5f;
                    ps.GoldCoal += Config.OutpostCost.GoldCoal * 0.5f;
                    salvaged++;
                }
            }

            if (salvaged > 0)
            {
                PlayersNet[teamId] = ps;
                NetworkBuilding th = RTSPlayerController.FindTeamTownHall(teamId);
                ServerAnnounce(MatchEventKind.OutpostsSalvaged, teamId, salvaged, th != null ? th.transform.position : Vector3.zero);
            }
            return salvaged;
        }

        [Rpc(SendTo.Server, RequireOwnership = false)]
        public void UnlockLineUpgradeRpc(int teamId, int upgradeFlagInt)
        {
            LineUpgradeFlags flag = (LineUpgradeFlags)upgradeFlagInt;
            if (!CanUnlockUpgradeDetailed(teamId, flag, out _, out string reason))
            {
                PlayerActionFeedbackRpc(teamId, reason, true);
                return;
            }
            ServerTryUnlockUpgrade(teamId, flag);
        }

        public bool ServerTryUnlockUpgrade(int teamId, LineUpgradeFlags flag)
        {
            if (!IsServer || teamId < 0 || teamId >= PlayersNet.Count) return false;
            NetPlayerEconomyState ps = PlayersNet[teamId];
            if (((LineUpgradeFlags)ps.UpgradesMask & flag) != 0) return false;

            bool hasWarCamp = false;
            for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
            {
                var b = NetworkBuilding.AllBuildings[i];
                if (b != null && b.OwnerTeamId.Value == teamId && b.BType == BuildingType.WarCamp)
                {
                    hasWarCamp = true;
                    break;
                }
            }
            if (!hasWarCamp) return false;

            ResourceBundle c = Config.LineUpgradeCost;
            if (ps.Food < c.Food || ps.Timber < c.Timber || ps.GoldCoal < c.GoldCoal)
                return false;

            ps.Food -= c.Food;
            ps.Timber -= c.Timber;
            ps.GoldCoal -= c.GoldCoal;
            ps.UpgradesMask |= (int)flag;
            PlayersNet[teamId] = ps;
            NetworkBuilding upTh = RTSPlayerController.FindTeamTownHall(teamId);
            ServerAnnounce(MatchEventKind.UpgradeUnlocked, teamId, (int)flag, upTh != null ? upTh.transform.position : Vector3.zero);
            return true;
        }
    }
}
