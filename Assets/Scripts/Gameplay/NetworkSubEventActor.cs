using Unity.Netcode;
using UnityEngine;
using RTS.Simulation;

namespace RTS.Gameplay
{
    public class NetworkSubEventActor : NetworkBehaviour
    {
        public static NetworkSubEventActor ActiveInstance { get; private set; }

        public NetworkVariable<int> EventType = new NetworkVariable<int>((int)SubEventType.MuffaloMigration);
        public NetworkVariable<float> RemainingValue = new NetworkVariable<float>(175f);
        public NetworkVariable<float> MaxValue = new NetworkVariable<float>(175f);
        /// <summary>-1 = idle, 0..3 = team currently harvesting, -2 = contested by enemies.</summary>
        public NetworkVariable<int> ClaimingTeamId = new NetworkVariable<int>(-1);
        public NetworkVariable<Vector3> SyncedPos = new NetworkVariable<Vector3>();
        public NetworkVariable<Vector3> SyncedDestination = new NetworkVariable<Vector3>();

        public float MigrationSpeed = 2.6f;
        public float HarvestRadius = 9.0f;

        [Header("Visuals")]
        public Renderer[] VisualRenderers;
        public Transform BeaconRing;

        private WorldBillboardLabel _label;
        private Renderer _beaconRenderer;
        private float _popupTimer;

        public SubEventType Type => (SubEventType)EventType.Value;

        public override void OnNetworkSpawn()
        {
            ActiveInstance = this;
            if (IsServer)
                SyncedPos.Value = transform.position;
            else
                transform.position = SyncedPos.Value;

            _label = GetComponentInChildren<WorldBillboardLabel>();
            if (_label != null) _label.Priority = 9; // always visible above units
            if (BeaconRing != null) _beaconRenderer = BeaconRing.GetComponent<Renderer>();

            EventType.OnValueChanged += (_, __) => { ApplySubEventColor(); KayKitWorldSkins.ApplySubEvent(this); };
            ApplySubEventColor();
            KayKitWorldSkins.ApplySubEvent(this);
            TweenJuice.PlayPopIn(gameObject, 0.48f);
        }

        public override void OnNetworkDespawn()
        {
            if (ActiveInstance == this)
                ActiveInstance = null;
        }

        private void ApplySubEventColor()
        {
            Color col = Type == SubEventType.MuffaloMigration ? new Color(0.82f, 0.68f, 0.48f)
                      : Type == SubEventType.FrozenCaravan ? new Color(0.38f, 0.88f, 1.0f)
                      : new Color(0.95f, 0.75f, 0.24f);

            if (VisualRenderers == null) return;
            for (int i = 0; i < VisualRenderers.Length; i++)
            {
                if (VisualRenderers[i] != null)
                    RTSTeamColors.ApplyColor(VisualRenderers[i], col);
            }
        }

        private void Update()
        {
            if (!IsSpawned) return;

            UpdateClaimFeedbackVisuals();

            if (!IsServer)
            {
                transform.position = Vector3.Lerp(transform.position, SyncedPos.Value, 10f * Time.deltaTime);
                return;
            }

            if (Type == SubEventType.MuffaloMigration)
            {
                Vector3 pos = transform.position;
                Vector3 dest = SyncedDestination.Value;
                Vector3 flatTarget = new Vector3(dest.x, pos.y, dest.z);
                if ((flatTarget - pos).sqrMagnitude > 2.0f)
                {
                    Vector3 next = Vector3.MoveTowards(pos, flatTarget, MigrationSpeed * Time.deltaTime);
                    if (IslandTerrainRuntime.Instance != null)
                        next.y = IslandTerrainRuntime.Instance.SampleWalkableSurfaceY(next);
                    transform.position = next;
                    if ((next - pos).sqrMagnitude > 0.0001f)
                        transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation((flatTarget - pos).normalized), 8f * Time.deltaTime);
                }
            }

            if ((transform.position - SyncedPos.Value).sqrMagnitude > 0.004f)
                SyncedPos.Value = transform.position;
        }

        private void UpdateClaimFeedbackVisuals()
        {
            int claimer = ClaimingTeamId.Value;
            float maxV = Mathf.Max(1f, MaxValue.Value);
            float claimedPct = Mathf.Clamp01(1f - RemainingValue.Value / maxV);

            // 1. Dynamic Beacon Ring scale & color
            if (BeaconRing != null)
            {
                float speed = claimer == -2 ? 10f : claimer >= 0 ? 7f : 3.5f;
                float amp = claimer >= 0 ? 1.4f : 0.9f;
                float s = (HarvestRadius * 1.85f) + amp * Mathf.Sin(Time.unscaledTime * speed);
                BeaconRing.localScale = new Vector3(s, 0.06f, s);

                if (_beaconRenderer != null)
                {
                    Color ringCol = claimer == -2
                        ? Color.Lerp(new Color(1f, 0.25f, 0.2f), new Color(1f, 0.7f, 0.2f), 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 12f))
                        : claimer >= 0
                            ? Color.Lerp(RTSTeamColors.GetColor(claimer), Color.white, 0.2f)
                            : new Color(1f, 0.84f, 0.30f);
                    RTSTeamColors.ApplyColor(_beaconRenderer, ringCol);
                }
            }

            // 2. Clear overhead label with progress bar & instructions
            if (_label != null)
            {
                string title = Type == SubEventType.MuffaloMigration ? "MUFFALO SÜRÜSÜ"
                             : Type == SubEventType.FrozenCaravan ? "DONMUŞ KERVAN"
                             : "SÜRÜKLENEN KÜTÜK";
                string reward = Type == SubEventType.MuffaloMigration ? "+Erzak & Altın"
                              : Type == SubEventType.FrozenCaravan ? "+Altın & Odun"
                              : "+Odun & Altın";

                int bars = Mathf.RoundToInt(claimedPct * 10f);
                string barStr = "[" + new string('█', bars) + new string('░', 10 - bars) + $"] %{claimedPct * 100f:F0}";

                if (claimer == -2)
                {
                    _label.SetTextAndColor($"{title}\nÇATIŞMA — Düşmanı uzaklaştır!\n{barStr}", new Color(1f, 0.42f, 0.32f));
                }
                else if (claimer >= 0)
                {
                    Color tc = Color.Lerp(RTSTeamColors.GetColor(claimer), Color.white, 0.35f);
                    _label.SetTextAndColor($"{title} · TOPLANIYOR (T{claimer + 1})\n{reward}  {barStr}", tc);
                }
                else
                {
                    _label.SetTextAndColor($"{title} ({reward})\nAskerini halkaya yaklaştır!\n{barStr}", new Color(1f, 0.90f, 0.38f));
                }
            }

            // 3. Periodic floating resource feedback popup & sparkle while actively harvesting
            if (claimer >= 0)
            {
                _popupTimer -= Time.deltaTime;
                if (_popupTimer <= 0f)
                {
                    _popupTimer = 1.25f;
                    if (BattleVFX.Instance != null)
                    {
                        Color tc = Color.Lerp(RTSTeamColors.GetColor(claimer), Color.white, 0.35f);
                        string pop = Type == SubEventType.MuffaloMigration ? "+21 Erzak  +5 Altın"
                                   : Type == SubEventType.FrozenCaravan ? "+20 Altın  +8 Odun"
                                   : "+19 Odun  +10 Altın";
                        BattleVFX.Instance.SpawnSparkle(transform.position + Vector3.up * 2.0f, tc, 8);
                        BattleVFX.Instance.SpawnFloatingText(transform.position + Vector3.up * 3.4f, pop, tc, 0.22f, 1.1f, true);
                    }
                    if (RTSMatchManager.Instance != null && RTSMatchManager.Instance.GetLocalPlayerTeamId() == claimer)
                        RTSAudioManager.Instance?.PlayClaimReward();
                }
            }
            else
            {
                _popupTimer = 0.2f;
            }
        }
    }
}
