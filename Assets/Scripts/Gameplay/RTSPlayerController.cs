using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using RTS.Simulation;

namespace RTS.Gameplay
{
    public enum PlacementCommandMode
    {
        None = 0,
        BuildNomadYurt = 1,
        BuildResourceOutpost = 2,
        BuildWarCamp = 3,
        BuildHearth = 4,
        BuildWatchtower = 5,
        RelocateNomadCamp = 6
    }

    /// <summary>
    /// Client-side RTS Selection, Drag-Box, Ctrl+Left-Click Multi-Select, Double-Click Same-Role Select,
    /// Shift+1..9 (and Ctrl+1..9) Quick Control Group Assignments, Placement Ghost Ring, and Infantry Line Orders.
    /// </summary>
    public class RTSPlayerController : MonoBehaviour
    {
        public static RTSPlayerController Instance { get; private set; }

        public readonly List<NetworkUnit> SelectedUnits = new List<NetworkUnit>();
        public NetworkBuilding SelectedBuilding { get; private set; }
        public PlacementCommandMode CurrentMode = PlacementCommandMode.None;
        public bool HasSelectedUnitsOnce { get; private set; }
        public bool HasIssuedMoveOrderOnce { get; private set; }

        /// <summary>True when units are selected and the mouse hovers an enemy unit or building (shows League-style sword icon).</summary>
        public bool IsHoveringEnemyTarget { get; private set; }
        public Vector2 HoveredEnemyScreenPos { get; private set; }
        public float TargetConfirmFlashTimer { get; private set; }
        public Vector3 TargetConfirmWorldPos { get; private set; }

        public void ResetOnboardingFlags()
        {
            HasSelectedUnitsOnce = false;
            HasIssuedMoveOrderOnce = false;
        }

        private const float DragPixelThreshold = 6f;
        private const float DoubleClickWindow = 0.34f;
        private const float DoubleTapGroupWindow = 0.36f;

        private bool _isBoxDragging;
        private Vector2 _dragStartScreen;
        private Vector2 _dragCurrentScreen;
        private bool _focusedInitialBase;

        // Double-click unit tracking
        private float _lastUnitClickTime = -10f;
        private NetworkUnit _lastClickedUnit;

        // 1..9 Control Groups (index 0..8 => keys 1..9)
        private readonly List<NetworkUnit>[] _controlGroups = new List<NetworkUnit>[9];
        private int _lastRecalledGroup = -1;
        private float _lastRecallTime = -10f;

        // 3D Placement Preview Ring
        private GameObject _placementRingGo;
        private Renderer _placementRingRenderer;

        /// <summary>Set by the HUD while the ESC menu is open: no hotkeys, clicks or orders reach the world.</summary>
        public static bool InputBlocked;

        /// <summary>Frame on which ESC was used to cancel placement / clear selection (so the HUD doesn't also open its menu).</summary>
        public static int EscConsumedFrame = -1;

        public bool IsDraggingSelectionBox => _isBoxDragging && Vector2.Distance(_dragStartScreen, _dragCurrentScreen) > DragPixelThreshold;
        public Rect CurrentSelectionScreenRect => GetScreenRect(_dragStartScreen, _dragCurrentScreen);

        private void Awake()
        {
            Instance = this;
            for (int i = 0; i < _controlGroups.Length; i++)
                _controlGroups[i] = new List<NetworkUnit>();

            CreatePlacementPreviewRing();
        }

        private void OnDestroy()
        {
            if (Instance == this)
                Instance = null;
        }

        private void CreatePlacementPreviewRing()
        {
            _placementRingGo = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            _placementRingGo.name = "PlacementPreviewRing";
            _placementRingGo.transform.SetParent(transform, false);
            _placementRingGo.transform.localScale = new Vector3(5.6f, 0.015f, 5.6f);
            Collider col = _placementRingGo.GetComponent<Collider>();
            if (col != null) Destroy(col);

            _placementRingRenderer = _placementRingGo.GetComponent<Renderer>();
            Shader sh = Shader.Find("Universal Render Pipeline/Unlit");
            if (sh == null) sh = Shader.Find("Sprites/Default");
            Material mat = new Material(sh);
            _placementRingRenderer.sharedMaterial = mat;
            _placementRingRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _placementRingGo.SetActive(false);
        }

        private void Update()
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsListening || RTSMatchManager.Instance == null)
            {
                if (_placementRingGo != null && _placementRingGo.activeSelf)
                    _placementRingGo.SetActive(false);
                return;
            }

            int myTeam = RTSMatchManager.Instance.GetLocalPlayerTeamId();
            if (myTeam < 0)
            {
                if (_placementRingGo != null && _placementRingGo.activeSelf)
                    _placementRingGo.SetActive(false);
                return; // Spectator mode
            }

            if (!_focusedInitialBase)
            {
                NetworkBuilding myTH = FindTeamTownHall(myTeam);
                if (myTH != null && RTSCameraController.Instance != null)
                {
                    _focusedInitialBase = true;
                    RTSCameraController.Instance.FocusWorldPoint(myTH.transform.position);
                }
            }

            CleanupDeadSelections();
            if (InputBlocked)
            {
                _isBoxDragging = false;
                if (_placementRingGo != null && _placementRingGo.activeSelf)
                    _placementRingGo.SetActive(false);
                return;
            }
            HandleHotkeys(myTeam);
            HandleMouseControls(myTeam);
            UpdatePlacementPreview(myTeam);
        }

        private void CleanupDeadSelections()
        {
            for (int i = SelectedUnits.Count - 1; i >= 0; i--)
            {
                if (SelectedUnits[i] == null || !SelectedUnits[i].IsSpawned)
                    SelectedUnits.RemoveAt(i);
            }

            for (int g = 0; g < _controlGroups.Length; g++)
            {
                List<NetworkUnit> grp = _controlGroups[g];
                for (int i = grp.Count - 1; i >= 0; i--)
                {
                    if (grp[i] == null || !grp[i].IsSpawned)
                        grp.RemoveAt(i);
                }
            }
        }

        public int GetControlGroupCount(int groupOneBased)
        {
            int idx = groupOneBased - 1;
            if (idx < 0 || idx >= _controlGroups.Length) return 0;
            return _controlGroups[idx].Count;
        }

        public void AssignControlGroup(int groupOneBased, bool append)
        {
            int idx = groupOneBased - 1;
            if (idx < 0 || idx >= _controlGroups.Length) return;

            if (SelectedUnits.Count == 0)
            {
                if (NorthgardHUD.Instance != null)
                    NorthgardHUD.Instance.ShowPlayerToast($"Grup {groupOneBased} için önce asker seçmelisin (Sol Tık / Kutu Seçimi)!", true);
                return;
            }

            List<NetworkUnit> grp = _controlGroups[idx];
            if (!append)
                grp.Clear();

            for (int i = 0; i < SelectedUnits.Count; i++)
            {
                NetworkUnit u = SelectedUnits[i];
                if (u != null && u.IsSpawned && !grp.Contains(u))
                    grp.Add(u);
            }

            if (NorthgardHUD.Instance != null)
            {
                NorthgardHUD.Instance.ShowPlayerToast(
                    $"Grup [{groupOneBased}] Atandı ({grp.Count} Asker) — [{groupOneBased}] ile seç, çift basarak kamerayı odakla!",
                    false);
            }
        }

        public void RecallControlGroup(int groupOneBased, bool forceFocusCamera = false)
        {
            int idx = groupOneBased - 1;
            if (idx < 0 || idx >= _controlGroups.Length) return;

            CurrentMode = PlacementCommandMode.None;
            List<NetworkUnit> grp = _controlGroups[idx];
            if (grp.Count == 0)
            {
                if (NorthgardHUD.Instance != null)
                    NorthgardHUD.Instance.ShowPlayerToast($"Grup [{groupOneBased}] boş — Asker seçip Shift+{groupOneBased} ile hızlı ata.", true);
                return;
            }

            float now = Time.unscaledTime;
            bool isDoubleTap = forceFocusCamera || (_lastRecalledGroup == groupOneBased && (now - _lastRecallTime) <= DoubleTapGroupWindow);
            _lastRecalledGroup = groupOneBased;
            _lastRecallTime = now;

            ClearSelection();
            Vector3 centroid = Vector3.zero;
            for (int i = 0; i < grp.Count; i++)
            {
                NetworkUnit u = grp[i];
                if (u != null && u.IsSpawned)
                {
                    SelectedUnits.Add(u);
                    u.SetSelectedLocal(true);
                    centroid += u.transform.position;
                }
            }

            if (isDoubleTap && SelectedUnits.Count > 0 && RTSCameraController.Instance != null)
            {
                RTSCameraController.Instance.FocusWorldPoint(centroid / SelectedUnits.Count);
            }
        }

        public void TryBeginPlacementMode(int myTeam, PlacementCommandMode mode)
        {
            if (mode == PlacementCommandMode.None || mode == PlacementCommandMode.RelocateNomadCamp)
            {
                CurrentMode = mode;
                return;
            }

            BuildingType bType = mode == PlacementCommandMode.BuildNomadYurt ? BuildingType.NomadYurt
                               : mode == PlacementCommandMode.BuildResourceOutpost ? BuildingType.ResourceOutpost
                               : mode == PlacementCommandMode.BuildWarCamp ? BuildingType.WarCamp
                               : mode == PlacementCommandMode.BuildHearth ? BuildingType.Hearth
                               : BuildingType.Watchtower;

            if (RTSMatchManager.Instance != null &&
                !RTSMatchManager.Instance.CanConstructBuildingDetailed(myTeam, bType, out _, out string failReason))
            {
                if (NorthgardHUD.Instance != null)
                    NorthgardHUD.Instance.ShowPlayerToast(failReason, true);
                return;
            }

            CurrentMode = mode;
        }

        private void HandleHotkeys(int myTeam)
        {
            Keyboard kb = Keyboard.current;
            if (kb == null) return;

            bool shift = kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed;
            bool ctrl = kb.leftCtrlKey.isPressed || kb.rightCtrlKey.isPressed;
            bool alt = kb.leftAltKey.isPressed || kb.rightAltKey.isPressed;

            // 1..9 Quick Control Groups:
            // - Shift+1..9 or Ctrl+1..9 => Assign current selection to Control Group 1..9 (Alt+1..9 appends)
            // - Plain 1..9 => Select Control Group 1..9 (Double-tap 1..9 => Focus camera on group!)
            UnityEngine.InputSystem.Controls.KeyControl[] digitKeys =
            {
                kb.digit1Key, kb.digit2Key, kb.digit3Key, kb.digit4Key, kb.digit5Key,
                kb.digit6Key, kb.digit7Key, kb.digit8Key, kb.digit9Key
            };

            for (int i = 0; i < digitKeys.Length; i++)
            {
                if (digitKeys[i] != null && digitKeys[i].wasPressedThisFrame)
                {
                    int groupNum = i + 1;
                    if (shift || ctrl)
                        AssignControlGroup(groupNum, append: alt);
                    else if (alt)
                        AssignControlGroup(groupNum, append: true);
                    else
                        RecallControlGroup(groupNum);
                    return;
                }
            }

            // Space: Jump camera to Nomadic Town Hall
            if (kb.spaceKey.wasPressedThisFrame)
            {
                NetworkBuilding myTH = FindTeamTownHall(myTeam);
                if (myTH != null && RTSCameraController.Instance != null)
                    RTSCameraController.Instance.FocusWorldPoint(myTH.transform.position);
                // At match start the camp is a packed caravan: Space also starts picking its spot
                if (myTH != null && myTH.AwaitingFirstDeploy.Value)
                    TryBeginPlacementMode(myTeam, PlacementCommandMode.RelocateNomadCamp);
            }

            // Unit Crafting Hotkeys: Z = Kalkanli, X = Okcu, C = Akinci
            // (keys of buttons the guide has not revealed yet do nothing)
            if (kb.zKey.wasPressedThisFrame && !NorthgardHUD.IsActionLocked(0)) RTSMatchManager.Instance.QueueUnitRpc(myTeam, (int)UnitType.Vanguard);
            if (kb.xKey.wasPressedThisFrame && !NorthgardHUD.IsActionLocked(1)) RTSMatchManager.Instance.QueueUnitRpc(myTeam, (int)UnitType.Ranger);
            if (kb.cKey.wasPressedThisFrame && !NorthgardHUD.IsActionLocked(2)) RTSMatchManager.Instance.QueueUnitRpc(myTeam, (int)UnitType.Raider);

            // Building & Nomad Placement Hotkeys (Q / E / T / G / Y — leaves WASD for camera & 1..9 for Control Groups!)
            if (kb.qKey.wasPressedThisFrame && !NorthgardHUD.IsActionLocked(3)) TryBeginPlacementMode(myTeam, PlacementCommandMode.BuildNomadYurt);
            if (kb.eKey.wasPressedThisFrame && !NorthgardHUD.IsActionLocked(4)) TryBeginPlacementMode(myTeam, PlacementCommandMode.BuildResourceOutpost);
            if (kb.tKey.wasPressedThisFrame && !NorthgardHUD.IsActionLocked(5)) TryBeginPlacementMode(myTeam, PlacementCommandMode.BuildWarCamp);
            if (kb.gKey.wasPressedThisFrame && !NorthgardHUD.IsActionLocked(6)) TryBeginPlacementMode(myTeam, PlacementCommandMode.BuildHearth);
            if (kb.yKey.wasPressedThisFrame && !NorthgardHUD.IsActionLocked(7)) TryBeginPlacementMode(myTeam, PlacementCommandMode.BuildWatchtower);
            if (kb.rKey.wasPressedThisFrame && !NorthgardHUD.IsActionLocked(8)) TryBeginPlacementMode(myTeam, PlacementCommandMode.RelocateNomadCamp);
            if (kb.vKey.wasPressedThisFrame && !NorthgardHUD.IsActionLocked(9)) RTSMatchManager.Instance.SalvageLowlandOutpostsRpc(myTeam);

            if (SelectedBuilding != null && !SelectedBuilding.IsSpawned)
                SelectedBuilding = null;

            if (SelectedBuilding != null && (kb.deleteKey.wasPressedThisFrame || kb.backspaceKey.wasPressedThisFrame))
                DemolishSelectedBuilding(myTeam);

            if (kb.escapeKey.wasPressedThisFrame)
            {
                if (CurrentMode != PlacementCommandMode.None)
                {
                    CurrentMode = PlacementCommandMode.None;
                    EscConsumedFrame = Time.frameCount;
                }
                else if (SelectedUnits.Count > 0)
                {
                    ClearSelection();
                    EscConsumedFrame = Time.frameCount;
                }
            }

            // F: Select All Own Combat Units
            if (kb.fKey.wasPressedThisFrame)
            {
                CurrentMode = PlacementCommandMode.None;
                SelectAllOwnUnits(myTeam);
            }
        }

        public void SelectAllOwnUnits(int myTeam)
        {
            ClearSelection();
            for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
            {
                NetworkUnit u = NetworkUnit.AllUnits[i];
                if (u != null && u.IsSpawned && u.OwnerTeamId.Value == myTeam)
                {
                    SelectedUnits.Add(u);
                    u.SetSelectedLocal(true);
                }
            }
        }

        private void HandleMouseControls(int myTeam)
        {
            Mouse mouse = Mouse.current;
            if (mouse == null || Camera.main == null) return;

            Keyboard kb = Keyboard.current;
            bool additiveHeld = kb != null && (kb.leftCtrlKey.isPressed || kb.rightCtrlKey.isPressed ||
                                               kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed);

            Vector2 mPos = mouse.position.ReadValue();
            bool overHUD = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();

            // Active Building / Nomad Relocation Placement Click
            if (CurrentMode != PlacementCommandMode.None)
            {
                _isBoxDragging = false;
                if (mouse.rightButton.wasPressedThisFrame)
                {
                    CurrentMode = PlacementCommandMode.None;
                    return;
                }

                if (mouse.leftButton.wasPressedThisFrame && !overHUD)
                {
                    if (TryRaycastGround(mPos, out Vector3 hitPoint))
                    {
                        ExecutePlacementMode(myTeam, hitPoint);
                        if (!additiveHeld)
                            CurrentMode = PlacementCommandMode.None;
                    }
                }
                return;
            }

            // Left Mouse Selection / Drag Box / Ctrl+Click / Double-Click
            if (mouse.leftButton.wasPressedThisFrame && !overHUD)
            {
                _isBoxDragging = true;
                _dragStartScreen = mPos;
                _dragCurrentScreen = mPos;
            }

            if (_isBoxDragging)
            {
                _dragCurrentScreen = mPos;
                if (mouse.leftButton.wasReleasedThisFrame)
                {
                    _isBoxDragging = false;
                    if (Vector2.Distance(_dragStartScreen, _dragCurrentScreen) > DragPixelThreshold)
                    {
                        SelectUnitsInBox(myTeam, GetScreenRect(_dragStartScreen, _dragCurrentScreen), additiveHeld);
                    }
                    else
                    {
                        HandleSingleOrDoubleClickUnit(myTeam, mPos, additiveHeld);
                    }
                    if (SelectedUnits.Count > 0)
                    {
                        HasSelectedUnitsOnce = true;
                        RTSAudioManager.Instance?.PlayUnitSelect();
                    }
                }
            }

            if (TargetConfirmFlashTimer > 0f)
                TargetConfirmFlashTimer = Mathf.Max(0f, TargetConfirmFlashTimer - Time.unscaledDeltaTime);

            // Detect hovered enemy target for League-style sword reticle when units are selected
            IsHoveringEnemyTarget = false;
            NetworkUnit hoveredEnemyUnit = null;
            NetworkBuilding hoveredEnemyBld = null;
            if (!overHUD && CurrentMode == PlacementCommandMode.None && SelectedUnits.Count > 0)
            {
                if (FindEnemyTargetUnderCursor(myTeam, mPos, out hoveredEnemyUnit, out hoveredEnemyBld))
                {
                    IsHoveringEnemyTarget = true;
                    Vector3 wp = hoveredEnemyUnit != null
                        ? hoveredEnemyUnit.transform.position + Vector3.up * 1.4f
                        : hoveredEnemyBld.transform.position + Vector3.up * 2.5f;
                    HoveredEnemyScreenPos = Camera.main != null ? (Vector2)Camera.main.WorldToScreenPoint(wp) : mPos;
                }
            }

            // Right Mouse: Focus-Fire Enemy Target OR Issue Infantry Line Formation Move!
            if (mouse.rightButton.wasPressedThisFrame && !overHUD)
            {
                if (SelectedUnits.Count > 0 && (hoveredEnemyUnit != null || hoveredEnemyBld != null))
                {
                    ulong[] ids = new ulong[SelectedUnits.Count];
                    for (int i = 0; i < SelectedUnits.Count; i++)
                        ids[i] = SelectedUnits[i].NetworkObjectId;

                    bool isBld = hoveredEnemyBld != null;
                    ulong targetId = isBld ? hoveredEnemyBld.NetworkObjectId : hoveredEnemyUnit.NetworkObjectId;
                    Vector3 targetPos = isBld ? hoveredEnemyBld.transform.position : hoveredEnemyUnit.transform.position;

                    RTSMatchManager.Instance.OrderFocusTargetRpc(myTeam, ids, targetId, isBld);
                    HasIssuedMoveOrderOnce = true;
                    RTSAudioManager.Instance?.PlayAttackOrder();

                    TargetConfirmWorldPos = targetPos + Vector3.up * (isBld ? 2.6f : 1.5f);
                    TargetConfirmFlashTimer = 0.65f;
                    if (BattleVFX.Instance != null)
                        BattleVFX.Instance.SpawnRing(targetPos, isBld ? 6.5f : 3.8f, 0.55f, new Color(1f, 0.22f, 0.18f, 0.95f));
                }
                else if (TryRaycastGround(mPos, out Vector3 worldTarget))
                {
                    if (SelectedUnits.Count > 0)
                    {
                        ulong[] ids = new ulong[SelectedUnits.Count];
                        for (int i = 0; i < SelectedUnits.Count; i++)
                            ids[i] = SelectedUnits[i].NetworkObjectId;

                        RTSMatchManager.Instance.OrderFormationMoveRpc(myTeam, ids, worldTarget);
                        HasIssuedMoveOrderOnce = true;
                        RTSAudioManager.Instance?.PlayMoveOrder();

                        if (BattleVFX.Instance != null)
                        {
                            Color tc = RTSTeamColors.GetColor(myTeam);
                            BattleVFX.Instance.SpawnRing(worldTarget, 4.2f, 0.45f, new Color(tc.r, tc.g, tc.b, 0.85f));
                        }
                    }
                }
            }
        }

        private void UpdatePlacementPreview(int myTeam)
        {
            if (_placementRingGo == null) return;
            if (CurrentMode == PlacementCommandMode.None || Mouse.current == null || Camera.main == null)
            {
                if (_placementRingGo.activeSelf)
                    _placementRingGo.SetActive(false);
                return;
            }

            Vector2 mPos = Mouse.current.position.ReadValue();
            if (!TryRaycastGround(mPos, out Vector3 pt))
            {
                if (_placementRingGo.activeSelf)
                    _placementRingGo.SetActive(false);
                return;
            }

            bool valid = true;
            float ringDiameter = 5.4f;

            if (CurrentMode == PlacementCommandMode.BuildResourceOutpost)
            {
                ringDiameter = 10.5f;
                NetworkResourceNode bestNode = FindNearestOwnedFreeNode(myTeam, pt, 25f);
                if (bestNode != null)
                {
                    pt = bestNode.transform.position;
                    valid = true;
                }
                else
                {
                    valid = false;
                }
            }
            else
            {
                if (CurrentMode == PlacementCommandMode.RelocateNomadCamp) ringDiameter = 8.6f;
                else if (CurrentMode == PlacementCommandMode.BuildWarCamp) ringDiameter = 6.2f;
                else if (CurrentMode == PlacementCommandMode.BuildWatchtower) ringDiameter = 7.0f;

                if (IslandTerrainRuntime.Instance != null)
                {
                    pt.y = IslandTerrainRuntime.Instance.SampleWalkableSurfaceY(pt);
                    if (IslandTerrainRuntime.Instance.IsPositionSubmerged(pt))
                        valid = false;
                    else if (!NavMesh.SamplePosition(pt, out _, 4.5f, 1 << 0))
                        valid = false;
                }

                if (valid && CurrentMode == PlacementCommandMode.BuildWatchtower && RTSMatchManager.Instance != null)
                {
                    if (!RTSMatchManager.Instance.ValidateWatchtowerPlacement(myTeam, pt, out _))
                        valid = false;
                }
            }

            if (!_placementRingGo.activeSelf)
                _placementRingGo.SetActive(true);

            _placementRingGo.transform.position = pt + Vector3.up * 0.39f;
            _placementRingGo.transform.localScale = new Vector3(ringDiameter, 0.015f, ringDiameter);

            Color ringCol = valid ? new Color(0.22f, 0.95f, 0.46f, 0.85f) : new Color(1.0f, 0.28f, 0.24f, 0.85f);
            RTSTeamColors.ApplyColor(_placementRingRenderer, ringCol);
        }

        private static NetworkResourceNode FindNearestOwnedFreeNode(int teamId, Vector3 targetPos, float maxDist)
        {
            NetworkResourceNode best = null;
            float bestSq = maxDist * maxDist;
            for (int i = 0; i < NetworkResourceNode.AllNodes.Count; i++)
            {
                NetworkResourceNode n = NetworkResourceNode.AllNodes[i];
                if (n == null || !n.IsSpawned || n.OwnerPlayerId.Value != teamId || n.HasOutpost.Value || n.IsSubmerged())
                    continue;
                float dSq = (n.transform.position - targetPos).sqrMagnitude;
                if (dSq < bestSq)
                {
                    bestSq = dSq;
                    best = n;
                }
            }
            return best;
        }

        private void ExecutePlacementMode(int myTeam, Vector3 worldPoint)
        {
            switch (CurrentMode)
            {
                case PlacementCommandMode.BuildNomadYurt:
                    RTSMatchManager.Instance.ConstructBuildingRpc(myTeam, (int)BuildingType.NomadYurt, worldPoint);
                    break;
                case PlacementCommandMode.BuildResourceOutpost:
                    RTSMatchManager.Instance.ConstructBuildingRpc(myTeam, (int)BuildingType.ResourceOutpost, worldPoint);
                    break;
                case PlacementCommandMode.BuildWarCamp:
                    RTSMatchManager.Instance.ConstructBuildingRpc(myTeam, (int)BuildingType.WarCamp, worldPoint);
                    break;
                case PlacementCommandMode.BuildHearth:
                    RTSMatchManager.Instance.ConstructBuildingRpc(myTeam, (int)BuildingType.Hearth, worldPoint);
                    break;
                case PlacementCommandMode.BuildWatchtower:
                    RTSMatchManager.Instance.ConstructBuildingRpc(myTeam, (int)BuildingType.Watchtower, worldPoint);
                    break;
                case PlacementCommandMode.RelocateNomadCamp:
                    RTSMatchManager.Instance.RelocateNomadCampRpc(myTeam, worldPoint);
                    break;
            }
        }

        private void HandleSingleOrDoubleClickUnit(int myTeam, Vector2 screenPos, bool additiveHeld)
        {
            NetworkUnit hitUnit = FindFriendlyUnitUnderCursor(myTeam, screenPos);
            float now = Time.unscaledTime;

            if (hitUnit != null)
            {
                // Double-click on a unit: select ALL visible on-screen friendly units of the same role!
                if (_lastClickedUnit == hitUnit && (now - _lastUnitClickTime) <= DoubleClickWindow)
                {
                    _lastClickedUnit = null;
                    _lastUnitClickTime = -10f;
                    SelectAllOnScreenUnitsOfType(myTeam, hitUnit.Role, hitUnit.IsScout.Value, additiveHeld);
                    return;
                }

                _lastClickedUnit = hitUnit;
                _lastUnitClickTime = now;

                if (additiveHeld)
                {
                    // Ctrl + Left Click (or Shift + Left Click): toggle individual unit in selection!
                    if (SelectedUnits.Contains(hitUnit))
                    {
                        SelectedUnits.Remove(hitUnit);
                        hitUnit.SetSelectedLocal(false);
                    }
                    else
                    {
                        SelectedUnits.Add(hitUnit);
                        hitUnit.SetSelectedLocal(true);
                    }
                }
                else
                {
                    ClearSelection();
                    SelectedUnits.Add(hitUnit);
                    hitUnit.SetSelectedLocal(true);
                }
            }
            else
            {
                _lastClickedUnit = null;
                if (!additiveHeld)
                {
                    ClearSelection();
                    SelectedBuilding = FindFriendlyDemolishableUnderCursor(myTeam, screenPos);
                    if (SelectedBuilding != null)
                        RTSAudioManager.Instance?.PlayUIClick();
                }
            }
        }

        public void DemolishSelectedBuilding(int myTeam)
        {
            if (SelectedBuilding == null || !SelectedBuilding.IsSpawned || RTSMatchManager.Instance == null) return;
            RTSMatchManager.Instance.DemolishBuildingRpc(myTeam, SelectedBuilding.NetworkObjectId);
            SelectedBuilding = null;
        }

        private static bool FindEnemyTargetUnderCursor(int myTeam, Vector2 screenPos, out NetworkUnit bestUnit, out NetworkBuilding bestBld)
        {
            bestUnit = null;
            bestBld = null;
            Camera cam = Camera.main;
            if (cam == null) return false;

            float bestUnitSq = 38f * 38f;
            for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
            {
                NetworkUnit u = NetworkUnit.AllUnits[i];
                if (u == null || !u.IsSpawned || !TeamRelations.AreEnemies(myTeam, u.OwnerTeamId.Value)) continue;
                if (FogOfWar.IsHidden(u)) continue; // never reveal units hidden by the fog
                Vector3 sp = cam.WorldToScreenPoint(u.transform.position + Vector3.up * 1.1f);
                if (sp.z < 0f) continue;
                float dSq = (new Vector2(sp.x, sp.y) - screenPos).sqrMagnitude;
                if (dSq < bestUnitSq)
                {
                    bestUnitSq = dSq;
                    bestUnit = u;
                }
            }
            if (bestUnit != null) return true;

            float bestBldSq = 56f * 56f;
            for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
            {
                NetworkBuilding b = NetworkBuilding.AllBuildings[i];
                if (b == null || !b.IsSpawned || !TeamRelations.AreEnemies(myTeam, b.OwnerTeamId.Value)) continue;
                if (FogOfWar.IsHidden(b)) continue;
                Vector3 sp = cam.WorldToScreenPoint(b.transform.position + Vector3.up * 2.2f);
                if (sp.z < 0f) continue;
                float dSq = (new Vector2(sp.x, sp.y) - screenPos).sqrMagnitude;
                if (dSq < bestBldSq)
                {
                    bestBldSq = dSq;
                    bestBld = b;
                }
            }
            return bestBld != null;
        }

        private static NetworkBuilding FindFriendlyDemolishableUnderCursor(int myTeam, Vector2 screenPos)
        {
            Camera cam = Camera.main;
            if (cam == null) return null;
            NetworkBuilding best = null;
            float bestDistSq = 46f * 46f;
            for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
            {
                var b = NetworkBuilding.AllBuildings[i];
                if (b == null || !b.IsSpawned || b.OwnerTeamId.Value != myTeam) continue;
                if (b.BType != BuildingType.Watchtower && b.BType != BuildingType.Hearth) continue;
                Vector3 sp = cam.WorldToScreenPoint(b.transform.position + Vector3.up * 2.0f);
                if (sp.z < 0f) continue;
                float dSq = (new Vector2(sp.x, sp.y) - screenPos).sqrMagnitude;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    best = b;
                }
            }
            return best;
        }

        private void SelectAllOnScreenUnitsOfType(int myTeam, UnitType role, bool isScout, bool additive)
        {
            if (!additive)
                ClearSelection();

            Camera cam = Camera.main;
            if (cam == null) return;

            for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
            {
                NetworkUnit u = NetworkUnit.AllUnits[i];
                if (u == null || !u.IsSpawned || u.OwnerTeamId.Value != myTeam) continue;
                if (u.IsScout.Value != isScout || (!isScout && u.Role != role)) continue;

                Vector3 sp = cam.WorldToScreenPoint(u.transform.position + Vector3.up * 1.0f);
                if (sp.z <= 0f) continue;
                if (sp.x >= 0f && sp.x <= Screen.width && sp.y >= 0f && sp.y <= Screen.height)
                {
                    if (!SelectedUnits.Contains(u))
                    {
                        SelectedUnits.Add(u);
                        u.SetSelectedLocal(true);
                    }
                }
            }
        }

        private NetworkUnit FindFriendlyUnitUnderCursor(int myTeam, Vector2 screenPos)
        {
            Camera cam = Camera.main;
            Ray ray = cam.ScreenPointToRay(screenPos);

            // 1. Direct raycast against unit colliders (up to 950m so high camera zoom never misses!)
            RaycastHit[] hits = Physics.RaycastAll(ray, 950f);
            NetworkUnit bestRayUnit = null;
            float bestRayDist = float.MaxValue;
            for (int i = 0; i < hits.Length; i++)
            {
                if (hits[i].collider == null) continue;
                NetworkUnit u = hits[i].collider.GetComponentInParent<NetworkUnit>();
                if (u != null && u.IsSpawned && u.OwnerTeamId.Value == myTeam && hits[i].distance < bestRayDist)
                {
                    bestRayDist = hits[i].distance;
                    bestRayUnit = u;
                }
            }
            if (bestRayUnit != null)
                return bestRayUnit;

            // 2. Generous screen-space pick radius (30px scaled) so clicking slightly next to a moving unit always works!
            float maxPickPixels = 30f * Mathf.Max(1f, Screen.width / 1920f);
            float bestScreenSq = maxPickPixels * maxPickPixels;
            NetworkUnit bestScreenUnit = null;

            for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
            {
                NetworkUnit u = NetworkUnit.AllUnits[i];
                if (u == null || !u.IsSpawned || u.OwnerTeamId.Value != myTeam) continue;

                Vector3 chestScreen = cam.WorldToScreenPoint(u.transform.position + Vector3.up * 1.1f);
                if (chestScreen.z <= 0f) continue;
                float dSq = (new Vector2(chestScreen.x, chestScreen.y) - screenPos).sqrMagnitude;

                Vector3 feetScreen = cam.WorldToScreenPoint(u.transform.position);
                float dFeetSq = (new Vector2(feetScreen.x, feetScreen.y) - screenPos).sqrMagnitude;
                float minSq = Mathf.Min(dSq, dFeetSq);

                if (minSq < bestScreenSq)
                {
                    bestScreenSq = minSq;
                    bestScreenUnit = u;
                }
            }

            return bestScreenUnit;
        }

        private void SelectUnitsInBox(int myTeam, Rect guiRect, bool additive)
        {
            if (!additive)
                ClearSelection();

            // Pad selection box by 12px so units whose bodies touch the edge of the box are cleanly selected!
            Rect padded = Rect.MinMaxRect(guiRect.xMin - 12f, guiRect.yMin - 12f, guiRect.xMax + 12f, guiRect.yMax + 12f);

            Camera cam = Camera.main;
            for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
            {
                NetworkUnit u = NetworkUnit.AllUnits[i];
                if (u == null || !u.IsSpawned || u.OwnerTeamId.Value != myTeam) continue;

                Vector3 spFeet = cam.WorldToScreenPoint(u.transform.position);
                Vector3 spChest = cam.WorldToScreenPoint(u.transform.position + Vector3.up * 1.15f);
                if (spFeet.z <= 0f && spChest.z <= 0f) continue;

                Vector2 guiFeet = new Vector2(spFeet.x, Screen.height - spFeet.y);
                Vector2 guiChest = new Vector2(spChest.x, Screen.height - spChest.y);

                if (padded.Contains(guiFeet) || padded.Contains(guiChest))
                {
                    if (!SelectedUnits.Contains(u))
                    {
                        SelectedUnits.Add(u);
                        u.SetSelectedLocal(true);
                    }
                }
            }
        }

        public void ClearSelection()
        {
            for (int i = 0; i < SelectedUnits.Count; i++)
            {
                if (SelectedUnits[i] != null)
                    SelectedUnits[i].SetSelectedLocal(false);
            }
            SelectedUnits.Clear();
        }

        private bool TryRaycastGround(Vector2 screenPos, out Vector3 point)
        {
            Ray ray = Camera.main.ScreenPointToRay(screenPos);
            RaycastHit[] hits = Physics.RaycastAll(ray, 950f);
            float bestDist = float.MaxValue;
            point = Vector3.zero;
            bool found = false;

            for (int i = 0; i < hits.Length; i++)
            {
                Collider col = hits[i].collider;
                if (col == null || !col.enabled || col.isTrigger) continue;
                if (col.GetComponentInParent<NetworkUnit>() != null) continue;
                if (hits[i].distance < bestDist)
                {
                    bestDist = hits[i].distance;
                    point = hits[i].point;
                    found = true;
                }
            }
            return found;
        }

        public static NetworkBuilding FindTeamTownHall(int teamId)
        {
            for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
            {
                var b = NetworkBuilding.AllBuildings[i];
                if (b != null && b.IsSpawned && b.OwnerTeamId.Value == teamId && b.BType == BuildingType.TownHall)
                    return b;
            }
            return null;
        }

        private static Rect GetScreenRect(Vector2 p1, Vector2 p2)
        {
            Vector2 g1 = new Vector2(p1.x, Screen.height - p1.y);
            Vector2 g2 = new Vector2(p2.x, Screen.height - p2.y);
            Vector2 min = Vector2.Min(g1, g2);
            Vector2 max = Vector2.Max(g1, g2);
            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }
    }
}
