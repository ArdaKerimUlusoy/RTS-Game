using Unity.Netcode;
using UnityEngine;
using RTS.Simulation;

namespace RTS.Gameplay
{
    public class NetworkSubEventActor : NetworkBehaviour
    {
        public static NetworkSubEventActor ActiveInstance { get; private set; }

        public NetworkVariable<int> EventType = new NetworkVariable<int>((int)SubEventType.MuffaloMigration);
        public NetworkVariable<float> RemainingValue = new NetworkVariable<float>(150f);
        public NetworkVariable<Vector3> SyncedPos = new NetworkVariable<Vector3>();
        public NetworkVariable<Vector3> SyncedDestination = new NetworkVariable<Vector3>();

        public float MigrationSpeed = 2.6f;
        public float HarvestRadius = 9.0f;

        [Header("Visuals")]
        public Renderer[] VisualRenderers;
        public Transform BeaconRing;

        public SubEventType Type => (SubEventType)EventType.Value;

        public override void OnNetworkSpawn()
        {
            ActiveInstance = this;
            if (IsServer)
                SyncedPos.Value = transform.position;
            else
                transform.position = SyncedPos.Value;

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

            if (BeaconRing != null)
            {
                float s = 8.5f + 1.2f * Mathf.Sin(Time.unscaledTime * 4f);
                BeaconRing.localScale = new Vector3(s, 0.05f, s);
            }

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
    }
}
