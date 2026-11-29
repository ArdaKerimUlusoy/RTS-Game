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

        public BuildingType BType => (BuildingType)Kind.Value;
        public TownHallState CurrentTHState => (TownHallState)NomadState.Value;
        public int QueuedCount => _craftQueue.Count;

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

            _wasPackedVisual = CurrentTHState != TownHallState.Deployed;
            OwnerTeamId.OnValueChanged += (_, __) => { RefreshTeamColors(); RefreshOverheadLabel(); };
            Kind.OnValueChanged += (_, __) => { RefreshTeamColors(); RefreshOverheadLabel(); };
            NomadState.OnValueChanged += OnNomadStateChanged;
            IsWaterlogged.OnValueChanged += (_, __) => RefreshOverheadLabel();
            Health.OnValueChanged += OnHealthChanged;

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
                     : type == BuildingType.Watchtower ? 520f
                     : type == BuildingType.Hearth ? 460f
                     : 380f;

            MaxHealth.Value = hp;
            Health.Value = hp;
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

            if ((BType == BuildingType.TownHall || BType == BuildingType.WarCamp) && !IsWaterlogged.Value)
                ServerUpdateUnitCrafting(dt);

            if (BType == BuildingType.Hearth && !IsWaterlogged.Value)
                ServerUpdateHearthAura(dt);
            else if (BType == BuildingType.Watchtower && !IsWaterlogged.Value)
                ServerUpdateWatchtowerArrows(dt);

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
            if (IslandTerrainRuntime.Instance != null)
                destination = IslandTerrainRuntime.Instance.SnapToWalkableNavMesh(destination, 35f);

            _relocateTargetPos = destination;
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
                NomadState.Value = (int)TownHallState.Packing;
                _stateTimer = BType == BuildingType.TownHall ? 3.5f : 2.2f;
            }
            else if (CurrentTHState == TownHallState.Mobile && _caravanAgent != null && _caravanAgent.enabled && _caravanAgent.isOnNavMesh)
            {
                _caravanAgent.SetDestination(_relocateTargetPos);
            }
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
                        if (_caravanAgent != null)
                        {
                            _caravanAgent.enabled = true;
                            _caravanAgent.Warp(transform.position);
                            _caravanAgent.stoppingDistance = 2.0f;
                            _caravanAgent.angularSpeed = 360f;
                            _caravanAgent.acceleration = 20f;
                            _caravanAgent.SetDestination(_relocateTargetPos);
                        }
                    }
                    break;

                case TownHallState.Mobile:
                    float caravanSpeed = 9.5f * speedMult;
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
                        Vector3 next = Vector3.MoveTowards(transform.position, _relocateTargetPos, caravanSpeed * dt);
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
                _currentCraftTimer = trainSeconds;

            _craftQueue.Enqueue(unitType);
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
                    RTSMatchManager.Instance.ServerSpawnUnit(OwnerTeamId.Value, done, spawnPos);
                    if (_craftQueue.Count > 0)
                        _currentCraftTimer = RTSMatchManager.Instance.GetTrainTime(_craftQueue.Peek());
                }
            }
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
                if (u == null || !u.IsSpawned || u.OwnerTeamId.Value == OwnerTeamId.Value) continue;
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
                bestTarget.ServerTakeDamage(17f, UnitType.Ranger, transform.position);
            }
        }

        [Rpc(SendTo.ClientsAndHost)]
        private void FireTowerBoltVisualRpc(Vector3 from, Vector3 to, int teamId)
        {
            if (TacticalVisualDirector.Instance != null)
                TacticalVisualDirector.Instance.SpawnProjectileVisual(from, to, RTSTeamColors.GetColor(teamId), 3.2f);
        }

        public void ServerTakeDamage(float rawDamage, bool isRaiderAttack)
        {
            if (!IsServer || !IsSpawned) return;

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

            Health.Value -= rawDamage * mult;
            if (Health.Value <= 0f)
            {
                int deadOwner = OwnerTeamId.Value;
                BuildingType deadType = BType;
                NetworkObject.Despawn(true);

                if (deadType == BuildingType.TownHall && RTSMatchManager.Instance != null)
                    RTSMatchManager.Instance.ServerNotifyTownHallDestroyed(deadOwner);
            }
        }

        public void RefreshOverheadLabel()
        {
            if (OverheadText == null) return;
            int tNum = OwnerTeamId.Value + 1;
            Color teamCol = Color.Lerp(RTSTeamColors.GetColor(OwnerTeamId.Value), Color.white, 0.25f);

            string typeStr = BType == BuildingType.TownHall ? "TOWN HALL"
                           : BType == BuildingType.WarCamp ? "War Camp"
                           : BType == BuildingType.NomadYurt ? "Yurt (+5)"
                           : BType == BuildingType.Hearth ? "Hearth"
                           : "Watchtower";

            if (IsWaterlogged.Value)
            {
                string floodMsg = CurrentTHState != TownHallState.Deployed ? "FLOODED CARAVAN!" : "FLOODED - SINKING!";
                OverheadText.SetTextAndColor($"[T{tNum}] {typeStr}\n<< {floodMsg} >>", new Color(1f, 0.35f, 0.28f));
            }
            else if (CurrentTHState != TownHallState.Deployed)
            {
                OverheadText.SetTextAndColor($"[T{tNum}] CARAVAN ({CurrentTHState})", new Color(1f, 0.90f, 0.45f));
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
