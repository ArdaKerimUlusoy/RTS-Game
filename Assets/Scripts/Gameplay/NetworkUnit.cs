using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;
using RTS.Simulation;

namespace RTS.Gameplay
{
    public static class InfantryFormationHelper
    {
        public static void AssignFormationTargets(List<NetworkUnit> units, Vector3 destination, Vector3? facingOrigin = null)
        {
            if (units == null || units.Count == 0) return;

            if (IslandTerrainRuntime.Instance != null)
                destination = IslandTerrainRuntime.Instance.SnapToWalkableNavMesh(destination, 28f);

            Vector3 centroid = Vector3.zero;
            int validCount = 0;
            for (int i = 0; i < units.Count; i++)
            {
                if (units[i] != null)
                {
                    centroid += units[i].transform.position;
                    validCount++;
                }
            }
            if (validCount == 0) return;
            centroid /= validCount;

            Vector3 origin = facingOrigin ?? centroid;
            Vector3 forward = destination - origin;
            forward.y = 0f;
            if (forward.sqrMagnitude < 0.05f)
                forward = Vector3.forward;
            else
                forward.Normalize();

            Vector3 right = new Vector3(forward.z, 0f, -forward.x);

            List<NetworkUnit> vanguards = new List<NetworkUnit>();
            List<NetworkUnit> rangers = new List<NetworkUnit>();
            List<NetworkUnit> raiders = new List<NetworkUnit>();

            for (int i = 0; i < units.Count; i++)
            {
                NetworkUnit u = units[i];
                if (u == null) continue;
                if (u.Role == UnitType.Vanguard) vanguards.Add(u);
                else if (u.Role == UnitType.Ranger) rangers.Add(u);
                else raiders.Add(u);
            }

            // Desired classic formation (front rank, archers behind, raider wings)...
            List<NetworkUnit> order = new List<NetworkUnit>();
            List<Vector3> slots = new List<Vector3>();
            PlaceRank(vanguards, destination + forward * 2.0f, right, forward, spacing: 2.1f, maxPerRow: 7, order, slots);
            PlaceRank(rangers, destination - forward * 2.6f, right, forward, spacing: 2.2f, maxPerRow: 7, order, slots);

            float halfWidth = Mathf.Max(5.0f, Mathf.Min(7, Mathf.Max(vanguards.Count, rangers.Count)) * 1.15f + 2.8f);
            for (int i = 0; i < raiders.Count; i++)
            {
                bool leftWing = (i % 2 == 0);
                int wingIdx = i / 2;
                float sideSign = leftWing ? -1f : 1f;
                Vector3 slot = destination
                             + right * (sideSign * (halfWidth + (wingIdx % 2) * 2.0f))
                             - forward * ((wingIdx / 2) * 2.2f);
                order.Add(raiders[i]);
                slots.Add(slot);
            }

            // ...but every slot must stay on the clicked level (bridge deck, plateau). Slots that would fall off
            // the edge are moved to new rows growing BACKWARDS along the NavMesh on the same level.
            KeepSlotsOnLevel(slots, destination, forward, spacing: 2.1f, rowSpacing: 2.3f, maxPerRow: 7);

            for (int i = 0; i < order.Count; i++)
                order[i].ServerOrderMove(slots[i], forward);
        }

        /// <summary>Replaces every slot that is not on the destination's level with a same-level slot behind the group.</summary>
        public static void KeepSlotsOnLevel(List<Vector3> slots, Vector3 destination, Vector3 forward,
                                            float spacing, float rowSpacing, int maxPerRow)
        {
            if (slots == null || slots.Count == 0) return;
            float levelY = destination.y;
            List<Vector3> valid = new List<Vector3>(slots.Count);
            List<int> bad = new List<int>();
            for (int i = 0; i < slots.Count; i++)
            {
                if (LevelPlacement.TrySampleOnLevel(slots[i], levelY, out Vector3 snapped))
                {
                    slots[i] = snapped;
                    valid.Add(snapped);
                }
                else bad.Add(i);
            }
            if (bad.Count == 0) return;

            List<Vector3> extra = LevelPlacement.BuildSlots(destination, forward, bad.Count, spacing, rowSpacing, maxPerRow,
                                                            firstRow: 0, footprintHalf: 0f, occupied: valid,
                                                            minSeparation: spacing * 0.85f);
            for (int i = 0; i < bad.Count; i++)
                slots[bad[i]] = extra[i];
        }

        /// <summary>
        /// Tight capture ring formation directly inside a NetworkResourceNode's CaptureRadius
        /// so all assigned units stand inside the ring and contribute full capture speed.
        /// </summary>
        public static void AssignNodeCaptureTargets(List<NetworkUnit> units, Vector3 nodePos, Vector3? facingOrigin = null)
        {
            if (units == null || units.Count == 0) return;

            if (IslandTerrainRuntime.Instance != null)
                nodePos = IslandTerrainRuntime.Instance.SnapToWalkableNavMesh(nodePos, 18f);

            Vector3 centroid = Vector3.zero;
            int validCount = 0;
            for (int i = 0; i < units.Count; i++)
            {
                if (units[i] != null)
                {
                    centroid += units[i].transform.position;
                    validCount++;
                }
            }
            if (validCount == 0) return;
            centroid /= validCount;

            Vector3 origin = facingOrigin ?? centroid;
            Vector3 forward = nodePos - origin;
            forward.y = 0f;
            if (forward.sqrMagnitude < 0.05f)
                forward = Vector3.forward;
            else
                forward.Normalize();

            int total = units.Count;
            for (int i = 0; i < total; i++)
            {
                NetworkUnit u = units[i];
                if (u == null) continue;

                if (total == 1)
                {
                    u.ServerOrderMove(nodePos + forward * 1.2f, forward);
                    continue;
                }

                float ringRadius = u.Role == UnitType.Ranger ? 2.6f : (i < 6 ? 4.2f : 6.4f);
                float angle = (i / (float)Mathf.Min(total, 8)) * Mathf.PI * 2f;
                Vector3 offset = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * ringRadius;
                u.ServerOrderMove(nodePos + offset, forward);
            }
        }

        private static void PlaceRank(List<NetworkUnit> group, Vector3 rankCenter, Vector3 right, Vector3 forward, float spacing, int maxPerRow,
                                      List<NetworkUnit> order, List<Vector3> slots)
        {
            for (int i = 0; i < group.Count; i++)
            {
                int row = i / maxPerRow;
                int col = i % maxPerRow;
                int countInThisRow = Mathf.Min(maxPerRow, group.Count - row * maxPerRow);
                float lateralOffset = (col - (countInThisRow - 1) * 0.5f) * spacing;
                Vector3 slot = rankCenter + right * lateralOffset - forward * (row * 2.3f);
                order.Add(group[i]);
                slots.Add(slot);
            }
        }
    }

    /// <summary>
    /// Server-authoritative NGO Unit powered by Unity NavMeshAgent:
    /// - Never gets stuck on walls or falls off bridges (strictly follows baked NavMesh & dynamic NavMeshObstacles!)
    /// - Explicit Flood Mire & Drowning when caught in rising water (-55% speed, 0 DPS, 28 HP/s drowning + scrambles uphill!)
    /// - Crisp 3D Overhead Billboard Text showing Team + Unit Role + Status ([SCOUT], [Kalkanli], [Okcu], [Akinci], [DROWNING!])
    /// </summary>
    public class NetworkUnit : NetworkBehaviour
    {
        public static readonly List<NetworkUnit> AllUnits = new List<NetworkUnit>();

        public NetworkVariable<int> OwnerTeamId = new NetworkVariable<int>(0);
        public NetworkVariable<int> UnitRole = new NetworkVariable<int>((int)UnitType.Vanguard);
        public NetworkVariable<bool> IsScout = new NetworkVariable<bool>(false);
        public NetworkVariable<float> Health = new NetworkVariable<float>(165f);
        public NetworkVariable<float> MaxHealth = new NetworkVariable<float>(165f);
        public NetworkVariable<bool> InShieldwallFormation = new NetworkVariable<bool>(false);
        public NetworkVariable<bool> IsFloodMired = new NetworkVariable<bool>(false);
        public NetworkVariable<Vector3> SyncedPos = new NetworkVariable<Vector3>();
        public NetworkVariable<float> SyncedYaw = new NetworkVariable<float>(0f);
        public NetworkVariable<Vector3> SyncedMoveTarget = new NetworkVariable<Vector3>();
        public NetworkVariable<bool> SyncedIsMoving = new NetworkVariable<bool>(false);

        [Header("Visual Parts")]
        public Renderer[] TeamRenderers;
        public GameObject VanguardVisual;
        public GameObject RangerVisual;
        public GameObject RaiderVisual;
        public GameObject ScoutBeaconRoot;
        public Transform ScoutRadarRing;
        public GameObject SelectionRing;
        public Transform HealthBarFill;
        public WorldBillboardLabel OverheadText;

        private NavMeshAgent _agent;
        private Vector3 _moveDestination;
        private Vector3 _desiredFacing = Vector3.forward;
        private bool _hasMoveOrder;
        private bool _playerMoveOrder;   // explicit right-click move: no auto-target until arrival
        private float _playerMoveUntil;  // safety: never ignore enemies longer than this (unreachable target)
        private float _attackCooldown;
        private bool _isLocallySelected;

        // Battle readability (client visuals + server-side last-hit bookkeeping for the kill feed)
        private UnitVisualAnimator _anim;
        private int _lastAttackerTeam = -1;
        private int _lastAttackerRole = -1; // -2 = Watchtower
        private Vector3 _lastAttackerPos;
        private int _lastHitCause;          // 0 melee, 1 ranged, 2 tower
        private bool _deathSent;

        public UnitType Role => (UnitType)UnitRole.Value;
        public UnitVisualAnimator VisualAnimator => _anim;

        /// <summary>The currently visible body (Vanguard / Ranger / Raider-or-Scout steed).</summary>
        public GameObject GetActiveVisualRoot()
        {
            if (IsScout.Value || Role == UnitType.Raider) return RaiderVisual;
            return Role == UnitType.Ranger ? RangerVisual : VanguardVisual;
        }

        public bool HasActiveMoveIndicator(out Vector3 dest)
        {
            dest = SyncedMoveTarget.Value;
            return SyncedIsMoving.Value;
        }

        private void Awake()
        {
            _agent = GetComponent<NavMeshAgent>();
            if (_agent != null)
                _agent.enabled = false; // Enabled only on Server after NavMesh snap!
        }

        public override void OnNetworkSpawn()
        {
            if (!AllUnits.Contains(this))
                AllUnits.Add(this);

            if (OverheadText == null)
            {
                OverheadText = GetComponentInChildren<WorldBillboardLabel>();
                if (OverheadText == null)
                    OverheadText = WorldBillboardLabel.Attach(transform, new Vector3(0f, 3.1f, 0f), "", Color.white, 0.15f);
            }
            if (OverheadText != null)
            {
                OverheadText.MaxVisibleDistance = 120f; // far zoom = battle markers & foot discs, close zoom = labels
                OverheadText.Priority = 1;
            }

            _anim = GetComponent<UnitVisualAnimator>();
            if (_anim == null) _anim = gameObject.AddComponent<UnitVisualAnimator>();
            _anim.Bind(this);

            if (IsServer)
            {
                EnableAgentOnNavMesh(transform.position);
                SyncedPos.Value = transform.position;
                SyncedYaw.Value = transform.eulerAngles.y;
                _moveDestination = transform.position;
                SyncedMoveTarget.Value = transform.position;
            }
            else
            {
                if (_agent != null) _agent.enabled = false;
                transform.position = SyncedPos.Value;
                transform.rotation = Quaternion.Euler(0f, SyncedYaw.Value, 0f);
            }

            OwnerTeamId.OnValueChanged += (_, __) => RefreshVisuals();
            UnitRole.OnValueChanged += (_, __) => RefreshVisuals();
            IsScout.OnValueChanged += (_, __) => RefreshVisuals();
            InShieldwallFormation.OnValueChanged += (_, __) => RefreshOverheadLabel();
            IsFloodMired.OnValueChanged += (_, __) => RefreshOverheadLabel();
            Health.OnValueChanged += OnHealthChanged;

            ApplyIndicatorHeights();
            RefreshVisuals();
            UpdateHealthBar();
            TweenJuice.PlayPopIn(gameObject, 0.34f);
        }

        /// <summary>
        /// Keeps unit ground rings strictly above resource TerritoryRings (top y=0.055) and separated from each other
        /// with a small per-unit micro-offset so overlapping units never z-fight.
        /// </summary>
        private void ApplyIndicatorHeights()
        {
            float unitJitter = (NetworkObjectId % 16UL) * 0.002f; // 0..0.030m
            if (ScoutRadarRing != null)
            {
                Vector3 p = ScoutRadarRing.localPosition;
                Vector3 s = ScoutRadarRing.localScale;
                ScoutRadarRing.localPosition = new Vector3(p.x, 0.15f + unitJitter, p.z);
                ScoutRadarRing.localScale = new Vector3(s.x, 0.012f, s.z);
            }
            if (SelectionRing != null)
            {
                Transform st = SelectionRing.transform;
                Vector3 p = st.localPosition;
                Vector3 s = st.localScale;
                st.localPosition = new Vector3(p.x, 0.26f + unitJitter, p.z);
                st.localScale = new Vector3(s.x, 0.015f, s.z);
            }
        }

        private void EnableAgentOnNavMesh(Vector3 desiredPos)
        {
            if (IslandTerrainRuntime.Instance != null)
                desiredPos = IslandTerrainRuntime.Instance.SnapToWalkableNavMesh(desiredPos, 30f);

            transform.position = desiredPos;
            if (_agent != null)
            {
                _agent.enabled = true;
                bool warped = _agent.Warp(desiredPos);
                if (!warped || !_agent.isOnNavMesh)
                {
                    _agent.enabled = false;
                    return;
                }
                _agent.stoppingDistance = 0.8f;
                _agent.angularSpeed = 540f;
                _agent.acceleration = 28f;
                _agent.autoBraking = true;
                _agent.obstacleAvoidanceType = ObstacleAvoidanceType.MedQualityObstacleAvoidance;
            }
        }

        public override void OnNetworkDespawn()
        {
            AllUnits.Remove(this);
        }

        public override void OnDestroy()
        {
            base.OnDestroy();
            AllUnits.Remove(this);
        }

        private void OnHealthChanged(float prev, float next)
        {
            UpdateHealthBar();
            if (next < prev - 1f)
                TweenJuice.PlayHitPunch(gameObject, 0.16f);
        }

        private void UpdateHealthBar()
        {
            if (HealthBarFill == null || HealthBarFill.parent == null) return;
            float ratio = Mathf.Clamp01(Health.Value / Mathf.Max(1f, MaxHealth.Value));
            HealthBarFill.localScale = new Vector3(Mathf.Max(0.02f, ratio * 1.5f), 0.12f, 0.12f);
            HealthBarFill.parent.gameObject.SetActive(ratio < 0.98f);
        }

        public void SetSelectedLocal(bool selected)
        {
            _isLocallySelected = selected;
            if (SelectionRing != null)
                SelectionRing.SetActive(selected);
        }

        public void ServerInitialize(int teamId, UnitType role, Vector3 spawnPos, bool isScoutUnit = false)
        {
            OwnerTeamId.Value = teamId;
            UnitRole.Value = (int)role;
            IsScout.Value = isScoutUnit;

            float hp = isScoutUnit ? 135f
                     : role == UnitType.Vanguard ? 165f
                     : role == UnitType.Ranger ? 86f
                     : 104f;
            MaxHealth.Value = hp;
            Health.Value = hp;

            EnableAgentOnNavMesh(spawnPos);
            _moveDestination = transform.position;
            SyncedPos.Value = transform.position;
            SyncedMoveTarget.Value = transform.position;
            RefreshVisuals();
            UpdateHealthBar();
        }

        private NetworkUnit _forcedTargetUnit;
        private NetworkBuilding _forcedTargetBuilding;

        public void ServerOrderFocusUnit(NetworkUnit target)
        {
            if (!IsServer || target == null || !target.IsSpawned) return;
            _forcedTargetUnit = target;
            _forcedTargetBuilding = null;
            _hasMoveOrder = false;
            SyncedMoveTarget.Value = target.transform.position;
            SyncedIsMoving.Value = true;
            if (_agent != null && _agent.enabled && _agent.isOnNavMesh)
            {
                _agent.isStopped = false;
                _agent.SetDestination(target.transform.position);
            }
        }

        public void ServerOrderFocusBuilding(NetworkBuilding target)
        {
            if (!IsServer || target == null || !target.IsSpawned) return;
            _forcedTargetBuilding = target;
            _forcedTargetUnit = null;
            _hasMoveOrder = false;
            SyncedMoveTarget.Value = target.transform.position;
            SyncedIsMoving.Value = true;
            if (_agent != null && _agent.enabled && _agent.isOnNavMesh)
            {
                _agent.isStopped = false;
                _agent.SetDestination(target.transform.position);
            }
        }

        public void ServerOrderMove(Vector3 targetPos, Vector3 facing)
        {
            if (!IsServer) return;
            _forcedTargetUnit = null;
            _forcedTargetBuilding = null;
            if (IslandTerrainRuntime.Instance != null)
                targetPos = IslandTerrainRuntime.Instance.SnapToWalkableNavMesh(targetPos, 38f);

            _moveDestination = targetPos;
            SyncedMoveTarget.Value = targetPos;
            SyncedIsMoving.Value = true;
            if (facing.sqrMagnitude > 0.01f)
                _desiredFacing = facing.normalized;
            _hasMoveOrder = true;
            _playerMoveOrder = false;

            // A unit whose agent dropped off the NavMesh (knocked off a ledge, flood, bad spawn) used to ignore
            // every move order forever: put it back on the NavMesh first.
            if (_agent != null && !IsFloodMired.Value && (!_agent.enabled || !_agent.isOnNavMesh))
                EnableAgentOnNavMesh(transform.position);

            if (_agent != null && _agent.enabled && _agent.isOnNavMesh)
            {
                _agent.isStopped = false;
                _agent.SetDestination(_moveDestination);
            }
        }

        /// <summary>Called after a player's right-click move: the unit walks to its slot and only then
        /// starts auto-attacking again (explicit focus-fire orders still work).</summary>
        public void ServerMarkPlayerMoveOrder()
        {
            if (!IsServer || !_hasMoveOrder) return;
            _playerMoveOrder = true;
            _playerMoveUntil = Time.time + 30f;
        }

        public void ServerOnSeasonalNavMeshUpdated()
        {
            if (!IsServer || !IsSpawned || IslandTerrainRuntime.Instance == null) return;

            bool submerged = IslandTerrainRuntime.Instance.IsPositionSubmerged(transform.position);
            if (!submerged)
            {
                Vector3 surfacePos = transform.position;
                surfacePos.y = IslandTerrainRuntime.Instance.SampleWalkableSurfaceY(surfacePos);

                if (_agent != null)
                {
                    if (!_agent.enabled || !_agent.isOnNavMesh || Mathf.Abs(transform.position.y - surfacePos.y) > 0.35f)
                    {
                        EnableAgentOnNavMesh(surfacePos);
                    }

                    if (_hasMoveOrder && _agent.enabled && _agent.isOnNavMesh)
                    {
                        _moveDestination = IslandTerrainRuntime.Instance.SnapToWalkableNavMesh(_moveDestination, 42f);
                        SyncedMoveTarget.Value = _moveDestination;
                        _agent.isStopped = false;
                        _agent.SetDestination(_moveDestination);
                    }
                }
            }
        }

        private void Update()
        {
            if (!IsSpawned) return;

            if (IsScout.Value && ScoutRadarRing != null)
            {
                float pulse = 6.0f + 1.6f * Mathf.Sin(Time.unscaledTime * 4.2f);
                ScoutRadarRing.localScale = new Vector3(pulse, 0.04f, pulse);
            }

            if (!IsServer)
            {
                transform.position = Vector3.Lerp(transform.position, SyncedPos.Value, 14f * Time.deltaTime);
                Quaternion targetRot = Quaternion.Euler(0f, SyncedYaw.Value, 0f);
                transform.rotation = Quaternion.Slerp(transform.rotation, targetRot, 14f * Time.deltaTime);
                return;
            }

            float dt = Time.deltaTime;
            ServerUpdateFloodMireAndShieldwall(dt);
            if (!IsSpawned) return;

            ServerUpdateCombatAndNavAgent(dt);

            if ((transform.position - SyncedPos.Value).sqrMagnitude > 0.002f)
                SyncedPos.Value = transform.position;

            float yaw = transform.eulerAngles.y;
            if (Mathf.Abs(Mathf.DeltaAngle(yaw, SyncedYaw.Value)) > 1.5f)
                SyncedYaw.Value = yaw;
        }

        private void ServerUpdateFloodMireAndShieldwall(float dt)
        {
            bool submerged = IslandTerrainRuntime.Instance != null &&
                             IslandTerrainRuntime.Instance.IsPositionSubmerged(transform.position);

            if (IsFloodMired.Value != submerged)
                IsFloodMired.Value = submerged;

            // EXPLICIT WATER / FLOOD SUBMERSION ("WHEN THE FLOOD EATS YOU"):
            // Unit is mired (-55% speed), cannot attack, takes 28 HP/s drowning damage, and scrambles toward dry ground!
            if (submerged)
            {
                Health.Value -= 28f * dt;
                if (Health.Value <= 0f)
                {
                    ServerDie(drowned: true);
                    return;
                }

                if (IslandTerrainRuntime.Instance != null)
                {
                    Vector3 escapePos = IslandTerrainRuntime.Instance.FindNearestDryHighground(transform.position);
                    _moveDestination = escapePos;
                    SyncedMoveTarget.Value = escapePos;
                    SyncedIsMoving.Value = true;
                    _hasMoveOrder = true;

                    if (_agent != null && _agent.enabled && _agent.isOnNavMesh)
                    {
                        _agent.isStopped = false;
                        _agent.SetDestination(escapePos);
                    }
                    else
                    {
                        // Water carved out NavMesh beneath unit: wade directly toward dry ground until re-entering walkable NavMesh!
                        if (_agent != null && _agent.enabled)
                            _agent.enabled = false;

                        float wadeSpeed = (IsScout.Value ? 15.5f : Role == UnitType.Vanguard ? 6.8f : Role == UnitType.Ranger ? 8.0f : 11.5f) * 0.45f;
                        Vector3 next = Vector3.MoveTowards(transform.position, escapePos, wadeSpeed * dt);
                        next.y = IslandTerrainRuntime.Instance.SampleWalkableSurfaceY(next);
                        FaceTowards(escapePos, dt);
                        transform.position = next;
                    }
                }
            }
            else if (_agent != null && (!_agent.enabled || !_agent.isOnNavMesh))
            {
                // Unit just escaped water back onto dry land: re-engage NavMeshAgent!
                EnableAgentOnNavMesh(transform.position);
                if (_hasMoveOrder && _agent.enabled && _agent.isOnNavMesh)
                {
                    _agent.isStopped = false;
                    _agent.SetDestination(_moveDestination);
                }
            }

            if (Role == UnitType.Vanguard)
            {
                int nearbyVanguards = 0;
                if (!submerged)
                {
                    for (int i = 0; i < AllUnits.Count; i++)
                    {
                        NetworkUnit other = AllUnits[i];
                        if (other == null || other == this || !other.IsSpawned) continue;
                        if (other.OwnerTeamId.Value == OwnerTeamId.Value && other.Role == UnitType.Vanguard)
                        {
                            if ((other.transform.position - transform.position).sqrMagnitude <= 5.0f * 5.0f)
                                nearbyVanguards++;
                        }
                    }
                }
                bool activeWall = nearbyVanguards >= 1;
                if (InShieldwallFormation.Value != activeWall)
                    InShieldwallFormation.Value = activeWall;
            }
        }

        private void ServerUpdateCombatAndNavAgent(float dt)
        {
            _attackCooldown -= dt;

            bool isStarving = RTSMatchManager.Instance != null && RTSMatchManager.Instance.IsPlayerStarving(OwnerTeamId.Value);
            LineUpgradeFlags upgrades = RTSMatchManager.Instance != null
                ? RTSMatchManager.Instance.GetPlayerUpgrades(OwnerTeamId.Value)
                : LineUpgradeFlags.None;

            UpdateAgentSpeed(isStarving, upgrades);

            // Waterlogged units in floodwater cannot attack—they can only try to wade to safety!
            if (IsFloodMired.Value)
                return;

            bool scoutPeace = RTSMatchManager.Instance != null && RTSMatchManager.Instance.CurrentPhase == ClimatePhase.ScoutSetup;

            if (!scoutPeace)
            {
                float baseRange = Role == UnitType.Ranger ? 17.5f : 3.2f;
                if (Role == UnitType.Ranger && transform.position.y >= IslandTerrainRuntime.HighPlateauY - 1.0f)
                    baseRange += 4.5f; // High-ground cliff volley range!

                // Validate explicit player focus-fire targets first!
                if (_forcedTargetUnit != null && (!_forcedTargetUnit.IsSpawned || _forcedTargetUnit.Health.Value <= 0.01f))
                    _forcedTargetUnit = null;
                if (_forcedTargetBuilding != null && (!_forcedTargetBuilding.IsSpawned || _forcedTargetBuilding.Health.Value <= 0.01f))
                    _forcedTargetBuilding = null;

                bool hasForced = _forcedTargetUnit != null || _forcedTargetBuilding != null;
                bool autoTarget = !hasForced && !(_playerMoveOrder && _hasMoveOrder && Time.time < _playerMoveUntil);
                NetworkUnit targetUnit = _forcedTargetUnit != null
                    ? _forcedTargetUnit
                    : (autoTarget ? FindBestUnitTarget(baseRange + (IsScout.Value ? 2.5f : 8.5f)) : null);
                NetworkBuilding targetBuilding = _forcedTargetBuilding != null
                    ? _forcedTargetBuilding
                    : (targetUnit == null && autoTarget ? FindBestBuildingTarget(baseRange + 7.5f) : null);

                if (targetUnit != null)
                {
                    float dist = Vector3.Distance(transform.position, targetUnit.transform.position);
                    if (dist <= baseRange)
                    {
                        if (_agent != null && _agent.enabled && _agent.isOnNavMesh)
                            _agent.isStopped = true;

                        FaceTowards(targetUnit.transform.position, dt);
                        if (_attackCooldown <= 0f)
                        {
                            _attackCooldown = 0.88f;
                            float dps = GetBaseDPS(upgrades) * 0.88f * (isStarving ? 0.78f : 1.0f);
                            // High-ground / Drought Shallow Ford Cliff Ambush bonus!
                            if (Role == UnitType.Ranger && transform.position.y > targetUnit.transform.position.y + 2.2f)
                                dps *= 1.32f;
                            if (Role == UnitType.Ranger && (upgrades & LineUpgradeFlags.HighGroundVolley) != 0)
                                dps *= 1.18f;

                            AttackFxRpc(transform.position, targetUnit.transform.position, OwnerTeamId.Value, false);
                            targetUnit.ServerTakeDamage(dps, Role, transform.position, OwnerTeamId.Value);
                        }
                        return;
                    }
                    else if (_forcedTargetUnit != null || (!IsScout.Value && (!_hasMoveOrder || dist < 11f)))
                    {
                        if (_agent != null && _agent.enabled && _agent.isOnNavMesh)
                        {
                            _agent.isStopped = false;
                            _agent.SetDestination(targetUnit.transform.position);
                            SyncedMoveTarget.Value = targetUnit.transform.position;
                            SyncedIsMoving.Value = true;
                        }
                        return;
                    }
                }
                else if (targetBuilding != null && (_forcedTargetBuilding != null || !IsScout.Value))
                {
                    float dist = Vector3.Distance(transform.position, targetBuilding.transform.position);
                    if (dist <= baseRange + 3.2f)
                    {
                        if (_agent != null && _agent.enabled && _agent.isOnNavMesh)
                            _agent.isStopped = true;

                        FaceTowards(targetBuilding.transform.position, dt);
                        if (_attackCooldown <= 0f)
                        {
                            _attackCooldown = 0.92f;
                            float dmg = GetBaseDPS(upgrades) * 0.92f * (isStarving ? 0.78f : 1.0f);
                            if (Role == UnitType.Raider && (upgrades & LineUpgradeFlags.TorchRaid) != 0)
                                dmg *= 1.30f;

                            AttackFxRpc(transform.position, targetBuilding.transform.position, OwnerTeamId.Value, true);
                            targetBuilding.ServerTakeDamage(dmg, Role == UnitType.Raider, transform.position, OwnerTeamId.Value, (int)Role);
                        }
                        return;
                    }
                    else if (_forcedTargetBuilding != null)
                    {
                        if (_agent != null && _agent.enabled && _agent.isOnNavMesh)
                        {
                            _agent.isStopped = false;
                            _agent.SetDestination(targetBuilding.transform.position);
                            SyncedMoveTarget.Value = targetBuilding.transform.position;
                            SyncedIsMoving.Value = true;
                        }
                        return;
                    }
                }
            }

            // Follow baked NavMesh path!
            if (_agent != null && _agent.enabled && _agent.isOnNavMesh)
            {
                if (_hasMoveOrder)
                {
                    _agent.isStopped = false;
                    if (!_agent.pathPending && _agent.remainingDistance <= _agent.stoppingDistance + 0.4f)
                    {
                        _hasMoveOrder = false;
                        _playerMoveOrder = false;
                        SyncedIsMoving.Value = false;
                        _agent.isStopped = true;
                        FaceDirection(_desiredFacing, dt);
                    }
                }
                else
                {
                    if (SyncedIsMoving.Value) SyncedIsMoving.Value = false;
                }
            }
        }

        private void UpdateAgentSpeed(bool isStarving, LineUpgradeFlags upgrades)
        {
            if (_agent == null || !_agent.enabled) return;

            float spd = IsScout.Value ? 15.5f
                      : Role == UnitType.Vanguard ? 6.8f
                      : Role == UnitType.Ranger ? 8.0f
                      : 11.5f;

            if (Role == UnitType.Raider && (upgrades & LineUpgradeFlags.TorchRaid) != 0)
                spd *= 1.15f;
            if (isStarving)
                spd *= 0.78f;

            // Flood Mire (-55% speed while wading out of floodwater!)
            if (IsFloodMired.Value)
            {
                spd *= 0.45f;
            }
            else if (RTSMatchManager.Instance != null)
            {
                // River gorge speed modifiers: 1.35x in Drought dry riverbed, 0.85x wading Shallow Ford in Temperate!
                bool inRiverGorge = Mathf.Abs(transform.position.x) < 26f && transform.position.y < IslandTerrainRuntime.LowlandValleyY - 0.5f;
                if (inRiverGorge)
                {
                    if (RTSMatchManager.Instance.CurrentPhase == ClimatePhase.Drought) spd *= 1.35f;
                    else if (RTSMatchManager.Instance.CurrentPhase == ClimatePhase.Temperate) spd *= 0.85f;
                    else if (RTSMatchManager.Instance.CurrentPhase == ClimatePhase.WinterFreeze) spd *= 1.22f;
                }
            }

            _agent.speed = spd;
        }

        // =====================================================================
        // BATTLE FX RPCs (visual only — server decides, every client renders)
        // =====================================================================

        [Rpc(SendTo.ClientsAndHost)]
        private void AttackFxRpc(Vector3 from, Vector3 to, int teamId, bool toBuilding)
        {
            if (_anim != null) _anim.PlayAttack(to);
            if (BattleVFX.Instance != null)
                BattleVFX.Instance.PlayAttack(from, to, teamId, Role, IsScout.Value, toBuilding);
            else if (Role == UnitType.Ranger && TacticalVisualDirector.Instance != null)
                TacticalVisualDirector.Instance.SpawnProjectileVisual(from, to, RTSTeamColors.GetColor(teamId), 2.6f);
        }

        [Rpc(SendTo.ClientsAndHost)]
        private void HitFxRpc(float damage, int flags, Vector3 attackerPos, int attackerRole, int attackerTeam)
        {
            if (BattleVFX.Instance != null)
                BattleVFX.Instance.PlayUnitHit(this, damage, (HitFxFlags)flags, attackerPos, attackerRole, attackerTeam);
        }

        [Rpc(SendTo.ClientsAndHost)]
        private void DeathFxRpc(Vector3 pos, int victimTeam, int victimRole, bool scout, int killerTeam, int killerRole, Vector3 killerPos, int cause)
        {
            if (BattleVFX.Instance != null)
                BattleVFX.Instance.PlayUnitDeath(this, pos, victimTeam, victimRole, scout, killerTeam, killerRole, killerPos, cause);
        }

        private void ServerDie(bool drowned)
        {
            if (!IsServer || !IsSpawned || _deathSent) return;
            _deathSent = true;
            int cause = drowned ? 3 : _lastHitCause;
            DeathFxRpc(transform.position, OwnerTeamId.Value, (int)Role, IsScout.Value,
                       drowned ? -1 : _lastAttackerTeam, drowned ? -1 : _lastAttackerRole, _lastAttackerPos, cause);
            NetworkObject.Despawn(true);
        }

        private float GetBaseDPS(LineUpgradeFlags upgrades)
        {
            if (IsScout.Value) return 7.5f;
            switch (Role)
            {
                case UnitType.Vanguard:
                    return 10.5f * ((upgrades & LineUpgradeFlags.ShieldwallBrace) != 0 ? 1.22f : 1.0f);
                case UnitType.Ranger:
                    return 14.2f;
                default:
                    return 12.8f;
            }
        }

        private void FaceTowards(Vector3 target, float dt)
        {
            Vector3 dir = target - transform.position;
            dir.y = 0f;
            if (dir.sqrMagnitude > 0.01f)
                FaceDirection(dir.normalized, dt);
        }

        private void FaceDirection(Vector3 dir, float dt)
        {
            Quaternion rot = Quaternion.LookRotation(dir, Vector3.up);
            transform.rotation = Quaternion.Slerp(transform.rotation, rot, 12f * dt);
        }

        private NetworkUnit FindBestUnitTarget(float searchRadius)
        {
            NetworkUnit best = null;
            float bestScore = float.MinValue;
            float rSq = searchRadius * searchRadius;

            for (int i = 0; i < AllUnits.Count; i++)
            {
                NetworkUnit cand = AllUnits[i];
                if (cand == null || !cand.IsSpawned || !TeamRelations.AreEnemies(OwnerTeamId.Value, cand.OwnerTeamId.Value)) continue;
                float dSq = (cand.transform.position - transform.position).sqrMagnitude;
                if (dSq > rSq) continue;

                float priority = -Mathf.Sqrt(dSq);
                if (Role == UnitType.Vanguard && cand.Role == UnitType.Raider) priority += 8f;
                if (Role == UnitType.Ranger && cand.Role == UnitType.Vanguard) priority += 7f;
                if (Role == UnitType.Raider && cand.Role == UnitType.Ranger) priority += 9f;

                if (priority > bestScore)
                {
                    bestScore = priority;
                    best = cand;
                }
            }
            return best;
        }

        private NetworkBuilding FindBestBuildingTarget(float searchRadius)
        {
            NetworkBuilding best = null;
            float bestDistSq = searchRadius * searchRadius;

            for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
            {
                NetworkBuilding b = NetworkBuilding.AllBuildings[i];
                if (b == null || !b.IsSpawned || !TeamRelations.AreEnemies(OwnerTeamId.Value, b.OwnerTeamId.Value)) continue;
                float dSq = (b.transform.position - transform.position).sqrMagnitude;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    best = b;
                }
            }
            return best;
        }

        public void ServerTakeDamage(float incomingDamage, UnitType attackerRole, Vector3 attackerPos, int attackerTeam = -1, bool fromTower = false)
        {
            if (!IsServer || !IsSpawned || _deathSent) return;

            float mult = 1.0f;
            bool blocked = false;
            if (attackerRole == UnitType.Vanguard && Role == UnitType.Raider)
                mult *= 2.15f;
            else if (attackerRole == UnitType.Ranger && Role == UnitType.Vanguard)
                mult *= 1.65f;
            else if (attackerRole == UnitType.Raider && Role == UnitType.Ranger)
                mult *= IsScreenedByFriendlyVanguard() ? 0.75f : 2.25f;
            else if (attackerRole == UnitType.Raider && Role == UnitType.Vanguard)
                mult *= 0.55f;

            if (Role == UnitType.Vanguard && InShieldwallFormation.Value)
            {
                Vector3 toAttacker = (attackerPos - transform.position).normalized;
                float frontDot = Vector3.Dot(transform.forward, new Vector3(toAttacker.x, 0f, toAttacker.z).normalized);
                if (frontDot > -0.15f)
                {
                    bool hasBrace = RTSMatchManager.Instance != null &&
                                    (RTSMatchManager.Instance.GetPlayerUpgrades(OwnerTeamId.Value) & LineUpgradeFlags.ShieldwallBrace) != 0;
                    mult *= hasBrace ? 0.62f : 0.76f;
                    blocked = true;
                }
            }

            float dealt = incomingDamage * mult;
            Health.Value -= dealt;

            _lastAttackerTeam = attackerTeam;
            _lastAttackerRole = fromTower ? -2 : (int)attackerRole;
            _lastAttackerPos = attackerPos;
            _lastHitCause = fromTower ? 2 : attackerRole == UnitType.Ranger ? 1 : 0;

            HitFxFlags flags = HitFxFlags.None;
            if (mult >= 1.6f) flags |= HitFxFlags.Counter;
            else if (mult <= 0.6f && !blocked) flags |= HitFxFlags.Weak;
            if (blocked) flags |= HitFxFlags.Blocked;
            if (attackerRole == UnitType.Ranger && !fromTower && attackerPos.y > transform.position.y + 2.2f) flags |= HitFxFlags.HighGround;
            if (fromTower) flags |= HitFxFlags.FromTower;
            if (Health.Value <= 0f) flags |= HitFxFlags.Killing;
            HitFxRpc(dealt, (int)flags, attackerPos, (int)attackerRole, attackerTeam);

            if (Health.Value <= 0f)
                ServerDie(drowned: false);
        }

        private bool IsScreenedByFriendlyVanguard()
        {
            for (int i = 0; i < AllUnits.Count; i++)
            {
                NetworkUnit ally = AllUnits[i];
                if (ally == null || !ally.IsSpawned || ally.OwnerTeamId.Value != OwnerTeamId.Value) continue;
                if (ally.Role != UnitType.Vanguard) continue;
                if ((ally.transform.position - transform.position).sqrMagnitude <= 6.0f * 6.0f)
                    return true;
            }
            return false;
        }

        public void ServerHeal(float amount)
        {
            if (!IsServer || !IsSpawned) return;
            Health.Value = Mathf.Min(MaxHealth.Value, Health.Value + amount);
        }

        public void RefreshOverheadLabel()
        {
            if (OverheadText == null) return;
            int tNum = OwnerTeamId.Value + 1;
            Color teamCol = Color.Lerp(RTSTeamColors.GetColor(OwnerTeamId.Value), Color.white, 0.30f);

            string roleName = IsScout.Value ? "Keşifçi"
                            : Role == UnitType.Vanguard ? "Kalkanlı"
                            : Role == UnitType.Ranger ? "Okçu"
                            : "Akıncı";

            OverheadText.Priority = IsFloodMired.Value ? 6 : 1;
            if (IsFloodMired.Value)
            {
                OverheadText.SetTextAndColor($"[T{tNum}] {roleName}\n<< BOĞULUYOR! >>", new Color(1f, 0.32f, 0.28f));
            }
            else if (Role == UnitType.Vanguard && InShieldwallFormation.Value && !IsScout.Value)
            {
                OverheadText.SetTextAndColor($"[T{tNum}] {roleName} [DUVAR]", teamCol);
            }
            else
            {
                OverheadText.SetTextAndColor($"[T{tNum}] {roleName}", teamCol);
            }
        }

        public void RefreshVisuals()
        {
            if (VanguardVisual != null) VanguardVisual.SetActive(Role == UnitType.Vanguard && !IsScout.Value);
            if (RangerVisual != null) RangerVisual.SetActive(Role == UnitType.Ranger && !IsScout.Value);
            if (RaiderVisual != null) RaiderVisual.SetActive(Role == UnitType.Raider || IsScout.Value);
            if (ScoutBeaconRoot != null) ScoutBeaconRoot.SetActive(IsScout.Value);

            Color teamCol = RTSTeamColors.GetColor(OwnerTeamId.Value);
            if (TeamRenderers != null)
            {
                for (int i = 0; i < TeamRenderers.Length; i++)
                {
                    if (TeamRenderers[i] != null)
                        RTSTeamColors.ApplyColor(TeamRenderers[i], teamCol);
                }
            }
            if (HealthBarFill != null)
                RTSTeamColors.ApplyColor(HealthBarFill.GetComponent<Renderer>(), teamCol);
            if (ScoutRadarRing != null)
                RTSTeamColors.ApplyColor(ScoutRadarRing.GetComponent<Renderer>(), Color.Lerp(teamCol, Color.cyan, 0.55f));
            if (SelectionRing != null)
                SelectionRing.SetActive(_isLocallySelected);

            RefreshOverheadLabel();
            if (_anim != null) _anim.OnVisualsRefreshed();
        }
    }
}
