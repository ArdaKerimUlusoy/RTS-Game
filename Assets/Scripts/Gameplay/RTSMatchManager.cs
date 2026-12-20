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

        // ---- Pre-game lobby (AoE-style slots) ----
        public NetworkList<NetLobbySlot> LobbySlots;
        public NetworkVariable<bool> MatchStarted = new NetworkVariable<bool>(false);
        public NetworkVariable<int> LobbySeed = new NetworkVariable<int>(2026);
        public NetworkVariable<int> SidesPacked = new NetworkVariable<int>(TeamRelations.Pack(0, 1, 2, 3));
        public NetworkVariable<bool> SessionIsOnline = new NetworkVariable<bool>(false);
        public NetworkVariable<Unity.Collections.FixedString32Bytes> SessionCodeNet = new NetworkVariable<Unity.Collections.FixedString32Bytes>();
        public NetworkVariable<Unity.Collections.FixedString64Bytes> SessionNameNet = new NetworkVariable<Unity.Collections.FixedString64Bytes>();
        public NetworkVariable<float> MatchClock = new NetworkVariable<float>(0f);

        /// <summary>Game speed (1x / 2x / 4x). Only the host (server) writes it; every peer applies it to Time.timeScale.</summary>
        public NetworkVariable<float> GameSpeed = new NetworkVariable<float>(1f);

        /// <summary>Host only: change the match speed for everyone.</summary>
        public void ServerSetGameSpeed(float speed)
        {
            if (!IsServer || !IsSpawned) return;
            GameSpeed.Value = Mathf.Clamp(speed, 0.5f, 8f);
        }

        private void LateUpdate()
        {
            // Every peer follows the host's speed (a local single-player pause from the ESC menu keeps priority)
            if (!IsSpawned || NorthgardHUD.IsTimePaused) return;
            float want = MatchStarted.Value ? Mathf.Max(0.05f, GameSpeed.Value) : 1f;
            if (Mathf.Abs(Time.timeScale - want) > 0.001f) Time.timeScale = want;
        }

        /// <summary>Raised on every peer when the server sends a lobby / match notice (errors, "X joined"...).</summary>
        public static event System.Action<string, bool> LobbyNotice;

        public SimBalanceConfig Config { get; private set; } = new SimBalanceConfig();
        public ClimatePhase CurrentPhase => (ClimatePhase)ClimateNet.Value.CurrentPhase;

        private readonly Dictionary<ulong, int> _clientToTeam = new Dictionary<ulong, int>();
        private RealtimeSkirmishAI[] _skirmishAIs;
        private int _climateCycleIdx;
        private float _subEventCooldown = 78f;
        private bool _matchInitialized;
        private int _lastHarvestAnnouncedTeam = -1;
        // A client's name RPC can arrive before the server has seated it → keep it until it gets a slot
        private readonly Dictionary<ulong, Unity.Collections.FixedString32Bytes> _pendingNames = new Dictionary<ulong, Unity.Collections.FixedString32Bytes>();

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
            LobbySlots = new NetworkList<NetLobbySlot>();
        }

        public override void OnNetworkSpawn()
        {
            Instance = this;
            ClimateNet.OnValueChanged += OnClimateStateChanged;
            SidesPacked.OnValueChanged += OnSidesChanged;
            TeamRelations.ApplyPacked(SidesPacked.Value);

            if (IsServer)
            {
                NetworkManager.Singleton.OnClientConnectedCallback += OnClientConnected;
                NetworkManager.Singleton.OnClientDisconnectCallback += OnClientDisconnected;
                ServerInitLobby();
            }
            else
            {
                ApplyClimateToTerrain(ClimateNet.Value);
                // Tell the host our name as soon as we are in
                LobbySetNameRpc(new Unity.Collections.FixedString32Bytes(ClampName(MatchLaunchConfig.LocalPlayerName)));
            }
        }

        public override void OnNetworkDespawn()
        {
            ClimateNet.OnValueChanged -= OnClimateStateChanged;
            SidesPacked.OnValueChanged -= OnSidesChanged;
            if (IsServer && NetworkManager.Singleton != null)
            {
                NetworkManager.Singleton.OnClientConnectedCallback -= OnClientConnected;
                NetworkManager.Singleton.OnClientDisconnectCallback -= OnClientDisconnected;
            }
            TeamRelations.ResetFreeForAll();
        }

        private void OnSidesChanged(int prev, int next)
        {
            TeamRelations.ApplyPacked(next);
        }

        // =====================================================================
        // PRE-GAME LOBBY (server authoritative; UI lives in MainMenuUI)
        // =====================================================================

        private static readonly AIArchetype[] DefaultArchetypes =
        {
            AIArchetype.Warlord, AIArchetype.Outrider, AIArchetype.Highlander, AIArchetype.NomadKing
        };

        private static string ClampName(string n)
        {
            if (string.IsNullOrWhiteSpace(n)) n = "Oyuncu";
            n = n.Trim();
            // FixedString32Bytes holds 29 UTF-8 bytes; Turkish letters take 2 bytes
            while (System.Text.Encoding.UTF8.GetByteCount(n) > 28) n = n.Substring(0, n.Length - 1);
            return n;
        }

        private void ServerInitLobby()
        {
            LobbySlots.Clear();
            MatchStarted.Value = false;
            SessionIsOnline.Value = MatchLaunchConfig.IsOnline;
            SessionCodeNet.Value = new Unity.Collections.FixedString32Bytes(MatchLaunchConfig.JoinCode ?? "");
            SessionNameNet.Value = new Unity.Collections.FixedString64Bytes(string.IsNullOrEmpty(MatchLaunchConfig.SessionDisplayName)
                ? "Yerel Oyun" : MatchLaunchConfig.SessionDisplayName);
            LobbySeed.Value = MatchSeed;

            LaunchMode mode = MatchLaunchConfig.Mode;
            ulong hostId = NetworkManager.Singleton.LocalClientId;
            for (int i = 0; i < 4; i++)
            {
                NetLobbySlot slot = new NetLobbySlot { Kind = (int)LobbySlotKind.Open, Side = i, Archetype = (int)DefaultArchetypes[i] };
                if (mode == LaunchMode.WatchAI)
                {
                    slot.Kind = (int)LobbySlotKind.AI;
                }
                else if (i == 0)
                {
                    slot.Kind = (int)LobbySlotKind.Human;
                    slot.ClientId = hostId;
                    slot.Ready = true;
                    slot.Name = new Unity.Collections.FixedString32Bytes(ClampName(MatchLaunchConfig.LocalPlayerName));
                }
                else if (i == 1)
                {
                    // Every lobby starts as "you vs 1 bot" so Start works immediately; host edits from there
                    slot.Kind = (int)LobbySlotKind.AI;
                }
                else
                {
                    slot.Kind = mode == LaunchMode.LocalVsBots ? (int)LobbySlotKind.Closed : (int)LobbySlotKind.Open;
                }
                LobbySlots.Add(slot);
            }
        }

        private int FindSlotOfClient(ulong clientId)
        {
            for (int i = 0; i < LobbySlots.Count; i++)
            {
                NetLobbySlot s = LobbySlots[i];
                if (s.Kind == (int)LobbySlotKind.Human && s.ClientId == clientId) return i;
            }
            return -1;
        }

        private bool IsHostSender(RpcParams p) => p.Receive.SenderClientId == NetworkManager.ServerClientId;

        private void ServerNotice(string msg, bool isError)
        {
            LobbyNoticeRpc(msg, isError);
        }

        [Rpc(SendTo.ClientsAndHost)]
        private void LobbyNoticeRpc(string msg, bool isError)
        {
            LobbyNotice?.Invoke(msg, isError);
        }

        [Rpc(SendTo.Server, RequireOwnership = false)]
        public void LobbySetNameRpc(Unity.Collections.FixedString32Bytes name, RpcParams rpcParams = default)
        {
            ulong sender = rpcParams.Receive.SenderClientId;
            _pendingNames[sender] = name;
            int idx = FindSlotOfClient(sender);
            if (idx < 0) return;
            NetLobbySlot s = LobbySlots[idx];
            s.Name = name;
            LobbySlots[idx] = s;
        }

        [Rpc(SendTo.Server, RequireOwnership = false)]
        public void LobbyTakeSlotRpc(int slotIdx, RpcParams rpcParams = default)
        {
            if (MatchStarted.Value || slotIdx < 0 || slotIdx >= LobbySlots.Count) return;
            NetLobbySlot target = LobbySlots[slotIdx];
            if (target.Kind != (int)LobbySlotKind.Open) return;

            ulong sender = rpcParams.Receive.SenderClientId;
            Unity.Collections.FixedString32Bytes name = _pendingNames.TryGetValue(sender, out Unity.Collections.FixedString32Bytes known)
                ? known : new Unity.Collections.FixedString32Bytes("Oyuncu");
            int old = FindSlotOfClient(sender);
            if (old >= 0)
            {
                NetLobbySlot o = LobbySlots[old];
                name = o.Name;
                o.Kind = (int)LobbySlotKind.Open;
                o.ClientId = 0;
                o.Ready = false;
                o.Name = default;
                LobbySlots[old] = o;
            }
            target.Kind = (int)LobbySlotKind.Human;
            target.ClientId = sender;
            target.Ready = sender == NetworkManager.ServerClientId;
            target.Name = name;
            LobbySlots[slotIdx] = target;
        }

        [Rpc(SendTo.Server, RequireOwnership = false)]
        public void LobbySpectateRpc(RpcParams rpcParams = default)
        {
            if (MatchStarted.Value) return;
            int idx = FindSlotOfClient(rpcParams.Receive.SenderClientId);
            if (idx < 0) return;
            NetLobbySlot o = LobbySlots[idx];
            o.Kind = (int)LobbySlotKind.Open;
            o.ClientId = 0;
            o.Ready = false;
            o.Name = default;
            LobbySlots[idx] = o;
        }

        [Rpc(SendTo.Server, RequireOwnership = false)]
        public void LobbySetSideRpc(int slotIdx, int side, RpcParams rpcParams = default)
        {
            if (MatchStarted.Value || slotIdx < 0 || slotIdx >= LobbySlots.Count) return;
            NetLobbySlot s = LobbySlots[slotIdx];
            bool own = s.Kind == (int)LobbySlotKind.Human && s.ClientId == rpcParams.Receive.SenderClientId;
            bool hostEditsBot = IsHostSender(rpcParams) && s.Kind == (int)LobbySlotKind.AI;
            if (!own && !hostEditsBot) return;
            s.Side = Mathf.Clamp(side, 0, 3);
            LobbySlots[slotIdx] = s;
        }

        [Rpc(SendTo.Server, RequireOwnership = false)]
        public void LobbySetReadyRpc(bool ready, RpcParams rpcParams = default)
        {
            if (MatchStarted.Value) return;
            int idx = FindSlotOfClient(rpcParams.Receive.SenderClientId);
            if (idx < 0) return;
            NetLobbySlot s = LobbySlots[idx];
            s.Ready = ready;
            LobbySlots[idx] = s;
        }

        /// <summary>Host only: Open / Bot / Closed. A player sitting there is moved to the spectators.</summary>
        [Rpc(SendTo.Server, RequireOwnership = false)]
        public void LobbyHostSetKindRpc(int slotIdx, int kind, RpcParams rpcParams = default)
        {
            if (MatchStarted.Value || !IsHostSender(rpcParams) || slotIdx < 0 || slotIdx >= LobbySlots.Count) return;
            if (kind == (int)LobbySlotKind.Human) return;
            NetLobbySlot s = LobbySlots[slotIdx];
            if (s.Kind == (int)LobbySlotKind.Human && s.ClientId == NetworkManager.ServerClientId && kind != (int)LobbySlotKind.Human)
            {
                // Host frees his own seat → becomes spectator (e.g. to watch 4 bots)
            }
            s.Kind = kind;
            s.ClientId = 0;
            s.Ready = false;
            s.Name = default;
            if (kind == (int)LobbySlotKind.AI && (s.Archetype < 0 || s.Archetype > 3)) s.Archetype = (int)DefaultArchetypes[slotIdx];
            LobbySlots[slotIdx] = s;
        }

        [Rpc(SendTo.Server, RequireOwnership = false)]
        public void LobbyHostSetArchetypeRpc(int slotIdx, int archetype, RpcParams rpcParams = default)
        {
            if (MatchStarted.Value || !IsHostSender(rpcParams) || slotIdx < 0 || slotIdx >= LobbySlots.Count) return;
            NetLobbySlot s = LobbySlots[slotIdx];
            if (s.Kind != (int)LobbySlotKind.AI) return;
            s.Archetype = Mathf.Clamp(archetype, 0, 3);
            LobbySlots[slotIdx] = s;
        }

        [Rpc(SendTo.Server, RequireOwnership = false)]
        public void LobbyHostSetSeedRpc(int seed, RpcParams rpcParams = default)
        {
            if (MatchStarted.Value || !IsHostSender(rpcParams)) return;
            LobbySeed.Value = seed;
        }

        [Rpc(SendTo.Server, RequireOwnership = false)]
        public void LobbyHostStartRpc(RpcParams rpcParams = default)
        {
            if (MatchStarted.Value || !IsHostSender(rpcParams)) return;
            if (!ValidateLobby(out string reason))
            {
                ServerNotice(reason, true);
                return;
            }
            ServerStartMatch();
        }

        /// <summary>Same rules the lobby UI uses to enable / explain the Start button.</summary>
        public bool ValidateLobby(out string reason)
        {
            reason = "";
            int occupied = 0;
            int sideMask = 0;
            for (int i = 0; i < LobbySlots.Count; i++)
            {
                NetLobbySlot s = LobbySlots[i];
                if (!s.IsOccupied) continue;
                occupied++;
                sideMask |= 1 << s.Side;
                if (s.Kind == (int)LobbySlotKind.Human && !s.Ready && s.ClientId != NetworkManager.ServerClientId)
                {
                    reason = $"{s.Name} henüz HAZIR değil.";
                    return false;
                }
            }
            if (occupied < 2)
            {
                reason = "En az 2 oyuncu gerekli (bir slota bot ekleyebilirsin).";
                return false;
            }
            int sides = 0;
            for (int b = 0; b < 4; b++) if ((sideMask & (1 << b)) != 0) sides++;
            if (sides < 2)
            {
                reason = "Herkes aynı takımda! En az iki farklı takım olmalı.";
                return false;
            }
            return true;
        }

        private void ServerStartMatch()
        {
            // Rearrange so allies start next to each other (AoE "team positions together")
            bool[] occ = new bool[4];
            int[] sides = new int[4];
            NetLobbySlot[] before = new NetLobbySlot[4];
            for (int i = 0; i < 4; i++)
            {
                before[i] = LobbySlots[i];
                occ[i] = before[i].IsOccupied;
                sides[i] = before[i].Side;
            }
            int[] map = LobbyLayout.ComputeStartSlots(occ, sides);
            NetLobbySlot[] after = new NetLobbySlot[4];
            for (int i = 0; i < 4; i++)
                after[i] = new NetLobbySlot { Kind = (int)LobbySlotKind.Closed, Side = i, Archetype = (int)DefaultArchetypes[i] };
            for (int i = 0; i < 4; i++)
                if (map[i] >= 0) after[map[i]] = before[i];
            for (int i = 0; i < 4; i++)
                LobbySlots[i] = after[i];

            SidesPacked.Value = TeamRelations.Pack(after[0].Side, after[1].Side, after[2].Side, after[3].Side);
            TeamRelations.ApplyPacked(SidesPacked.Value);
            MatchSeed = LobbySeed.Value;

            InitializeServerMatch();
            MatchStarted.Value = true;
            ServerNotice("Maç başladı! İyi şanslar.", false);
        }

        private void OnClientDisconnected(ulong clientId)
        {
            if (!IsServer) return;
            int idx = FindSlotOfClient(clientId);
            if (idx < 0) return;

            NetLobbySlot s = LobbySlots[idx];
            string who = s.Name.ToString();
            if (!MatchStarted.Value)
            {
                s.Kind = (int)LobbySlotKind.Open;
                s.ClientId = 0;
                s.Ready = false;
                s.Name = default;
                LobbySlots[idx] = s;
                ServerNotice($"{who} lobiden ayrıldı.", false);
                return;
            }

            // Mid-match: a bot takes over so the alliance isn't left with a frozen army
            s.Kind = (int)LobbySlotKind.AI;
            s.ClientId = 0;
            LobbySlots[idx] = s;
            _clientToTeam.Remove(clientId);
            if (idx < PlayersNet.Count && !PlayersNet[idx].IsEliminated)
            {
                NetPlayerEconomyState p = PlayersNet[idx];
                p.IsAI = true;
                PlayersNet[idx] = p;
                _skirmishAIs[idx] = new RealtimeSkirmishAI(idx, (AIArchetype)p.Archetype, MatchSeed + idx * 131);
            }
            ServerNotice($"{who} oyundan düştü, yerine yapay zeka geçti.", true);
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
            if (!IsServer) return;
            // The host is seated by ServerInitLobby (or deliberately left out to spectate)
            if (clientId == Unity.Netcode.NetworkManager.ServerClientId) return;
            if (FindSlotOfClient(clientId) >= 0) return;

            if (MatchStarted.Value)
            {
                ServerNotice("Maç sürerken katılan oyuncu izleyici olarak bağlandı.", false);
                return; // late joiners watch
            }

            for (int i = 0; i < LobbySlots.Count; i++)
            {
                NetLobbySlot s = LobbySlots[i];
                if (s.Kind != (int)LobbySlotKind.Open) continue;
                s.Kind = (int)LobbySlotKind.Human;
                s.ClientId = clientId;
                s.Ready = false;
                s.Name = _pendingNames.TryGetValue(clientId, out Unity.Collections.FixedString32Bytes pending)
                    ? pending : new Unity.Collections.FixedString32Bytes($"Oyuncu {i + 1}");
                LobbySlots[i] = s;
                ServerNotice($"{s.Name} lobiye katıldı!", false);
                return;
            }
            ServerNotice("Lobi dolu, yeni gelen izleyici olarak bağlandı.", false);
        }

        /// <summary>Slot / team this machine controls, or -1 for spectators and before the match starts.</summary>
        public int GetLocalPlayerTeamId()
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsListening || !IsSpawned)
                return -1;
            if (!MatchStarted.Value)
                return -1;
            return GetLocalLobbySlot();
        }

        /// <summary>Lobby seat of this machine (works before the match too).</summary>
        public int GetLocalLobbySlot()
        {
            if (NetworkManager.Singleton == null || LobbySlots == null) return -1;
            ulong localId = NetworkManager.Singleton.LocalClientId;
            for (int i = 0; i < LobbySlots.Count; i++)
            {
                NetLobbySlot s = LobbySlots[i];
                if (s.Kind == (int)LobbySlotKind.Human && s.ClientId == localId) return i;
            }
            return -1;
        }

        public bool IsSlotActive(int slot)
        {
            if (LobbySlots == null || slot < 0 || slot >= LobbySlots.Count) return false;
            return LobbySlots[slot].IsOccupied;
        }

        public string GetSlotDisplayName(int slot)
        {
            if (LobbySlots == null || slot < 0 || slot >= LobbySlots.Count) return $"T{slot + 1}";
            NetLobbySlot s = LobbySlots[slot];
            if (s.Kind == (int)LobbySlotKind.Human) return s.Name.ToString();
            return "Bot";
        }

        private void InitializeServerMatch()
        {
            _matchInitialized = true;
            PlayersNet.Clear();
            _clientToTeam.Clear();
            _skirmishAIs = new RealtimeSkirmishAI[4];

            // Seats come from the lobby: Human → player, AI → bot, Open/Closed → nobody (slot stays empty all match)
            if (LobbySlots.Count < 4) ServerInitLobby();
            for (int i = 0; i < 4; i++)
            {
                NetLobbySlot ls = LobbySlots[i];
                if (ls.Kind == (int)LobbySlotKind.Human)
                    _clientToTeam[ls.ClientId] = i;
            }

            for (int i = 0; i < 4; i++)
            {
                NetLobbySlot ls = LobbySlots[i];
                bool isHuman = ls.Kind == (int)LobbySlotKind.Human;
                bool active = ls.IsOccupied;
                AIArchetype arch = (ls.Archetype >= 0 && ls.Archetype <= 3) ? (AIArchetype)ls.Archetype : DefaultArchetypes[i];
                PlayersNet.Add(new NetPlayerEconomyState
                {
                    PlayerId = i,
                    IsAI = !isHuman,
                    Archetype = (int)arch,
                    IsEliminated = !active,
                    Food = Config.StartingResources.Food,
                    Timber = Config.StartingResources.Timber,
                    GoldCoal = Config.StartingResources.GoldCoal,
                    CurrentSupply = 4.25f,
                    SupplyCap = Config.BaseTownHallSupply,
                    UpkeepMultiplier = 1.0f,
                    IsStarving = false,
                    UpgradesMask = 0
                });

                if (active && !isHuman)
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
                if (pid < PlayersNet.Count && PlayersNet[pid].IsEliminated) continue; // empty seat
                Vector3 basePos = IslandTerrainRuntime.Instance.GetZoneWorldCenter(startZones[pid]);
                basePos.y = IslandTerrainRuntime.Instance.SampleWalkableSurfaceY(basePos);

                if (TownHallPrefab != null)
                {
                    GameObject thGo = Instantiate(TownHallPrefab, basePos, Quaternion.identity);
                    thGo.GetComponent<NetworkObject>().Spawn(true);
                    NetworkBuilding th = thGo.GetComponent<NetworkBuilding>();
                    th.ServerInitialize(pid, BuildingType.TownHall, basePos);
                    // Every clan starts as one packed caravan. Players pick their camp spot themselves;
                    // the AI settles where it stands and moves later with its own scouting logic.
                    th.ServerStartAsCaravan();
                    bool isAI = pid < PlayersNet.Count && PlayersNet[pid].IsAI;
                    if (isAI) th.ServerOrderRelocate(basePos, instantPlacement: false);
                }

                // Starting force: one scout. Soldiers are trained once the camp stands.
                ServerSpawnUnit(pid, UnitType.Raider, basePos + new Vector3(0f, 0f, 5.2f), isScout: true);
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
            MatchClock.Value += dt;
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
            actor.MaxValue.Value = 175f;
            actor.ClaimingTeamId.Value = -1;
            actor.SyncedDestination.Value = IslandTerrainRuntime.Instance.GetZoneWorldCenter(MatchSimulator.CentralCrownZoneId);
        }

        private void ServerHarvestSubEvent(ref NetClimateState c, float dt)
        {
            NetworkSubEventActor actor = NetworkSubEventActor.ActiveInstance;
            if (actor == null) return;

            int soleTeam = -1;
            int bestCount = 0;
            int sideMask = 0;
            float rSq = actor.HarvestRadius * actor.HarvestRadius;

            for (int p = 0; p < 4; p++)
            {
                int count = 0;
                for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
                {
                    NetworkUnit u = NetworkUnit.AllUnits[i];
                    if (u != null && u.IsSpawned && u.OwnerTeamId.Value == p &&
                        (u.transform.position - actor.transform.position).sqrMagnitude <= rSq)
                        count++;
                }
                if (count > 0)
                {
                    sideMask |= 1 << TeamRelations.Side(p);
                    if (count > bestCount) { bestCount = count; soleTeam = p; }
                }
            }

            // Contested by two alliances → nobody harvests; allies don't block each other
            bool oneSide = sideMask != 0 && (sideMask & (sideMask - 1)) == 0;
            if (sideMask == 0)
            {
                actor.ClaimingTeamId.Value = -1;
                return;
            }
            if (!oneSide || soleTeam < 0)
            {
                actor.ClaimingTeamId.Value = -2; // Contested!
                return;
            }

            actor.ClaimingTeamId.Value = soleTeam;

            if (soleTeam != _lastHarvestAnnouncedTeam)
            {
                _lastHarvestAnnouncedTeam = soleTeam;
                ServerAnnounce(MatchEventKind.SubEventHarvest, soleTeam, c.ActiveSubEvent, actor.transform.position);
                SubEventType st = (SubEventType)c.ActiveSubEvent;
                string evName = st == SubEventType.MuffaloMigration ? "Muffalo Sürüsü"
                              : st == SubEventType.FrozenCaravan ? "Donmuş Kervan"
                              : "Sürüklenen Kütükler";
                PlayerActionFeedbackRpc(soleTeam, $"{evName} toplanıyor, birliğini halkanın içinde tut!", false);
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

            if (actor.RemainingValue.Value <= 0.5f)
            {
                string doneMsg = sType == SubEventType.MuffaloMigration
                    ? "MUFFALO SÜRÜSÜ ALINDI! +Erzak, +Altın ve 35 sn bakım indirimi!"
                    : sType == SubEventType.FrozenCaravan
                        ? "DONMUŞ KERVAN YAĞMALANDI! Büyük Altın ve Odun bonusu!"
                        : "KÜTÜKLER TOPLANDI! +Odun, +Altın ve 45 sn hızlı kamp göçü!";
                PlayerActionFeedbackRpc(soleTeam, doneMsg, false);
            }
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
                    ps.Food += 2.1f * scav * dt;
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
                    ? (hearthCount > 0 || ps.GoldCoal > 60f ? 1.15f : 1.30f)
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
            // Alliance victory: the match ends when only one SIDE still has a living camp
            int sideMask = 0;
            int lastTeam = -1;
            for (int i = 0; i < PlayersNet.Count; i++)
            {
                if (!PlayersNet[i].IsEliminated)
                {
                    sideMask |= 1 << TeamRelations.Side(i);
                    lastTeam = i;
                }
            }
            int aliveSides = 0;
            for (int b = 0; b < 4; b++) if ((sideMask & (1 << b)) != 0) aliveSides++;

            if (aliveSides <= 1)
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

            if (bType == BuildingType.Watchtower)
            {
                int currentTowers = 0;
                for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
                {
                    var b = NetworkBuilding.AllBuildings[i];
                    if (b != null && b.IsSpawned && b.OwnerTeamId.Value == teamId && b.BType == BuildingType.Watchtower)
                        currentTowers++;
                }
                if (currentTowers >= Config.MaxWatchtowers)
                {
                    failReason = $"Maksimum {Config.MaxWatchtowers} Gözcü Kulesi kurulabilir ({currentTowers}/{Config.MaxWatchtowers})! Eskisini seçip [Del] ile yıkabilirsin.";
                    return false;
                }
                NetworkBuilding th = RTSPlayerController.FindTeamTownHall(teamId);
                if (th == null || th.CurrentTHState != TownHallState.Deployed)
                {
                    failReason = "Gözcü Kulesi kurmak için Ana Kampın kurulu olması gerekir!";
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

            // A player's right-click is an explicit move: units must actually go there instead of
            // staying locked in auto-combat with whatever enemy happens to be in range.
            for (int i = 0; i < selected.Count; i++)
                selected[i].ServerMarkPlayerMoveOrder();
        }

        [Rpc(SendTo.Server, RequireOwnership = false)]
        public void OrderFocusTargetRpc(int teamId, ulong[] unitIds, ulong targetNetId, bool isBuilding)
        {
            if (NetworkManager.Singleton == null || unitIds == null || unitIds.Length == 0) return;
            if (!NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(targetNetId, out NetworkObject targetNo))
                return;

            NetworkUnit targetUnit = isBuilding ? null : targetNo.GetComponent<NetworkUnit>();
            NetworkBuilding targetBld = isBuilding ? targetNo.GetComponent<NetworkBuilding>() : null;

            if (!isBuilding && (targetUnit == null || !TeamRelations.AreEnemies(teamId, targetUnit.OwnerTeamId.Value))) return;
            if (isBuilding && (targetBld == null || !TeamRelations.AreEnemies(teamId, targetBld.OwnerTeamId.Value))) return;

            for (int i = 0; i < unitIds.Length; i++)
            {
                if (NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(unitIds[i], out NetworkObject no))
                {
                    NetworkUnit u = no.GetComponent<NetworkUnit>();
                    if (u != null && u.IsSpawned && u.OwnerTeamId.Value == teamId)
                    {
                        if (isBuilding) u.ServerOrderFocusBuilding(targetBld);
                        else u.ServerOrderFocusUnit(targetUnit);
                    }
                }
            }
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
                PlayerActionFeedbackRpc(teamId, "Asker sıraya alındı, 00 Keşif bitince üretim başlar!", false);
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

        public bool ValidateWatchtowerPlacement(int teamId, Vector3 targetPos, out string failReason)
        {
            failReason = "";
            NetworkBuilding th = RTSPlayerController.FindTeamTownHall(teamId);
            if (th == null || th.CurrentTHState != TownHallState.Deployed)
            {
                failReason = "Gözcü Kulesi kurmak için Ana Kampın kurulu olmalı!";
                return false;
            }
            Vector2 dTh = new Vector2(targetPos.x - th.transform.position.x, targetPos.z - th.transform.position.z);
            if (dTh.sqrMagnitude > Config.WatchtowerMaxDistFromTH * Config.WatchtowerMaxDistFromTH)
            {
                failReason = $"Gözcü Kulesi sadece Ana Kampın yakınına ({Config.WatchtowerMaxDistFromTH:F0}m) kurulabilir!";
                return false;
            }
            float minSq = Config.WatchtowerMinSpacing * Config.WatchtowerMinSpacing;
            for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
            {
                var b = NetworkBuilding.AllBuildings[i];
                if (b == null || !b.IsSpawned || b.OwnerTeamId.Value != teamId || b.BType != BuildingType.Watchtower) continue;
                Vector2 dt = new Vector2(targetPos.x - b.transform.position.x, targetPos.z - b.transform.position.z);
                if (dt.sqrMagnitude < minSq)
                {
                    failReason = $"Diğer Gözcü Kulesine çok yakın (en az {Config.WatchtowerMinSpacing:F0}m mesafe)!";
                    return false;
                }
            }
            return true;
        }

        [Rpc(SendTo.Server, RequireOwnership = false)]
        public void DemolishBuildingRpc(int teamId, ulong buildingNetId)
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.SpawnManager.SpawnedObjects.TryGetValue(buildingNetId, out NetworkObject no))
                return;
            NetworkBuilding bld = no.GetComponent<NetworkBuilding>();
            if (bld == null) return;
            if (ServerTryDemolishBuilding(teamId, bld))
            {
                ResourceBundle c = bld.BType == BuildingType.Watchtower ? Config.WatchtowerCost : Config.HearthCost;
                PlayerActionFeedbackRpc(teamId, $"Yapı yıkıldı (+{c.Timber * 0.5f:F0} Odun, +{c.GoldCoal * 0.5f:F0} Altın iade)!", false);
            }
        }

        public bool ServerTryDemolishBuilding(int teamId, NetworkBuilding bld)
        {
            if (!IsServer || bld == null || !bld.IsSpawned) return false;
            if (bld.OwnerTeamId.Value != teamId) return false;
            if (bld.BType != BuildingType.Watchtower && bld.BType != BuildingType.Hearth) return false;
            if (teamId < 0 || teamId >= PlayersNet.Count) return false;

            ResourceBundle c = bld.BType == BuildingType.Watchtower ? Config.WatchtowerCost : Config.HearthCost;
            NetPlayerEconomyState ps = PlayersNet[teamId];
            ps.Timber += c.Timber * 0.5f;
            ps.GoldCoal += c.GoldCoal * 0.5f;
            PlayersNet[teamId] = ps;

            bld.NetworkObject.Despawn(true);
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
            if (bType == BuildingType.Watchtower && !ValidateWatchtowerPlacement(teamId, targetPos, out string towerReason))
            {
                PlayerActionFeedbackRpc(teamId, towerReason, true);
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

            if (bType == BuildingType.Watchtower)
            {
                int currentTowers = 0;
                for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
                {
                    var b = NetworkBuilding.AllBuildings[i];
                    if (b != null && b.IsSpawned && b.OwnerTeamId.Value == teamId && b.BType == BuildingType.Watchtower)
                        currentTowers++;
                }
                if (currentTowers >= Config.MaxWatchtowers) return false;
                if (!ValidateWatchtowerPlacement(teamId, targetPos, out _)) return false;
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
                else if (!hall.AwaitingFirstDeploy.Value)
                {
                    Vector2 destDelta = new Vector2(hall.SyncedDestination.Value.x - destination.x, hall.SyncedDestination.Value.z - destination.z);
                    if (destDelta.sqrMagnitude < 7.5f * 7.5f)
                        return; // Already migrating to this destination!
                }
            }

            // Moving set = this team's Ana Kamp + Çadırlar + Savaş Kampları. Everything else is an obstacle.
            NetworkBuilding movingHall = null;
            List<NetworkBuilding> followers = new List<NetworkBuilding>();
            List<BuildingType> followerTypes = new List<BuildingType>();
            List<Vector3> obstaclePos = new List<Vector3>();
            List<float> obstacleRad = new List<float>();
            for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
            {
                NetworkBuilding b = NetworkBuilding.AllBuildings[i];
                if (b == null || !b.IsSpawned) continue;
                bool mine = b.OwnerTeamId.Value == teamId;
                if (mine && b.BType == BuildingType.TownHall) { movingHall = b; continue; }
                if (mine && (b.BType == BuildingType.NomadYurt || b.BType == BuildingType.WarCamp))
                {
                    followers.Add(b);
                    followerTypes.Add(b.BType);
                    continue;
                }
                obstaclePos.Add(b.BType == BuildingType.TownHall || b.BType == BuildingType.NomadYurt || b.BType == BuildingType.WarCamp
                                ? b.SyncedDestination.Value : b.transform.position);
                obstacleRad.Add(BaseLayoutPlanner.BodyRadius(b.BType));
            }
            // The Ana Kamp itself stands on the clicked spot
            obstaclePos.Add(destination);
            obstacleRad.Add(BaseLayoutPlanner.BodyRadius(BuildingType.TownHall));

            // Followers: ring layout where it fits on the clicked level; otherwise they queue backwards along the
            // NavMesh route the caravan arrives on (bridge deck first, then the road behind) — never overlapping,
            // never dropped under the bridge.
            Vector3 comeFrom = hall != null ? hall.transform.position : destination - Vector3.forward * 10f;
            List<Vector3> followerSlots = BaseLayoutPlanner.PlaceAlongNavMesh(followerTypes, destination, comeFrom,
                                                                              obstaclePos, obstacleRad, tryRing: true);

            if (movingHall != null)
                movingHall.ServerOrderRelocate(destination, instantPlacement: false);
            for (int i = 0; i < followers.Count; i++)
                followers[i].ServerOrderRelocate(followerSlots[i], instantPlacement: false);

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
                PlayerActionFeedbackRpc(teamId, $"{count} kıyı/vadi Kaynak Kampı söküldü (+%50 Odun ve Altın iade edildi)!", false);
            else
                PlayerActionFeedbackRpc(teamId, "Sökülecek kıyı veya vadi Kaynak Kampı bulunamadı.", true);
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
