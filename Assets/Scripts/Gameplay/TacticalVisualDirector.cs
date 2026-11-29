using System.Collections.Generic;
using UnityEngine;
using RTS.Simulation;

namespace RTS.Gameplay
{
    /// <summary>
    /// Renders curved ranged projectiles, hit sparks, and crisp tactical movement vectors
    /// (showing where each AI's Army, Scout Rider, Nomad Caravan, and Muffalo Herd are heading!).
    /// </summary>
    public class TacticalVisualDirector : MonoBehaviour
    {
        public static TacticalVisualDirector Instance { get; private set; }

        public bool ShowTacticalVectors = true;

        private class ActiveBolt
        {
            public Transform Tf;
            public Vector3 Start;
            public Vector3 End;
            public float Elapsed;
            public float Duration;
            public float ArcHeight;
        }

        private readonly List<ActiveBolt> _bolts = new List<ActiveBolt>();
        private readonly Queue<Transform> _boltPool = new Queue<Transform>();
        private Material _unlitLineMat;
        private Material _boltMat;

        // Tactical lines: 4 AI/Team Army lines + 4 Scout lines + 4 Caravan lines + 1 Muffalo line
        private LineRenderer[] _armyLines;
        private Transform[] _armyTargetRings;
        private LineRenderer[] _scoutLines;
        private LineRenderer[] _caravanLines;
        private LineRenderer _subEventLine;

        private void Awake()
        {
            Instance = this;
            Shader unlit = Shader.Find("Universal Render Pipeline/Unlit");
            if (unlit == null) unlit = Shader.Find("Sprites/Default");
            _unlitLineMat = new Material(unlit);
            _boltMat = new Material(unlit);
            _boltMat.color = new Color(1f, 0.92f, 0.45f);
            if (_boltMat.HasProperty("_BaseColor"))
                _boltMat.SetColor("_BaseColor", new Color(1f, 0.92f, 0.45f));

            InitializeVectorRenderers();

            // Battle readability layer (arrows, slashes, hit sparks, damage numbers, corpses, hotspots, kill feed)
            if (GetComponent<BattleVFX>() == null) gameObject.AddComponent<BattleVFX>();
            if (GetComponent<BattleFeedUI>() == null) gameObject.AddComponent<BattleFeedUI>();
            if (GetComponent<MatchNarrator>() == null) gameObject.AddComponent<MatchNarrator>();
        }

        private void InitializeVectorRenderers()
        {
            _armyLines = new LineRenderer[4];
            _armyTargetRings = new Transform[4];
            _scoutLines = new LineRenderer[4];
            _caravanLines = new LineRenderer[4];

            for (int i = 0; i < 4; i++)
            {
                Color c = RTSTeamColors.GetColor(i);
                _armyLines[i] = CreateLine($"ArmyVector_T{i}", c, 0.38f, 0.16f);
                _scoutLines[i] = CreateLine($"ScoutVector_T{i}", Color.Lerp(c, Color.cyan, 0.45f), 0.20f, 0.10f);
                _caravanLines[i] = CreateLine($"CaravanVector_T{i}", Color.Lerp(c, Color.white, 0.35f), 0.45f, 0.25f);

                GameObject ring = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                ring.name = $"ArmyTargetBeacon_T{i}";
                ring.transform.SetParent(transform, false);
                ring.transform.localScale = new Vector3(3.2f, 0.06f, 3.2f);
                Collider col = ring.GetComponent<Collider>();
                if (col != null) Destroy(col);
                Renderer r = ring.GetComponent<Renderer>();
                r.sharedMaterial = new Material(_unlitLineMat);
                Color rc = new Color(c.r, c.g, c.b, 0.85f);
                RTSTeamColors.ApplyColor(r, rc);
                ring.SetActive(false);
                _armyTargetRings[i] = ring.transform;
            }

            _subEventLine = CreateLine("MuffaloMigrationPath", new Color(1f, 0.78f, 0.25f), 0.45f, 0.22f);
        }

        private LineRenderer CreateLine(string name, Color col, float startW, float endW)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(transform, false);
            LineRenderer lr = go.AddComponent<LineRenderer>();
            lr.material = new Material(_unlitLineMat);
            if (lr.material.HasProperty("_BaseColor"))
                lr.material.SetColor("_BaseColor", col);
            lr.material.color = col;
            lr.startColor = col;
            lr.endColor = new Color(col.r, col.g, col.b, 0.35f);
            lr.startWidth = startW;
            lr.endWidth = endW;
            lr.positionCount = 2;
            lr.useWorldSpace = true;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.enabled = false;
            return lr;
        }

        public void SpawnProjectileVisual(Vector3 from, Vector3 to, Color tint, float arcHeight = 2.4f)
        {
            if (BattleVFX.Instance != null)
            {
                BattleVFX.Instance.SpawnArrow(from, to, tint, arcHeight);
                return;
            }

            Transform tf;
            if (_boltPool.Count > 0)
            {
                tf = _boltPool.Dequeue();
                tf.gameObject.SetActive(true);
            }
            else
            {
                GameObject bolt = GameObject.CreatePrimitive(PrimitiveType.Cube);
                bolt.name = "ArrowTracer";
                bolt.transform.SetParent(transform, false);
                bolt.transform.localScale = new Vector3(0.14f, 0.14f, 0.95f);
                Collider c = bolt.GetComponent<Collider>();
                if (c != null) Destroy(c);
                bolt.GetComponent<Renderer>().sharedMaterial = _boltMat;
                tf = bolt.transform;
            }

            RTSTeamColors.ApplyColor(tf.GetComponent<Renderer>(), tint);
            float dist = Vector3.Distance(from, to);
            float dur = Mathf.Clamp(dist / 28f, 0.14f, 0.55f);

            _bolts.Add(new ActiveBolt
            {
                Tf = tf,
                Start = from + Vector3.up * 1.3f,
                End = to + Vector3.up * 1.0f,
                Elapsed = 0f,
                Duration = dur,
                ArcHeight = arcHeight
            });
        }

        private void Update()
        {
            UpdateProjectiles(Time.deltaTime);
            UpdateTacticalMovementIndicators();
        }

        private void UpdateProjectiles(float dt)
        {
            for (int i = _bolts.Count - 1; i >= 0; i--)
            {
                ActiveBolt b = _bolts[i];
                b.Elapsed += dt;
                float t = Mathf.Clamp01(b.Elapsed / b.Duration);
                Vector3 pos = Vector3.Lerp(b.Start, b.End, t);
                pos.y += Mathf.Sin(t * Mathf.PI) * b.ArcHeight;

                Vector3 nextPos = Vector3.Lerp(b.Start, b.End, Mathf.Min(1f, t + 0.05f));
                nextPos.y += Mathf.Sin(Mathf.Min(1f, t + 0.05f) * Mathf.PI) * b.ArcHeight;
                Vector3 dir = nextPos - pos;
                if (dir.sqrMagnitude > 0.0001f)
                    b.Tf.rotation = Quaternion.LookRotation(dir);
                b.Tf.position = pos;

                if (t >= 1f)
                {
                    b.Tf.gameObject.SetActive(false);
                    _boltPool.Enqueue(b.Tf);
                    _bolts.RemoveAt(i);
                }
            }
        }

        private void UpdateTacticalMovementIndicators()
        {
            if (!ShowTacticalVectors || RTSMatchManager.Instance == null || !RTSMatchManager.Instance.IsSpawned)
            {
                DisableAllLines();
                return;
            }

            float pulseScale = 2.6f + 0.45f * Mathf.Sin(Time.unscaledTime * 5f);

            for (int team = 0; team < 4; team++)
            {
                // 1. Main Combat Squad Centroid -> Average Move Destination
                Vector3 armySum = Vector3.zero;
                Vector3 targetSum = Vector3.zero;
                int movingCombatCount = 0;

                NetworkUnit scoutUnit = null;

                for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
                {
                    NetworkUnit u = NetworkUnit.AllUnits[i];
                    if (u == null || !u.IsSpawned || u.OwnerTeamId.Value != team) continue;

                    if (u.IsScout.Value)
                    {
                        scoutUnit = u;
                        continue;
                    }

                    if (u.HasActiveMoveIndicator(out Vector3 dest))
                    {
                        armySum += u.transform.position;
                        targetSum += dest;
                        movingCombatCount++;
                    }
                }

                if (movingCombatCount > 0)
                {
                    Vector3 from = armySum / movingCombatCount + Vector3.up * 0.55f;
                    Vector3 to = targetSum / movingCombatCount + Vector3.up * 0.55f;
                    if ((to - from).sqrMagnitude > 6f)
                    {
                        SetCurvedLine(_armyLines[team], from, to, 1.4f);
                        _armyTargetRings[team].gameObject.SetActive(true);
                        _armyTargetRings[team].position = new Vector3(to.x, to.y - 0.4f, to.z);
                        _armyTargetRings[team].localScale = new Vector3(pulseScale, 0.06f, pulseScale);
                    }
                    else
                    {
                        _armyLines[team].enabled = false;
                        _armyTargetRings[team].gameObject.SetActive(false);
                    }
                }
                else
                {
                    _armyLines[team].enabled = false;
                    _armyTargetRings[team].gameObject.SetActive(false);
                }

                // 2. Scout Recon Vector!
                if (scoutUnit != null && scoutUnit.HasActiveMoveIndicator(out Vector3 scoutDest) &&
                    (scoutDest - scoutUnit.transform.position).sqrMagnitude > 4f)
                {
                    SetCurvedLine(_scoutLines[team],
                        scoutUnit.transform.position + Vector3.up * 0.6f,
                        scoutDest + Vector3.up * 0.6f,
                        0.9f);
                }
                else
                {
                    _scoutLines[team].enabled = false;
                }

                // 3. Nomadic Caravan Relocation Vector!
                NetworkBuilding th = RTSPlayerController.FindTeamTownHall(team);
                if (th != null && th.CurrentTHState != TownHallState.Deployed &&
                    (th.SyncedDestination.Value - th.transform.position).sqrMagnitude > 3f)
                {
                    SetCurvedLine(_caravanLines[team],
                        th.transform.position + Vector3.up * 1.2f,
                        th.SyncedDestination.Value + Vector3.up * 1.2f,
                        2.2f);
                }
                else
                {
                    _caravanLines[team].enabled = false;
                }
            }

            // 4. Active Muffalo Migration Path Vector!
            if (NetworkSubEventActor.ActiveInstance != null &&
                NetworkSubEventActor.ActiveInstance.Type == SubEventType.MuffaloMigration)
            {
                Vector3 a = NetworkSubEventActor.ActiveInstance.transform.position + Vector3.up * 1.0f;
                Vector3 b = NetworkSubEventActor.ActiveInstance.SyncedDestination.Value + Vector3.up * 1.0f;
                if ((b - a).sqrMagnitude > 4f)
                    SetCurvedLine(_subEventLine, a, b, 1.8f);
                else
                    _subEventLine.enabled = false;
            }
            else
            {
                _subEventLine.enabled = false;
            }
        }

        private static void SetCurvedLine(LineRenderer lr, Vector3 a, Vector3 b, float lift)
        {
            lr.positionCount = 9;
            for (int i = 0; i < 9; i++)
            {
                float t = i / 8f;
                Vector3 p = Vector3.Lerp(a, b, t);
                p.y += Mathf.Sin(t * Mathf.PI) * lift;
                lr.SetPosition(i, p);
            }
            lr.enabled = true;
        }

        private void DisableAllLines()
        {
            if (_armyLines == null) return;
            for (int i = 0; i < 4; i++)
            {
                if (_armyLines[i] != null) _armyLines[i].enabled = false;
                if (_scoutLines[i] != null) _scoutLines[i].enabled = false;
                if (_caravanLines[i] != null) _caravanLines[i].enabled = false;
                if (_armyTargetRings[i] != null) _armyTargetRings[i].gameObject.SetActive(false);
            }
            if (_subEventLine != null) _subEventLine.enabled = false;
        }
    }
}
