using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using RTS.Simulation;

namespace RTS.Gameplay
{
    public class NetworkResourceNode : NetworkBehaviour
    {
        public static readonly List<NetworkResourceNode> AllNodes = new List<NetworkResourceNode>();

        public NetworkVariable<int> ZoneId = new NetworkVariable<int>(0);
        public NetworkVariable<int> NodeResourceType = new NetworkVariable<int>((int)ResourceType.Food);
        public NetworkVariable<float> YieldMultiplier = new NetworkVariable<float>(1.0f);
        public NetworkVariable<bool> IsSpecialContestNode = new NetworkVariable<bool>(false);
        public NetworkVariable<bool> IsShoreBoomNode = new NetworkVariable<bool>(false);
        public NetworkVariable<int> OwnerPlayerId = new NetworkVariable<int>(-1);
        public NetworkVariable<int> CapturingPlayerId = new NetworkVariable<int>(-1);
        public NetworkVariable<float> CaptureProgress = new NetworkVariable<float>(0f);
        public NetworkVariable<bool> HasOutpost = new NetworkVariable<bool>(false);

        [Header("Visual Parts")]
        public GameObject FoodVisualRoot;
        public GameObject TimberVisualRoot;
        public GameObject GoldCoalVisualRoot;
        public GameObject ShipwreckBonusRoot;
        public Renderer RingRenderer;
        public GameObject OutpostVisualRoot;
        public WorldBillboardLabel OverheadText;

        public float CaptureRadius = 12.5f;
        private bool _lastOutpostVisible;

        public ResourceType Type => (ResourceType)NodeResourceType.Value;

        public bool IsContestedByEnemyOf(int teamId, float checkRadius = 22f)
        {
            float rSq = checkRadius * checkRadius;
            for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
            {
                NetworkUnit u = NetworkUnit.AllUnits[i];
                if (u == null || !u.IsSpawned || u.IsFloodMired.Value) continue;
                if (!TeamRelations.AreEnemies(teamId, u.OwnerTeamId.Value)) continue;
                if ((u.transform.position - transform.position).sqrMagnitude <= rSq)
                    return true;
            }
            for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
            {
                NetworkBuilding b = NetworkBuilding.AllBuildings[i];
                if (b == null || !b.IsSpawned || !TeamRelations.AreEnemies(teamId, b.OwnerTeamId.Value)) continue;
                if (b.BType == BuildingType.TownHall && b.CurrentTHState == TownHallState.Deployed &&
                    (b.transform.position - transform.position).sqrMagnitude <= 24f * 24f)
                    return true;
            }
            return false;
        }

        public override void OnNetworkSpawn()
        {
            if (CaptureRadius < 12.5f)
                CaptureRadius = 12.5f;

            if (!AllNodes.Contains(this))
                AllNodes.Add(this);

            if (OverheadText == null)
            {
                OverheadText = GetComponentInChildren<WorldBillboardLabel>();
                if (OverheadText == null)
                    OverheadText = WorldBillboardLabel.Attach(transform, new Vector3(0f, 3.6f, 0f), "", Color.white, 0.16f);
            }

            NodeResourceType.OnValueChanged += (_, __) => RefreshVisuals();
            OwnerPlayerId.OnValueChanged += (_, __) => RefreshVisuals();
            HasOutpost.OnValueChanged += OnOutpostChanged;
            IsSpecialContestNode.OnValueChanged += (_, __) => RefreshVisuals();
            IsShoreBoomNode.OnValueChanged += (_, __) => RefreshVisuals();
            YieldMultiplier.OnValueChanged += (_, __) => RefreshVisuals();

            if (RingRenderer != null)
            {
                // Lowest ground indicator layer [0.025..0.055] so unit indicators above never z-fight with it.
                Transform rt = RingRenderer.transform;
                rt.localPosition = new Vector3(rt.localPosition.x, 0.04f, rt.localPosition.z);
                rt.localScale = new Vector3(rt.localScale.x, 0.015f, rt.localScale.z);
            }

            _lastOutpostVisible = HasOutpost.Value;
            RefreshVisuals();
            TweenJuice.PlayPopIn(gameObject, 0.45f);
        }

        public override void OnNetworkDespawn()
        {
            AllNodes.Remove(this);
        }

        public override void OnDestroy()
        {
            base.OnDestroy();
            AllNodes.Remove(this);
        }

        private void OnOutpostChanged(bool prev, bool next)
        {
            if (OutpostVisualRoot != null)
            {
                if (next && !_lastOutpostVisible)
                {
                    _lastOutpostVisible = true;
                    KayKitArtLibrary kk = KayKitArtLibrary.Instance;
                    if (kk != null) KayKitWorldSkins.ApplyOutpost(this, kk);
                    ColorOutpostRenderers();
                    TweenJuice.PlayPopIn(OutpostVisualRoot, 0.38f);
                }
                else if (!next && _lastOutpostVisible)
                {
                    _lastOutpostVisible = false;
                    TweenJuice.PlayShrinkOut(OutpostVisualRoot, 0.32f, true);
                }
            }
            RefreshOverheadLabel();
        }

        public bool IsSubmerged()
        {
            return IslandTerrainRuntime.Instance != null &&
                   IslandTerrainRuntime.Instance.IsPositionSubmerged(transform.position);
        }

        public void ServerTickCapture(float dt)
        {
            if (!IsServer) return;

            if (IsSubmerged())
            {
                if (HasOutpost.Value || OwnerPlayerId.Value != -1)
                {
                    HasOutpost.Value = false;
                    OwnerPlayerId.Value = -1;
                    CaptureProgress.Value = 0f;
                }
                return;
            }

            float[] teamCapturePower = new float[4];
            int teamsPresent = 0;
            int soleTeam = -1;

            for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
            {
                NetworkUnit u = NetworkUnit.AllUnits[i];
                if (u == null || !u.IsSpawned || u.IsFloodMired.Value) continue;
                int pid = u.OwnerTeamId.Value;
                if (pid < 0 || pid >= 4) continue;

                float distSq = (u.transform.position - transform.position).sqrMagnitude;
                if (distSq <= CaptureRadius * CaptureRadius)
                {
                    float unitRate = u.Role == UnitType.Vanguard ? 18f : (u.IsScout.Value ? 14f : 11f);
                    teamCapturePower[pid] += unitRate;
                }
            }

            for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
            {
                NetworkBuilding b = NetworkBuilding.AllBuildings[i];
                if (b == null || !b.IsSpawned || b.BType != BuildingType.TownHall) continue;
                if (b.CurrentTHState != TownHallState.Deployed) continue;
                int pid = b.OwnerTeamId.Value;
                if (pid < 0 || pid >= 4) continue;

                if ((b.transform.position - transform.position).sqrMagnitude <= 22f * 22f)
                    teamCapturePower[pid] += 20f;
            }

            // Alliance-aware: allies standing together don't contest each other.
            // The strongest team of the only alliance present captures; an ally's zone is never "stolen".
            int sideMask = 0;
            float bestPower = 0f;
            float sidePower = 0f;
            for (int p = 0; p < 4; p++)
            {
                if (teamCapturePower[p] > 0.01f)
                {
                    teamsPresent++;
                    sideMask |= 1 << TeamRelations.Side(p);
                    sidePower += teamCapturePower[p];
                    if (teamCapturePower[p] > bestPower) { bestPower = teamCapturePower[p]; soleTeam = p; }
                }
            }
            bool oneSide = sideMask != 0 && (sideMask & (sideMask - 1)) == 0;
            if (!oneSide || soleTeam < 0 || TeamRelations.AreAllies(soleTeam, OwnerPlayerId.Value))
                return;
            teamCapturePower[soleTeam] = sidePower; // allies help each other capture

            if (CapturingPlayerId.Value != soleTeam)
            {
                CapturingPlayerId.Value = soleTeam;
                CaptureProgress.Value = 0f;
            }

            CaptureProgress.Value += teamCapturePower[soleTeam] * dt;
            if (CaptureProgress.Value >= 100f)
            {
                int prevOwner = OwnerPlayerId.Value;
                if (prevOwner != -1 && prevOwner != soleTeam)
                    HasOutpost.Value = false;

                OwnerPlayerId.Value = soleTeam;
                CaptureProgress.Value = 0f;
                CapturingPlayerId.Value = -1;
                if (RTSMatchManager.Instance != null)
                    RTSMatchManager.Instance.ServerAnnounce(MatchEventKind.NodeCaptured, soleTeam,
                        (int)Type | ((prevOwner + 1) << 4), transform.position);
            }
        }

        private void ColorOutpostRenderers()
        {
            if (OutpostVisualRoot == null) return;
            Renderer[] outpostRenderers = OutpostVisualRoot.GetComponentsInChildren<Renderer>(true);
            Color teamCol = RTSTeamColors.GetColor(OwnerPlayerId.Value);
            for (int i = 0; i < outpostRenderers.Length; i++)
            {
                if (KayKitSkin.IsSkin(outpostRenderers[i])) continue; // KayKit outposts are already team-coloured models
                RTSTeamColors.ApplyColor(outpostRenderers[i], teamCol);
            }
        }

        private void RefreshOverheadLabel()
        {
            if (OverheadText == null) return;
            OverheadText.Priority = (IsSpecialContestNode.Value || IsShoreBoomNode.Value) ? 4 : (HasOutpost.Value ? 3 : 2);
            OverheadText.MaxVisibleDistance = (IsSpecialContestNode.Value || IsShoreBoomNode.Value) ? 260f : 170f;

            string resName = Type == ResourceType.Food ? "ERZAK" : Type == ResourceType.Timber ? "ODUN" : "ALTIN";
            string baseDesc;
            if (IsShoreBoomNode.Value)
            {
                baseDesc = Type == ResourceType.GoldCoal ? $"BATIK GEMİ: {resName} {YieldMultiplier.Value:F1}x"
                         : Type == ResourceType.Food ? $"KIYI BALIKÇISI: {resName} {YieldMultiplier.Value:F1}x"
                         : $"KÜTÜK KOYU: {resName} {YieldMultiplier.Value:F1}x";
            }
            else if (IsSpecialContestNode.Value)
            {
                baseDesc = Type == ResourceType.Food ? "VAHA: ERZAK (Kuraklıkta 2x)"
                         : Type == ResourceType.GoldCoal ? "KÖMÜR/ALTIN (Kışın 2x)"
                         : "TAÇ ORMANI: ODUN";
            }
            else
            {
                baseDesc = $"{resName} {YieldMultiplier.Value:F1}x";
            }

            if (OwnerPlayerId.Value >= 0)
            {
                string state = HasOutpost.Value ? $"[T{OwnerPlayerId.Value + 1} KAYNAK KAMPI]" : $"[T{OwnerPlayerId.Value + 1} bölgesi]";
                Color c = Color.Lerp(RTSTeamColors.GetColor(OwnerPlayerId.Value), Color.white, 0.25f);
                OverheadText.SetTextAndColor($"{state} {baseDesc}", c);
            }
            else
            {
                Color c = IsShoreBoomNode.Value ? new Color(1.0f, 0.86f, 0.35f)
                        : IsSpecialContestNode.Value ? new Color(1.0f, 0.65f, 0.28f)
                        : new Color(0.82f, 0.86f, 0.88f);
                OverheadText.SetTextAndColor(baseDesc, c);
            }
        }

        public void RefreshVisuals()
        {
            KayKitWorldSkins.ApplyResourceNode(this);
            if (FoodVisualRoot != null) FoodVisualRoot.SetActive(Type == ResourceType.Food);
            if (TimberVisualRoot != null) TimberVisualRoot.SetActive(Type == ResourceType.Timber);
            if (GoldCoalVisualRoot != null) GoldCoalVisualRoot.SetActive(Type == ResourceType.GoldCoal);
            if (ShipwreckBonusRoot != null) ShipwreckBonusRoot.SetActive(IsShoreBoomNode.Value);

            if (RingRenderer != null)
            {
                Color ringCol = OwnerPlayerId.Value >= 0
                    ? RTSTeamColors.GetColor(OwnerPlayerId.Value)
                    : IsShoreBoomNode.Value ? new Color(0.95f, 0.78f, 0.20f)
                    : IsSpecialContestNode.Value ? new Color(1.0f, 0.55f, 0.14f)
                    : new Color(0.40f, 0.44f, 0.46f);
                RTSTeamColors.ApplyColor(RingRenderer, ringCol);
            }

            if (OutpostVisualRoot != null && HasOutpost.Value)
            {
                OutpostVisualRoot.SetActive(true);
                ColorOutpostRenderers();
            }

            RefreshOverheadLabel();
        }
    }
}
