using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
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
    /// Client-side RTS Selection, Drag-Box, Infantry Line Right-Click Orders, Hotkeys, and Building Placement.
    /// Sends all actions via NGO ServerRpcs on RTSMatchManager so Host & Remote Clients share identical logic.
    /// </summary>
    public class RTSPlayerController : MonoBehaviour
    {
        public static RTSPlayerController Instance { get; private set; }

        public readonly List<NetworkUnit> SelectedUnits = new List<NetworkUnit>();
        public PlacementCommandMode CurrentMode = PlacementCommandMode.None;

        private bool _isBoxDragging;
        private Vector2 _dragStartScreen;
        private Vector2 _dragCurrentScreen;
        private bool _focusedInitialBase;

        public bool IsDraggingSelectionBox => _isBoxDragging && Vector2.Distance(_dragStartScreen, _dragCurrentScreen) > 10f;
        public Rect CurrentSelectionScreenRect => GetScreenRect(_dragStartScreen, _dragCurrentScreen);

        private void Awake()
        {
            Instance = this;
        }

        private void Update()
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsListening || RTSMatchManager.Instance == null)
                return;

            int myTeam = RTSMatchManager.Instance.GetLocalPlayerTeamId();
            if (myTeam < 0)
                return; // Spectator mode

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
            HandleHotkeys(myTeam);
            HandleMouseControls(myTeam);
        }

        private void CleanupDeadSelections()
        {
            for (int i = SelectedUnits.Count - 1; i >= 0; i--)
            {
                if (SelectedUnits[i] == null || !SelectedUnits[i].IsSpawned)
                    SelectedUnits.RemoveAt(i);
            }
        }

        private void HandleHotkeys(int myTeam)
        {
            Keyboard kb = Keyboard.current;
            if (kb == null) return;

            // Space: Jump camera to Nomadic Town Hall
            if (kb.spaceKey.wasPressedThisFrame)
            {
                NetworkBuilding myTH = FindTeamTownHall(myTeam);
                if (myTH != null && RTSCameraController.Instance != null)
                    RTSCameraController.Instance.FocusWorldPoint(myTH.transform.position);
            }

            // Unit Crafting Hotkeys: Q = Vanguard, W (with Shift) or Z/X/C — let's use Z/X/C so WASD stays pure camera!
            if (kb.zKey.wasPressedThisFrame) RTSMatchManager.Instance.QueueUnitRpc(myTeam, (int)UnitType.Vanguard);
            if (kb.xKey.wasPressedThisFrame) RTSMatchManager.Instance.QueueUnitRpc(myTeam, (int)UnitType.Ranger);
            if (kb.cKey.wasPressedThisFrame) RTSMatchManager.Instance.QueueUnitRpc(myTeam, (int)UnitType.Raider);

            // Building / Nomad Placement Hotkeys (1..5, R = Relocate Nomad Camp, V = Salvage Lowland Outposts, Esc = Cancel)
            if (kb.digit1Key.wasPressedThisFrame) CurrentMode = PlacementCommandMode.BuildNomadYurt;
            if (kb.digit2Key.wasPressedThisFrame) CurrentMode = PlacementCommandMode.BuildResourceOutpost;
            if (kb.digit3Key.wasPressedThisFrame) CurrentMode = PlacementCommandMode.BuildWarCamp;
            if (kb.digit4Key.wasPressedThisFrame) CurrentMode = PlacementCommandMode.BuildHearth;
            if (kb.digit5Key.wasPressedThisFrame) CurrentMode = PlacementCommandMode.BuildWatchtower;
            if (kb.rKey.wasPressedThisFrame) CurrentMode = PlacementCommandMode.RelocateNomadCamp;
            if (kb.vKey.wasPressedThisFrame) RTSMatchManager.Instance.SalvageLowlandOutpostsRpc(myTeam);
            if (kb.escapeKey.wasPressedThisFrame) CurrentMode = PlacementCommandMode.None;

            // F: Select All Own Combat Units
            if (kb.fKey.wasPressedThisFrame)
            {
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

            Vector2 mPos = mouse.position.ReadValue();
            bool overHUD = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();

            // Active Building / Nomad Relocation Placement Click
            if (CurrentMode != PlacementCommandMode.None)
            {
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
                        CurrentMode = PlacementCommandMode.None;
                    }
                }
                return;
            }

            // Left Mouse Selection / Drag Box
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
                    if (Vector2.Distance(_dragStartScreen, _dragCurrentScreen) > 10f)
                    {
                        SelectUnitsInBox(myTeam, GetScreenRect(_dragStartScreen, _dragCurrentScreen));
                    }
                    else
                    {
                        SelectSingleUnitUnderCursor(myTeam, mPos);
                    }
                }
            }

            // Right Mouse: Issue Infantry Line Formation Move / Attack Order!
            if (mouse.rightButton.wasPressedThisFrame && !overHUD)
            {
                if (TryRaycastGround(mPos, out Vector3 worldTarget))
                {
                    if (SelectedUnits.Count > 0)
                    {
                        ulong[] ids = new ulong[SelectedUnits.Count];
                        for (int i = 0; i < SelectedUnits.Count; i++)
                            ids[i] = SelectedUnits[i].NetworkObjectId;

                        RTSMatchManager.Instance.OrderFormationMoveRpc(myTeam, ids, worldTarget);
                    }
                    else if (RTSMatchManager.Instance.CurrentPhase == ClimatePhase.ScoutSetup)
                    {
                        // Convenience: during 00 Scout Setup, right-clicking with no units selected moves your free Nomad Camp!
                        RTSMatchManager.Instance.RelocateNomadCampRpc(myTeam, worldTarget);
                    }
                }
            }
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
                    RTSMatchManager.Instance.RelocateNomadCampRpc(myTeam, worldTargetOrPoint(worldPoint));
                    break;
            }
        }

        private static Vector3 worldTargetOrPoint(Vector3 p) => p;

        private void SelectSingleUnitUnderCursor(int myTeam, Vector2 screenPos)
        {
            ClearSelection();
            Ray ray = Camera.main.ScreenPointToRay(screenPos);
            if (Physics.Raycast(ray, out RaycastHit hit, 250f))
            {
                NetworkUnit u = hit.collider.GetComponentInParent<NetworkUnit>();
                if (u != null && u.IsSpawned && u.OwnerTeamId.Value == myTeam)
                {
                    SelectedUnits.Add(u);
                    u.SetSelectedLocal(true);
                }
            }
        }

        private void SelectUnitsInBox(int myTeam, Rect guiRect)
        {
            ClearSelection();
            Camera cam = Camera.main;
            for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
            {
                NetworkUnit u = NetworkUnit.AllUnits[i];
                if (u == null || !u.IsSpawned || u.OwnerTeamId.Value != myTeam) continue;

                Vector3 sp = cam.WorldToScreenPoint(u.transform.position);
                if (sp.z < 0f) continue;
                Vector2 guiPt = new Vector2(sp.x, Screen.height - sp.y);
                if (guiRect.Contains(guiPt))
                {
                    SelectedUnits.Add(u);
                    u.SetSelectedLocal(true);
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
            RaycastHit[] hits = Physics.RaycastAll(ray, 300f);
            float bestDist = float.MaxValue;
            point = Vector3.zero;
            bool found = false;

            for (int i = 0; i < hits.Length; i++)
            {
                Collider col = hits[i].collider;
                if (col == null || col.isTrigger) continue;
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
