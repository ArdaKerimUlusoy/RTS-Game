using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;
using RTS.Simulation;

namespace RTS.Gameplay
{
    /// <summary>
    /// Server-authoritative NGO Building + NavMesh-routed Nomad Caravan:
    /// - Uses NavMeshAgent while Mobile so Caravans smoothly climb pass ramps & cross bridges without clipping cliffs!
    /// - Explicit Flood Submersion: static buildings drown & sink; Town Halls force-pack into a slow Waterlogged Caravan taking 38 HP/s!
    /// - Crisp 3D Overhead Label showing building type & state ([T1] TOWN HALL, [T1] CARAVAN, [FLOODED!]).
    /// </summary>
    public class NetworkBuilding : NetworkBehaviour
    {
        public static readonly List<NetworkBuilding> AllBuildings = new List<NetworkBuilding>();

        public NetworkVariable<int> OwnerTeamId = new NetworkVariable<int>(0);
        public NetworkVariable<int> Kind = new NetworkVariable<int>((int)BuildingType.TownHall);
        public NetworkVariable<int> NomadState = new NetworkVariable<int>((int)TownHallState.Deployed);
        public NetworkVariable<bool> IsWaterlogged = new NetworkVariable<bool>(false);
        public NetworkVariable<float> Health = new NetworkVariable<float>(2500f);
        public NetworkVariable<float> MaxHealth = new NetworkVariable<float>(2500f);
        public NetworkVariable<Vector3> SyncedPos = new NetworkVariable<Vector3>();
        public NetworkVariable<Vector3> SyncedDestination = new NetworkVariable<Vector3>();

        // Spectator readability: what this Town Hall / War Camp is training right now
        public NetworkVariable<int> CraftQueueCount = new NetworkVariable<int>(0);
        public NetworkVariable<int> CraftingRole = new NetworkVariable<int>(-1);
        public NetworkVariable<float> CraftProgress = new NetworkVariable<float>(0f);
        /// <summary>Whole training queue in order, 3 bits per slot: (UnitType + 1) at bits 3*i (0 = empty).</summary>
        public NetworkVariable<int> QueueCode = new NetworkVariable<int>(0);
        /// <summary>0..1 construction warmup for static defensive buildings (Watchtower). 1 = fully operational.</summary>
        public NetworkVariable<float> BuildProgress = new NetworkVariable<float>(1f);
        private float _currentCraftTotal = 1f;

        [Header("Visual Parts")]
        public Renderer[] TeamColoredRenderers;
        public GameObject DeployedVisualRoot;
        public GameObject CaravanPackVisualRoot;
        public GameObject AuraRingRoot;
        public Transform HealthBarFill;
        public WorldBillboardLabel OverheadText;

        private NavMeshAgent _caravanAgent;
        private Vector3 _relocateTargetPos;
        private float _stateTimer;
        private readonly Queue<UnitType> _craftQueue = new Queue<UnitType>();
        private float _currentCraftTimer;
        private float _watchtowerFireCooldown;
        private bool _wasPackedVisual;
        private int _lastAttackerTeam = -1;
        private int _lastAttackerRole = -1;
        private bool _destroyedSent;

        public BuildingType BType => (BuildingType)Kind.Value;
        public TownHallState CurrentTHState => (TownHallState)NomadState.Value;
        public int QueuedCount => _craftQueue.Count;

        // Match start: the camp arrives packed as a caravan and waits for its first "settle here" order
        public NetworkVariable<bool> AwaitingFirstDeploy = new NetworkVariable<bool>(false);

        /// <summary>Server: start this Town Hall as a packed caravan standing still until the owner picks a camp spot.</summary>
        public void ServerStartAsCaravan()
        {
            if (!IsServer) return;
            _relocateTargetPos = transform.position;
            SyncedDestination.Value = transform.position;
            AwaitingFirstDeploy.Value = true;
            if (_caravanAgent != null) _caravanAgent.enabled = false;
            NomadState.Value = (int)TownHallState.Mobile;
        }

        /// <summary>Unit type waiting at queue position <paramref name="index"/> (0 = training now), or -1.</summary>
        public int QueuedRoleAt(int index)
        {
            if (index < 0 || index > 9) return -1;
            return ((QueueCode.Value >> (3 * index)) & 7) - 1;
        }

        private void Awake()
        {
            _caravanAgent = GetComponent<NavMeshAgent>();
            if (_caravanAgent != null)
                _caravanAgent.enabled = false;
        }

        public override void OnNetworkSpawn()
        {
            if (!AllBuildings.Contains(this))
                AllBuildings.Add(this);

            if (OverheadText == null)
            {
                float labelY = BType == BuildingType.Watchtower ? 7.5f : 5.6f;
                OverheadText = GetComponentInChildren<WorldBillboardLabel>();
                if (OverheadText == null)
                    OverheadText = WorldBillboardLabel.Attach(transform, new Vector3(0f, labelY, 0f), "", Color.white, 0.18f);
            }

            if (IsServer)
            {
                if (IslandTerrainRuntime.Instance != null)
                    transform.position = IslandTerrainRuntime.Instance.SnapToWalkableNavMesh(transform.position, 28f);
                SyncedPos.Value = transform.position;
                SyncedDestination.Value = transform.position;
            }
            else
            {
                if (_caravanAgent != null) _caravanAgent.enabled = false;
                transform.position = SyncedPos.Value;
            }

            ApplyLabelPriority();
            _wasPackedVisual = CurrentTHState != TownHallState.Deployed;
            OwnerTeamId.OnValueChanged += (_, __) => { RefreshTeamColors(); RefreshOverheadLabel(); };
            Kind.OnValueChanged += (_, __) => { RefreshTeamColors(); RefreshOverheadLabel(); };
            NomadState.OnValueChanged += OnNomadStateChanged;
            IsWaterlogged.OnValueChanged += (_, __) => RefreshOverheadLabel();
            Health.OnValueChanged += OnHealthChanged;
            // Clients never run the server-side build tick, so refresh the "(İNŞA %..)" label when the synced progress moves
            BuildProgress.OnValueChanged += (prev, next) =>
            {
                if (IsServer) return;
                if (next >= 1f || Mathf.FloorToInt(prev * 100f) != Mathf.FloorToInt(next * 100f)) RefreshOverheadLabel();
            };

            RefreshTeamColors();
            ApplyInitialModeVisuals();
            RefreshOverheadLabel();
            TweenJuice.PlayPopIn(gameObject, 0.42f);
            UpdateHealthBar();
        }

        public override void OnNetworkDespawn()
        {
            AllBuildings.Remove(this);
        }

        public override void OnDestroy()
        {
            base.OnDestroy();
            AllBuildings.Remove(this);
        }

        private void OnHealthChanged(float prev, float next)
        {
            UpdateHealthBar();
            if (next < prev - 2f)
                TweenJuice.PlayHitPunch(gameObject, 0.16f);
        }

        private void UpdateHealthBar()
        {
            if (HealthBarFill == null || HealthBarFill.parent == null) return;
            float ratio = Mathf.Clamp01(Health.Value / Mathf.Max(1f, MaxHealth.Value));
            HealthBarFill.localScale = new Vector3(Mathf.Max(0.02f, ratio * 3.8f), 0.16f, 0.18f);
            HealthBarFill.parent.gameObject.SetActive(BType == BuildingType.TownHall || ratio < 0.98f);
        }

        private void OnNomadStateChanged(int prevInt, int nextInt)
        {
            bool nowPacked = (TownHallState)nextInt != TownHallState.Deployed;
            if (nowPacked && !_wasPackedVisual)
            {
                _wasPackedVisual = true;
                if (AuraRingRoot != null) AuraRingRoot.SetActive(false);
                if (DeployedVisualRoot != null) TweenJuice.PlayShrinkOut(DeployedVisualRoot, 0.35f, true);
                if (CaravanPackVisualRoot != null) TweenJuice.PlayPopIn(CaravanPackVisualRoot, 0.38f);
            }
            else if (!nowPacked && _wasPackedVisual)
            {
                _wasPackedVisual = false;
                if (CaravanPackVisualRoot != null) TweenJuice.PlayShrinkOut(CaravanPackVisualRoot, 0.30f, true);
                if (DeployedVisualRoot != null) TweenJuice.PlayPopIn(DeployedVisualRoot, 0.42f);
                if (AuraRingRoot != null && (BType == BuildingType.TownHall || BType == BuildingType.Hearth))
                    AuraRingRoot.SetActive(true);
            }
            RefreshOverheadLabel();
        }

        public void ServerInitialize(int ownerTeam, BuildingType type, Vector3 worldPos)
        {
            OwnerTeamId.Value = ownerTeam;
            Kind.Value = (int)type;
            NomadState.Value = (int)TownHallState.Deployed;

            float hp = type == BuildingType.TownHall ? 2500f
                     : type == BuildingType.WarCamp ? 750f
                     : type == BuildingType.Watchtower ? 360f
                     : type == BuildingType.Hearth ? 460f
                     : 380f;

            MaxHealth.Value = hp;
            if (type == BuildingType.TownHall)
            {
                BuildProgress.Value = 1f;
                Health.Value = hp;
            }
            else
            {
                // All constructed buildings start at 20% HP and warm up so they cannot be spammed as instant shields
                BuildProgress.Value = 0f;
                Health.Value = hp * 0.20f;
            }
            if (IslandTerrainRuntime.Instance != null)
                worldPos = IslandTerrainRuntime.Instance.SnapToWalkableNavMesh(worldPos, 28f);

            transform.position = worldPos;
            SyncedPos.Value = worldPos;
            SyncedDestination.Value = worldPos;
            RefreshTeamColors();
            RefreshOverheadLabel();
            UpdateHealthBar();
        }

        private void Update()
        {
            if (!IsSpawned) return;

            if (!IsServer)
            {
                Vector3 nextPos = Vector3.Lerp(transform.position, SyncedPos.Value, 11f * Time.deltaTime);
                if (CurrentTHState == TownHallState.Mobile && (SyncedPos.Value - transform.position).sqrMagnitude > 0.01f)
                {
                    Vector3 moveDir = SyncedPos.Value - transform.position;
                    moveDir.y = 0f;
                    if (moveDir.sqrMagnitude > 0.001f)
                        transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(moveDir.normalized), 10f * Time.deltaTime);
                }
                transform.position = nextPos;
                return;
            }

            float dt = Time.deltaTime;
            ServerUpdateFloodSubmersion(dt);
            if (!IsSpawned) return;

            if (BType == BuildingType.TownHall || BType == BuildingType.WarCamp || BType == BuildingType.NomadYurt)
                ServerUpdateNomadState(dt);

            if (BuildProgress.Value < 1f && !IsWaterlogged.Value)
            {
                float buildDur = BType == BuildingType.Watchtower ? (RTSMatchManager.Instance != null ? RTSMatchManager.Instance.Config.WatchtowerBuildTime : 10f)
                               : BType == BuildingType.WarCamp ? 9f
                               : BType == BuildingType.Hearth ? 7f
                               : 6f;
                float step = dt / Mathf.Max(1f, buildDur);
                float nextP = Mathf.Min(1f, BuildProgress.Value + step);
                float deltaP = nextP - BuildProgress.Value;
                BuildProgress.Value = nextP;
                Health.Value = Mathf.Min(MaxHealth.Value, Health.Value + MaxHealth.Value * 0.80f * deltaP);
                RefreshOverheadLabel();
            }
            else
            {
                if ((BType == BuildingType.TownHall || BType == BuildingType.WarCamp) && !IsWaterlogged.Value)
                    ServerUpdateUnitCrafting(dt);

                if (BType == BuildingType.Hearth && !IsWaterlogged.Value)
                    ServerUpdateHearthAura(dt);
                else if (BType == BuildingType.Watchtower && !IsWaterlogged.Value)
                    ServerUpdateWatchtowerArrows(dt);
            }

            if ((transform.position - SyncedPos.Value).sqrMagnitude > 0.002f)
                SyncedPos.Value = transform.position;
        }

        private void ServerUpdateFloodSubmersion(float dt)
        {
            if (IslandTerrainRuntime.Instance == null) return;
            bool submerged = IslandTerrainRuntime.Instance.IsPositionSubmerged(transform.position);
            if (IsWaterlogged.Value != submerged)
                IsWaterlogged.Value = submerged;

            if (!submerged)
            {
                if (BType == BuildingType.TownHall && CurrentTHState == TownHallState.Deployed && Health.Value < MaxHealth.Value)
                {
                    if (RTSMatchManager.Instance != null && RTSMatchManager.Instance.GetPlayerFood(OwnerTeamId.Value) > 15f)
                        Health.Value = Mathf.Min(MaxHealth.Value, Health.Value + 6.5f * dt);
                }
                return;
            }

            // WHAT HAPPENS WHEN FLOOD EATS A BUILDING:
            // 1. Static structures (Hearth, Watchtower) drown & collapse rapidly!
            // 2. Nomadic structures (TownHall, Yurt, WarCamp) take 38 HP/s hull damage & emergency force-pack uphill!
            if (BType == BuildingType.TownHall || BType == BuildingType.WarCamp || BType == BuildingType.NomadYurt)
            {
                ServerTakeDamage(38f * dt, isRaiderAttack: false);
                if (IsSpawned && CurrentTHState == TownHallState.Deployed)
                {
                    Vector3 emergencyHighground = IslandTerrainRuntime.Instance.FindNearestDryHighground(transform.position);
                    ServerOrderRelocate(emergencyHighground, instantPlacement: false);
                }
            }
            else
            {
                ServerTakeDamage(85f * dt, isRaiderAttack: false);
            }
        }

        public void ServerOrderRelocate(Vector3 destination, bool instantPlacement)
        {
            if (!IsServer) return;
            destination = SnapCampDestination(destination);
            if (AwaitingFirstDeploy.Value) AwaitingFirstDeploy.Value = false;

            _relocateTargetPos = destination;
            _fallbackPath.Clear();
            _fallbackIdx = 0;
            SyncedDestination.Value = destination;

            if (instantPlacement)
            {
                if (_caravanAgent != null) _caravanAgent.enabled = false;
                transform.position = destination;
                SyncedPos.Value = destination;
                NomadState.Value = (int)TownHallState.Deployed;
                return;
            }

            if (CurrentTHState == TownHallState.Deployed)
            {
                // Ignore no-op relocation orders to the exact spot where this building already stands
                Vector2 planarDelta = new Vector2(destination.x - transform.position.x, destination.z - transform.position.z);
                if (planarDelta.sqrMagnitude < 4.0f * 4.0f && !IsWaterlogged.Value)
                    return;

                NomadState.Value = (int)TownHallState.Packing;
                _stateTimer = BType == BuildingType.TownHall ? 3.5f : 2.2f;
            }
            else if (CurrentTHState == TownHallState.Mobile && _caravanAgent != null && _caravanAgent.enabled && _caravanAgent.isOnNavMesh)
            {
                _caravanAgent.SetDestination(_relocateTargetPos);
            }
        }

        public void ServerOnSeasonalNavMeshUpdated()
        {
            if (!IsServer || !IsSpawned || _caravanAgent == null) return;
            if (CurrentTHState != TownHallState.Mobile) return;

            if (IsWaterlogged.Value)
            {
                if (_caravanAgent.enabled && !_caravanAgent.isOnNavMesh)
                    _caravanAgent.enabled = false;
                return;
            }

            if (!_caravanAgent.enabled || !_caravanAgent.isOnNavMesh)
            {
                TryEngageCaravanNavAgent();
            }
            else
            {
                _caravanAgent.SetDestination(_relocateTargetPos);
            }
        }

        // Path used when the NavMeshAgent can't be engaged: corners of a NavMesh path (bridges, fords),
        // never a straight line through the river.
        private readonly System.Collections.Generic.List<Vector3> _fallbackPath = new System.Collections.Generic.List<Vector3>();
        private int _fallbackIdx;
        private float _fallbackRepath;

        /// <summary>Snaps a clicked camp spot onto the walkable surface right under the cursor (bridge decks included),
        /// widening the search only when nothing walkable is close.</summary>
        private static Vector3 SnapCampDestination(Vector3 clicked)
        {
            IslandTerrainRuntime terrain = IslandTerrainRuntime.Instance;
            if (terrain == null) return clicked;
            Vector3 p = clicked;
            p.y = terrain.SampleWalkableSurfaceY(clicked);
            float[] radii = { 3f, 8f, 16f };
            for (int i = 0; i < radii.Length; i++)
                if (NavMesh.SamplePosition(p, out NavMeshHit hit, radii[i], NavMesh.AllAreas) && !terrain.IsPositionSubmerged(hit.position))
                    return hit.position;
            return terrain.SnapToWalkableNavMesh(clicked, 35f);
        }

        private void RebuildFallbackPath()
        {
            _fallbackPath.Clear();
            _fallbackIdx = 0;
            if (!NavMesh.SamplePosition(transform.position, out NavMeshHit a, 25f, NavMesh.AllAreas)) return;
            if (!NavMesh.SamplePosition(_relocateTargetPos, out NavMeshHit b, 25f, NavMesh.AllAreas)) return;
            NavMeshPath path = new NavMeshPath();
            if (!NavMesh.CalculatePath(a.position, b.position, NavMesh.AllAreas, path) || path.status == NavMeshPathStatus.PathInvalid) return;
            _fallbackPath.AddRange(path.corners);
        }

        private bool TryEngageCaravanNavAgent()
        {
            if (_caravanAgent == null || IslandTerrainRuntime.Instance == null)
                return false;

            if (!NavMesh.SamplePosition(transform.position, out NavMeshHit hit, 20.0f, NavMesh.AllAreas))
            {
                _caravanAgent.enabled = false;
                return false;
            }

            _caravanAgent.enabled = true;
            bool warped = _caravanAgent.Warp(hit.position);
            if (!warped || !_caravanAgent.isOnNavMesh)
            {
                _caravanAgent.enabled = false;
                return false;
            }

            _caravanAgent.areaMask = NavMesh.AllAreas;
            _caravanAgent.stoppingDistance = 2.0f;
            _caravanAgent.angularSpeed = 360f;
            _caravanAgent.acceleration = 20f;
            _caravanAgent.SetDestination(_relocateTargetPos);
            return true;
        }

        private void ServerUpdateNomadState(float dt)
        {
            if (CurrentTHState == TownHallState.Deployed)
                return;

            float speedMult = RTSMatchManager.Instance != null
                ? RTSMatchManager.Instance.GetNomadSpeedMultiplier(OwnerTeamId.Value)
                : 1.0f;

            if (IsWaterlogged.Value)
                speedMult *= 0.60f; // Waterlogged Caravan crawls 40% slower!

            if (RTSMatchManager.Instance != null && RTSMatchManager.Instance.CurrentPhase == ClimatePhase.ScoutSetup)
                speedMult *= 2.2f;

            switch (CurrentTHState)
            {
                case TownHallState.Packing:
                    _stateTimer -= dt * speedMult;
                    if (_stateTimer <= 0f)
                    {
                        NomadState.Value = (int)TownHallState.Mobile;
                        // Only call SetDestination if Warp succeeds onto an active walkable NavMesh;
                        // if currently flooded (NavMesh carved away), leave _caravanAgent disabled so Mobile wades uphill!
                        TryEngageCaravanNavAgent();
                    }
                    break;

                case TownHallState.Mobile:
                    if (AwaitingFirstDeploy.Value) break; // packed caravan waiting for its first camp spot
                    float caravanSpeed = 9.5f * speedMult;
                    if (_caravanAgent != null && !_caravanAgent.enabled && !IsWaterlogged.Value)
                    {
                        // Re-engage NavMeshAgent once a waterlogged caravan wades back onto dry land!
                        TryEngageCaravanNavAgent();
                    }

                    if (_caravanAgent != null && _caravanAgent.enabled && _caravanAgent.isOnNavMesh)
                    {
                        _caravanAgent.speed = caravanSpeed;
                        if (!_caravanAgent.pathPending && _caravanAgent.remainingDistance <= _caravanAgent.stoppingDistance + 0.8f)
                        {
                            _caravanAgent.enabled = false;
                            transform.rotation = Quaternion.identity;
                            NomadState.Value = (int)TownHallState.Unpacking;
                            _stateTimer = BType == BuildingType.TownHall ? 2.8f : 1.8f;
                        }
                    }
                    else
                    {
                        if (_caravanAgent != null && _caravanAgent.enabled)
                            _caravanAgent.enabled = false;

                        // Follow the NavMesh route (bridges / fords). Only a waterlogged caravan with no route
                        // wades straight out; a dry one never cuts through the river.
                        _fallbackRepath -= dt;
                        if (_fallbackPath.Count == 0 || _fallbackRepath <= 0f)
                        {
                            _fallbackRepath = 3f;
                            RebuildFallbackPath();
                        }
                        Vector3 aim = _relocateTargetPos;
                        bool haveRoute = _fallbackPath.Count > 0;
                        if (haveRoute)
                        {
                            while (_fallbackIdx < _fallbackPath.Count - 1 &&
                                   (new Vector2(_fallbackPath[_fallbackIdx].x - transform.position.x, _fallbackPath[_fallbackIdx].z - transform.position.z)).sqrMagnitude < 2.25f)
                                _fallbackIdx++;
                            aim = _fallbackPath[Mathf.Min(_fallbackIdx, _fallbackPath.Count - 1)];
                        }
                        Vector3 next = Vector3.MoveTowards(transform.position, new Vector3(aim.x, transform.position.y, aim.z), caravanSpeed * dt);
                        bool intoWater = IslandTerrainRuntime.Instance != null && !IsWaterlogged.Value && IslandTerrainRuntime.Instance.IsPositionSubmerged(next);
                        if (!haveRoute && intoWater)
                            next = transform.position; // no dry route yet: wait instead of swimming
                        if (IslandTerrainRuntime.Instance != null)
                            next.y = IslandTerrainRuntime.Instance.SampleWalkableSurfaceY(next);
                        transform.position = next;
                        if ((new Vector2(next.x - _relocateTargetPos.x, next.z - _relocateTargetPos.z)).sqrMagnitude <= 4.0f)
                        {
                            NomadState.Value = (int)TownHallState.Unpacking;
                            _stateTimer = BType == BuildingType.TownHall ? 2.8f : 1.8f;
                        }
                    }
                    break;

                case TownHallState.Unpacking:
                    _stateTimer -= dt * speedMult;
                    if (_stateTimer <= 0f)
                    {
                        if (_caravanAgent != null) _caravanAgent.enabled = false;
                        NomadState.Value = (int)TownHallState.Deployed;
                    }
                    break;
            }
        }

        public bool ServerEnqueueUnit(UnitType unitType, float trainSeconds)
        {
            if (!IsServer || CurrentTHState != TownHallState.Deployed || _craftQueue.Count >= 4)
                return false;

            if (_craftQueue.Count == 0)
            {
                _currentCraftTimer = trainSeconds;
                _currentCraftTotal = Mathf.Max(0.1f, trainSeconds);
            }

            _craftQueue.Enqueue(unitType);
            ServerSyncCraftState();
            return true;
        }

        private void ServerUpdateUnitCrafting(float dt)
        {
            if (CurrentTHState != TownHallState.Deployed || _craftQueue.Count == 0)
                return;
            if (RTSMatchManager.Instance != null && RTSMatchManager.Instance.CurrentPhase == ClimatePhase.ScoutSetup)
                return;

            _currentCraftTimer -= dt;
            if (_currentCraftTimer <= 0f)
            {
                UnitType done = _craftQueue.Dequeue();
                if (RTSMatchManager.Instance != null)
                {
                    Vector2 jitter = Random.insideUnitCircle.normalized * 6.5f;
                    Vector3 spawnPos = transform.position + new Vector3(jitter.x, 0f, jitter.y);
                    // Camp on a bridge deck / narrow plateau: spawn on the same level, never on the ground below.
                    if (LevelPlacement.TrySampleOnLevel(spawnPos, transform.position.y, out Vector3 onLevel))
                        spawnPos = onLevel;
                    else
                        spawnPos = LevelPlacement.BuildSlots(transform.position, -new Vector3(jitter.x, 0f, jitter.y), 1,
                                                             2.2f, 4.5f, 3, firstRow: 1, minSeparation: 0.5f)[0];
                    NetworkUnit fresh = RTSMatchManager.Instance.ServerSpawnUnit(OwnerTeamId.Value, done, spawnPos);
                    RTSMatchManager.Instance.ServerAnnounce(MatchEventKind.UnitTrained, OwnerTeamId.Value, (int)done,
                        fresh != null ? fresh.transform.position : spawnPos);
                    if (_craftQueue.Count > 0)
                    {
                        _currentCraftTimer = RTSMatchManager.Instance.GetTrainTime(_craftQueue.Peek());
                        _currentCraftTotal = Mathf.Max(0.1f, _currentCraftTimer);
                    }
                }
            }
            ServerSyncCraftState();
        }

        private void ServerSyncCraftState()
        {
            int count = _craftQueue.Count;
            if (CraftQueueCount.Value != count) CraftQueueCount.Value = count;
            int role = count > 0 ? (int)_craftQueue.Peek() : -1;
            if (CraftingRole.Value != role) CraftingRole.Value = role;
            int code = 0, slot = 0;
            foreach (UnitType queued in _craftQueue)
            {
                if (slot >= 9) break;
                code |= ((int)queued + 1) << (3 * slot);
                slot++;
            }
            if (QueueCode.Value != code) QueueCode.Value = code;
            float prog = count > 0 ? Mathf.Clamp01(1f - _currentCraftTimer / _currentCraftTotal) : 0f;
            // Quantised so we don't flood the network every frame
            if (Mathf.Abs(CraftProgress.Value - prog) >= 0.04f || (prog == 0f && CraftProgress.Value != 0f))
                CraftProgress.Value = prog;
        }

        private void ServerUpdateHearthAura(float dt)
        {
            for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
            {
                NetworkUnit u = NetworkUnit.AllUnits[i];
                if (u == null || !u.IsSpawned || u.OwnerTeamId.Value != OwnerTeamId.Value) continue;
                if ((u.transform.position - transform.position).sqrMagnitude <= 22f * 22f)
                    u.ServerHeal(4.5f * dt);
            }
        }

        private void ServerUpdateWatchtowerArrows(float dt)
        {
            _watchtowerFireCooldown -= dt;
            if (_watchtowerFireCooldown > 0f) return;
            _watchtowerFireCooldown = 1.05f;

            NetworkUnit bestTarget = null;
            float bestDistSq = 24f * 24f;

            for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
            {
                NetworkUnit u = NetworkUnit.AllUnits[i];
                if (u == null || !u.IsSpawned || !TeamRelations.AreEnemies(OwnerTeamId.Value, u.OwnerTeamId.Value)) continue;
                float dSq = (u.transform.position - transform.position).sqrMagnitude;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestTarget = u;
                }
            }

            if (bestTarget != null)
            {
                FireTowerBoltVisualRpc(transform.position + Vector3.up * 4.8f, bestTarget.transform.position, OwnerTeamId.Value);
                bestTarget.ServerTakeDamage(17f, UnitType.Ranger, transform.position, OwnerTeamId.Value, fromTower: true);
            }
        }

        [Rpc(SendTo.ClientsAndHost)]
        private void BuildingHitFxRpc(float damage, Vector3 attackerPos, bool raider, int attackerRole, int attackerTeam)
        {
            if (BattleVFX.Instance != null)
                BattleVFX.Instance.PlayBuildingHit(this, damage, attackerPos, raider, attackerRole, attackerTeam);
        }

        [Rpc(SendTo.ClientsAndHost)]
        private void BuildingDestroyedFxRpc(Vector3 pos, int ownerTeam, int kind, int killerTeam, int killerRole, bool flooded)
        {
            if (BattleVFX.Instance != null)
                BattleVFX.Instance.PlayBuildingDestroyed(this, pos, ownerTeam, kind, killerTeam, killerRole, flooded);
        }

        [Rpc(SendTo.ClientsAndHost)]
        private void FireTowerBoltVisualRpc(Vector3 from, Vector3 to, int teamId)
        {
            if (TacticalVisualDirector.Instance != null)
                TacticalVisualDirector.Instance.SpawnProjectileVisual(from, to, RTSTeamColors.GetColor(teamId), 3.2f);
        }

        public void ServerTakeDamage(float rawDamage, bool isRaiderAttack)
        {
            ServerTakeDamage(rawDamage, isRaiderAttack, transform.position, -1, -1);
        }

        /// <summary>Combat damage with attacker info (drives hit FX + kill feed). attackerTeam/Role = -1 for environment (flood).</summary>
        public void ServerTakeDamage(float rawDamage, bool isRaiderAttack, Vector3 attackerPos, int attackerTeam, int attackerRole)
        {
            if (!IsServer || !IsSpawned || _destroyedSent) return;

            float mult = 1.0f;
            if (isRaiderAttack)
            {
                mult *= 2.15f;
                if (CurrentTHState != TownHallState.Deployed)
                    mult *= 1.55f;
            }
            else if (BType == BuildingType.TownHall && CurrentTHState == TownHallState.Deployed && !IsWaterlogged.Value)
            {
                mult *= 0.80f;
            }

            float dealt = rawDamage * mult;
            Health.Value -= dealt;

            if (attackerTeam >= 0)
            {
                _lastAttackerTeam = attackerTeam;
                _lastAttackerRole = attackerRole;
                // Per-frame flood damage is tiny; only real blows get an RPC
                if (dealt >= 2f)
                    BuildingHitFxRpc(dealt, attackerPos, isRaiderAttack, attackerRole, attackerTeam);
            }

            if (Health.Value <= 0f)
            {
                int deadOwner = OwnerTeamId.Value;
                BuildingType deadType = BType;
                _destroyedSent = true;
                bool flooded = attackerTeam < 0 && IsWaterlogged.Value;
                BuildingDestroyedFxRpc(transform.position, deadOwner, (int)deadType,
                                       flooded ? -1 : _lastAttackerTeam, flooded ? -1 : _lastAttackerRole, flooded);
                NetworkObject.Despawn(true);

                if (deadType == BuildingType.TownHall && RTSMatchManager.Instance != null)
                    RTSMatchManager.Instance.ServerNotifyTownHallDestroyed(deadOwner);
            }
        }

        private void ApplyLabelPriority()
        {
            if (OverheadText == null) return;
            switch (BType)
            {
                case BuildingType.TownHall: OverheadText.Priority = 7; OverheadText.MaxVisibleDistance = 400f; break;
                case BuildingType.WarCamp: OverheadText.Priority = 5; OverheadText.MaxVisibleDistance = 200f; break;
                case BuildingType.Watchtower: OverheadText.Priority = 3; OverheadText.MaxVisibleDistance = 140f; break;
                default: OverheadText.Priority = 2; OverheadText.MaxVisibleDistance = 120f; break;
            }
            if (IsWaterlogged.Value) OverheadText.Priority = 7;
        }

        public void RefreshOverheadLabel()
        {
            if (OverheadText == null) return;
            ApplyLabelPriority();
            int tNum = OwnerTeamId.Value + 1;
            Color teamCol = Color.Lerp(RTSTeamColors.GetColor(OwnerTeamId.Value), Color.white, 0.25f);

            string typeStr = BType == BuildingType.TownHall ? "ANA KAMP"
                           : BType == BuildingType.WarCamp ? "SAVAŞ KAMPI"
                           : BType == BuildingType.NomadYurt ? "ÇADIR (+5 nüfus)"
                           : BType == BuildingType.Hearth ? "OCAK (ısı + şifa)"
                           : "GÖZCÜ KULESİ";

            if (IsWaterlogged.Value)
            {
                string floodMsg = CurrentTHState != TownHallState.Deployed ? "KERVAN SULAR ALTINDA!" : "SEL BASTI - BATIYOR!";
                OverheadText.SetTextAndColor($"[T{tNum}] {typeStr}\n<< {floodMsg} >>", new Color(1f, 0.35f, 0.28f));
            }
            else if (CurrentTHState != TownHallState.Deployed)
            {
                string st = CurrentTHState == TownHallState.Packing ? "toplanıyor"
                          : CurrentTHState == TownHallState.Mobile ? "yolda"
                          : "kuruluyor";
                OverheadText.SetTextAndColor($"[T{tNum}] {typeStr} - GÖÇ: {st}", new Color(1f, 0.90f, 0.45f));
            }
            else if (BuildProgress.Value < 1f)
            {
                OverheadText.SetTextAndColor($"[T{tNum}] {typeStr} (İNŞA %{BuildProgress.Value * 100f:F0})", new Color(1f, 0.88f, 0.45f));
            }
            else
            {
                OverheadText.SetTextAndColor($"[T{tNum}] {typeStr}", teamCol);
            }
        }

        private void ApplyInitialModeVisuals()
        {
            bool packed = CurrentTHState != TownHallState.Deployed;
            if (DeployedVisualRoot != null) DeployedVisualRoot.SetActive(!packed);
            if (CaravanPackVisualRoot != null) CaravanPackVisualRoot.SetActive(packed);
            if (AuraRingRoot != null)
                AuraRingRoot.SetActive(!packed && (BType == BuildingType.TownHall || BType == BuildingType.Hearth));
        }

        public void RefreshTeamColors()
        {
            KayKitWorldSkins.ApplyBuilding(this);
            Color col = RTSTeamColors.GetColor(OwnerTeamId.Value);
            if (TeamColoredRenderers != null)
            {
                for (int i = 0; i < TeamColoredRenderers.Length; i++)
                {
                    if (TeamColoredRenderers[i] != null)
                        RTSTeamColors.ApplyColor(TeamColoredRenderers[i], col);
                }
            }
            if (HealthBarFill != null)
                RTSTeamColors.ApplyColor(HealthBarFill.GetComponent<Renderer>(), col);
        }
    }
}
