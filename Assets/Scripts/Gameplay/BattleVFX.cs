using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using RTS.Simulation;

namespace RTS.Gameplay
{
    [Flags]
    public enum HitFxFlags
    {
        None = 0,
        Counter = 1,     // RPS counter hit (x1.6+)
        Weak = 2,        // Bad matchup (x0.6-)
        Blocked = 4,     // Absorbed by Vanguard shieldwall front
        HighGround = 8,  // Ranger cliff volley bonus
        Killing = 16,    // This hit killed the target
        FromTower = 32   // Watchtower bolt
    }

    /// <summary>
    /// Client-side battle readability layer (pure visuals, no gameplay):
    /// - Real arrows with team-colored trails (Ranger + Watchtower)
    /// - Melee slash arcs, spark / chip bursts, shieldwall "clang" rings, counter-hit shockwaves
    /// - Floating damage numbers (white = normal, orange = counter, blue = blocked, yellow = high ground)
    /// - Falling corpses instead of instant pop-out, building collapse dust + debris
    /// - Battle hotspot markers ("CATISMA  T1 vs T3") visible from max zoom + [B] hotkey to jump to the biggest fight
    /// Created automatically by TacticalVisualDirector; no scene/prefab changes needed.
    /// </summary>
    public class BattleVFX : MonoBehaviour
    {
        public static BattleVFX Instance { get; private set; }

        [Header("Toggles")]
        public bool ShowDamageNumbers = true;
        public bool ShowBattleMarkers = true;
        public float DamageNumberMaxCamDistance = 200f;

        // ---- Shared assets -------------------------------------------------
        private Material _dotMat;      // soft round sprite (sparks, dust, foot discs)
        private Material _ringMat;     // ring sprite (shockwaves, hotspot rings)
        private Material _vertexMat;   // white, vertex-colored (debris meshes, trails, lines)
        private Material _opaqueMat;   // URP unlit opaque (arrows, weapons)
        private Font _font;
        private Mesh _cubeMesh;
        private Camera _cam;

        public Material SoftDiscMaterial => _dotMat;
        public Material LineMaterial => _vertexMat;
        public Material OpaqueMaterial => _opaqueMat;

        // ---- Particle systems -----------------------------------------------
        private ParticleSystem _sparkPS;
        private ParticleSystem _debrisPS;
        private ParticleSystem _ringPS;
        private ParticleSystem _dustPS;
        private ParticleSystem _emberPS;
        private ParticleSystem _flowPS;

        // ---- Arrows ------------------------------------------------------------
        private class Arrow
        {
            public Transform Tf;
            public TrailRenderer Trail;
            public Renderer Head;
            public Vector3 Start;
            public Vector3 End;
            public float Elapsed;
            public float Duration;
            public float Arc;
        }
        private readonly List<Arrow> _arrows = new List<Arrow>();
        private readonly Queue<Arrow> _arrowPool = new Queue<Arrow>();

        // ---- Slash arcs --------------------------------------------------------
        private class Slash
        {
            public LineRenderer Lr;
            public Vector3 Center;
            public Vector3 Fwd;
            public Vector3 Right;
            public float Radius;
            public float Sweep;
            public float Tilt;
            public float Elapsed;
            public float Duration;
            public Color Col;
            public float Width;
        }
        private readonly List<Slash> _slashes = new List<Slash>();
        private readonly Queue<Slash> _slashPool = new Queue<Slash>();
        private const int SlashPoints = 12;

        // ---- Floating text -----------------------------------------------------
        private class FloatText
        {
            public Transform Tf;
            public TextMesh Tm;
            public Vector3 Origin;
            public Vector3 Drift;
            public float Elapsed;
            public float Duration;
            public Color Col;
            public float Size;
        }
        private readonly List<FloatText> _texts = new List<FloatText>();
        private readonly Queue<FloatText> _textPool = new Queue<FloatText>();
        private const int MaxFloatingTexts = 80;

        // ---- Corpses -------------------------------------------------------------
        private class Corpse
        {
            public Transform Tf;
            public float Elapsed;
            public float FallDelay;
            public Vector3 StartPos;
            public Quaternion StartRot;
            public Quaternion EndRot;
            public bool Drowned;
        }
        private readonly List<Corpse> _corpses = new List<Corpse>();
        private const int MaxCorpses = 40;
        private const float CorpseFall = 0.38f;
        private const float CorpseLie = 1.9f;
        private const float CorpseSink = 1.1f;

        // ---- Scheduled (delayed) FX --------------------------------------------
        private class Scheduled
        {
            public float FireTime;
            public Action Act;
        }
        private readonly List<Scheduled> _scheduled = new List<Scheduled>();

        // ---- Battle hotspots ---------------------------------------------------
        private struct CombatEvt
        {
            public Vector3 Pos;
            public int Mask;
            public float Time;
        }
        private class Hotspot
        {
            public Transform Ring;
            public Renderer RingR;
            public Transform LabelTf;
            public TextMesh Label;
            public Vector3 Pos;
            public Vector3 TargetPos;
            public float Radius;
            public float TargetRadius;
            public int Count;
            public int Mask;
            public bool Wanted;
            public float Alpha;
        }
        private readonly List<CombatEvt> _events = new List<CombatEvt>();
        private readonly List<Hotspot> _hotspots = new List<Hotspot>();
        private float _clusterTimer;
        private int _focusCycle;
        private const int MaxHotspots = 6;
        private const float EventWindow = 3.2f;
        private const float ClusterRadius = 22f;
        private const int MinEventsForHotspot = 4;

        private MaterialPropertyBlock _mpb;

        public int ActiveBattleCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < _hotspots.Count; i++)
                    if (_hotspots[i].Wanted) n++;
                return n;
            }
        }

        // =====================================================================
        // SETUP
        // =====================================================================

        private void Awake()
        {
            Instance = this;
            _mpb = new MaterialPropertyBlock();
            _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            _cubeMesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");

            Shader fxShader = Shader.Find("Sprites/Default");
            if (fxShader == null) fxShader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            if (fxShader == null) fxShader = Shader.Find("Universal Render Pipeline/Unlit");

            Shader opaqueShader = Shader.Find("Universal Render Pipeline/Unlit");
            if (opaqueShader == null) opaqueShader = fxShader;

            _dotMat = new Material(fxShader) { name = "FX_SoftDot", mainTexture = BuildDotTexture(64) };
            _ringMat = new Material(fxShader) { name = "FX_Ring", mainTexture = BuildRingTexture(128) };
            _vertexMat = new Material(fxShader) { name = "FX_VertexWhite", mainTexture = Texture2D.whiteTexture };
            _opaqueMat = new Material(opaqueShader) { name = "FX_OpaqueUnlit" };

            AnimationCurve shrink = new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(0.7f, 0.75f), new Keyframe(1f, 0f));
            AnimationCurve grow = new AnimationCurve(new Keyframe(0f, 0.15f, 0f, 3.2f), new Keyframe(1f, 1f, 0f, 0f));
            AnimationCurve puff = new AnimationCurve(new Keyframe(0f, 0.35f), new Keyframe(1f, 1.25f));
            AnimationCurve debrisShrink = new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(0.75f, 1f), new Keyframe(1f, 0f));

            _sparkPS = CreatePS("FX_Sparks", _dotMat, ParticleSystemRenderMode.Stretch, 0.9f, 1200, shrink, true, false, 1.6f);
            _debrisPS = CreatePS("FX_Debris", _vertexMat, ParticleSystemRenderMode.Mesh, 2.6f, 700, debrisShrink, false, true, 0.4f);
            _ringPS = CreatePS("FX_Rings", _ringMat, ParticleSystemRenderMode.HorizontalBillboard, 0f, 200, grow, true, false, 0f);
            _dustPS = CreatePS("FX_Dust", _dotMat, ParticleSystemRenderMode.Billboard, -0.05f, 600, puff, true, false, 2.2f);
            _emberPS = CreatePS("FX_Embers", _dotMat, ParticleSystemRenderMode.Billboard, -0.35f, 400, shrink, true, false, 0.8f);
            AnimationCurve flowCurve = new AnimationCurve(new Keyframe(0f, 0.2f), new Keyframe(0.1f, 1f), new Keyframe(0.9f, 1f), new Keyframe(1f, 0.1f));
            _flowPS = CreatePS("FX_ResourceFlow", _dotMat, ParticleSystemRenderMode.Billboard, 0f, 2000, flowCurve, false, false, 0f);

            ParticleSystemRenderer sparkR = _sparkPS.GetComponent<ParticleSystemRenderer>();
            sparkR.velocityScale = 0.045f;
            sparkR.lengthScale = 1.2f;

            ParticleSystem.CollisionModule col = _debrisPS.collision;
            col.enabled = true;
            col.type = ParticleSystemCollisionType.World;
            col.mode = ParticleSystemCollisionMode.Collision3D;
            col.quality = ParticleSystemCollisionQuality.Low;
            col.bounce = 0.28f;
            col.dampen = 0.45f;
            col.lifetimeLoss = 0f;

            for (int i = 0; i < MaxHotspots; i++)
                _hotspots.Add(CreateHotspot(i));
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        private ParticleSystem CreatePS(string psName, Material mat, ParticleSystemRenderMode mode, float gravity, int maxParticles,
                                        AnimationCurve sizeCurve, bool fade, bool meshMode, float drag)
        {
            GameObject go = new GameObject(psName);
            go.transform.SetParent(transform, false);
            ParticleSystem ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            ParticleSystem.MainModule main = ps.main;
            main.playOnAwake = false;
            main.loop = true;
            main.duration = 5f;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            main.maxParticles = maxParticles;
            main.gravityModifier = gravity;
            main.startSpeed = 0f;
            main.startLifetime = 0.5f;
            main.startSize = 1f;
            main.startRotation3D = meshMode;

            ParticleSystem.EmissionModule em = ps.emission;
            em.enabled = false;
            ParticleSystem.ShapeModule sh = ps.shape;
            sh.enabled = false;

            if (sizeCurve != null)
            {
                ParticleSystem.SizeOverLifetimeModule sol = ps.sizeOverLifetime;
                sol.enabled = true;
                sol.size = new ParticleSystem.MinMaxCurve(1f, sizeCurve);
            }

            if (fade)
            {
                Gradient g = new Gradient();
                g.SetKeys(
                    new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                    new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0.9f, 0.5f), new GradientAlphaKey(0f, 1f) });
                ParticleSystem.ColorOverLifetimeModule col = ps.colorOverLifetime;
                col.enabled = true;
                col.color = new ParticleSystem.MinMaxGradient(g);
            }

            if (drag > 0f)
            {
                ParticleSystem.LimitVelocityOverLifetimeModule lv = ps.limitVelocityOverLifetime;
                lv.enabled = true;
                lv.limit = 1000f;
                lv.drag = drag;
                lv.multiplyDragByParticleSize = false;
                lv.multiplyDragByParticleVelocity = false;
            }

            if (meshMode)
            {
                ParticleSystem.RotationOverLifetimeModule rot = ps.rotationOverLifetime;
                rot.enabled = true;
                rot.separateAxes = true;
                rot.x = new ParticleSystem.MinMaxCurve(-9f, 9f);
                rot.y = new ParticleSystem.MinMaxCurve(-9f, 9f);
                rot.z = new ParticleSystem.MinMaxCurve(-9f, 9f);
            }

            ParticleSystemRenderer r = go.GetComponent<ParticleSystemRenderer>();
            r.renderMode = mode;
            r.sharedMaterial = mat;
            if (meshMode) r.mesh = _cubeMesh;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;

            ps.Play();
            return ps;
        }

        private static Texture2D BuildDotTexture(int size)
        {
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "FX_DotTex" };
            Color32[] px = new Color32[size * size];
            float half = (size - 1) * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x - half) / half, dy = (y - half) / half;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float a = Mathf.Clamp01(1f - r);
                    a = a * a * (3f - 2f * a);
                    px[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return tex;
        }

        private static Texture2D BuildRingTexture(int size)
        {
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "FX_RingTex" };
            Color32[] px = new Color32[size * size];
            float half = (size - 1) * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x - half) / half, dy = (y - half) / half;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float band = Mathf.Exp(-Mathf.Pow((r - 0.84f) / 0.075f, 2f));
                    float inner = r < 0.84f ? 0.16f * Mathf.Clamp01(r / 0.84f) : 0f;
                    float a = Mathf.Clamp01(band + inner);
                    if (r > 1f) a = 0f;
                    px[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return tex;
        }

        // =====================================================================
        // PUBLIC API (called from NetworkUnit / NetworkBuilding RPCs)
        // =====================================================================

        public static float ArrowFlightTime(Vector3 from, Vector3 to)
        {
            float dist = Vector3.Distance(from, to);
            return Mathf.Clamp(dist / 30f, 0.18f, 0.75f);
        }

        /// <summary>Attacker-side visual: arrow for Rangers, slash arc for melee.</summary>
        public void PlayAttack(Vector3 from, Vector3 to, int teamId, UnitType role, bool isScout, bool toBuilding)
        {
            if (FogOfWar.IsPositionHidden(from) && FogOfWar.IsPositionHidden(to)) return;
            Color team = RTSTeamColors.GetColor(teamId);
            if (role == UnitType.Ranger && !isScout)
            {
                SpawnArrow(from, to, team, 2.6f);
                return;
            }

            Vector3 dir = to - from;
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.001f) dir = Vector3.forward;
            dir.Normalize();

            float camK = FxScale(to);
            // Strike point: just in front of the attacker towards the target
            Vector3 strike = from + dir * Mathf.Min(1.4f, Vector3.Distance(from, to) * 0.6f) + Vector3.up * 1.25f;
            Color slashCol = Color.Lerp(team, Color.white, 0.55f);

            if (role == UnitType.Vanguard)
            {
                SpawnSlash(strike, dir, 1.15f * camK, 120f, -0.35f, 0.17f, slashCol, 0.34f * camK);
            }
            else
            {
                // Raider sabre: wide, fast, diagonal + a second quick back-cut
                SpawnSlash(strike, dir, 1.55f * camK, 150f, 0.55f, 0.15f, slashCol, 0.30f * camK);
                SpawnSlash(strike + Vector3.up * 0.25f, dir, 1.25f * camK, 110f, -0.6f, 0.13f, Color.Lerp(slashCol, Color.white, 0.4f), 0.2f * camK);
            }
        }

        public void PlayUnitHit(NetworkUnit victim, float damage, HitFxFlags flags, Vector3 attackerPos, int attackerRole, int attackerTeam)
        {
            if (victim != null && FogOfWar.IsPositionHidden(victim.transform.position)) return;
            if (victim == null) return;
            Vector3 victimPos = victim.transform.position;
            int victimTeam = victim.OwnerTeamId.Value;
            RegisterCombatEvent((victimPos + attackerPos) * 0.5f, attackerTeam, victimTeam);

            bool ranged = attackerRole == (int)UnitType.Ranger || (flags & HitFxFlags.FromTower) != 0;
            float delay = ranged ? ArrowFlightTime(attackerPos, victimPos) : 0f;

            Transform victimTf = victim.transform;
            Vector3 fallbackPos = victimPos;
            Action act = () =>
            {
                Vector3 p = victimTf != null ? victimTf.position : fallbackPos;
                SpawnUnitImpact(p, attackerPos, damage, flags, ranged, victimTeam);
                if (victim != null && victim.VisualAnimator != null)
                    victim.VisualAnimator.PlayHit(attackerPos, (flags & HitFxFlags.Counter) != 0 ? 1.4f : 1f, (flags & HitFxFlags.Blocked) != 0);
            };

            if (delay <= 0.01f) act();
            else Schedule(delay, act);
        }

        public void PlayUnitDeath(NetworkUnit unit, Vector3 pos, int victimTeam, int victimRole, bool scout,
                                  int killerTeam, int killerRole, Vector3 killerPos, int cause)
        {
            if (FogOfWar.IsPositionHidden(pos)) return;
            // cause: 0 melee, 1 ranged, 2 tower, 3 drowned
            float delay = (cause == 1 || cause == 2) ? ArrowFlightTime(killerPos, pos) : 0.04f;
            Color team = RTSTeamColors.GetColor(victimTeam);

            if (unit != null)
            {
                GameObject visual = unit.GetActiveVisualRoot();
                if (visual != null)
                    SpawnCorpse(visual, team, killerPos, delay, cause == 3);
            }

            Schedule(delay, () =>
            {
                float k = FxScale(pos);
                if (cause == 3)
                {
                    PlaySplash(pos, 1.6f);
                }
                else
                {
                    Vector3 c = pos + Vector3.up * 1.1f;
                    for (int i = 0; i < 10; i++)
                    {
                        Vector3 v = UnityEngine.Random.insideUnitSphere * 4.5f + Vector3.up * 5.5f;
                        EmitDebris(c + UnityEngine.Random.insideUnitSphere * 0.4f, v, UnityEngine.Random.Range(0.18f, 0.34f) * k, UnityEngine.Random.Range(0.9f, 1.3f), Color.Lerp(team, Color.black, UnityEngine.Random.Range(0f, 0.35f)));
                    }
                    for (int i = 0; i < 5; i++)
                        Emit(_dustPS, pos + Vector3.up * 0.4f + UnityEngine.Random.insideUnitSphere * 0.8f, UnityEngine.Random.insideUnitSphere * 1.2f + Vector3.up * 0.6f,
                             UnityEngine.Random.Range(1.4f, 2.2f) * k, UnityEngine.Random.Range(0.7f, 1.0f), new Color(0.62f, 0.56f, 0.46f, 0.55f));
                    Emit(_ringPS, pos + Vector3.up * 0.15f, Vector3.zero, 4.2f * k, 0.45f, new Color(team.r, team.g, team.b, 0.9f));
                }
                SpawnFloatingText(pos + Vector3.up * 3.4f, "X", new Color(1f, 0.3f, 0.25f), 1.25f, 1.0f, true);
            });

            if (BattleFeedUI.Instance != null)
                BattleFeedUI.Instance.PushUnitKill(killerTeam, killerRole, victimTeam, victimRole, scout, cause);
            RegisterCombatEvent(pos, killerTeam, victimTeam);
        }

        public void PlayBuildingHit(NetworkBuilding b, float damage, Vector3 attackerPos, bool raider, int attackerRole, int attackerTeam)
        {
            if (b != null && FogOfWar.IsPositionHidden(b.transform.position)) return;
            if (b == null) return;
            RegisterCombatEvent(b.transform.position, attackerTeam, b.OwnerTeamId.Value);
            bool ranged = attackerRole == (int)UnitType.Ranger;
            float delay = ranged ? ArrowFlightTime(attackerPos, b.transform.position) : 0f;

            Bounds bounds = GetBounds(b.gameObject);
            Action act = () =>
            {
                Vector3 hit = bounds.ClosestPoint(attackerPos + Vector3.up * 1.6f);
                float k = FxScale(hit);
                Vector3 away = attackerPos - hit;
                away.y = 0f;
                away = away.sqrMagnitude > 0.01f ? away.normalized : Vector3.up;

                Color wood = new Color(0.45f, 0.32f, 0.2f);
                for (int i = 0; i < 4; i++)
                    EmitDebris(hit, (away * 2.5f + UnityEngine.Random.insideUnitSphere * 2.5f + Vector3.up * 3.5f), UnityEngine.Random.Range(0.14f, 0.26f) * k, 1f, Color.Lerp(wood, Color.black, UnityEngine.Random.value * 0.3f));
                for (int i = 0; i < 2; i++)
                    Emit(_dustPS, hit + UnityEngine.Random.insideUnitSphere * 0.5f, away * 0.8f + Vector3.up * 0.5f, UnityEngine.Random.Range(1.2f, 1.8f) * k, 0.8f, new Color(0.7f, 0.64f, 0.55f, 0.5f));
                for (int i = 0; i < 5; i++)
                    Emit(_sparkPS, hit, away * 4f + UnityEngine.Random.insideUnitSphere * 4f + Vector3.up * 2f, 0.22f * k, 0.3f, new Color(1f, 0.9f, 0.55f));

                if (raider)
                {
                    // Torch raid: embers + flame-coloured flicker
                    for (int i = 0; i < 7; i++)
                        Emit(_emberPS, hit + UnityEngine.Random.insideUnitSphere * 1.2f, UnityEngine.Random.insideUnitSphere * 0.8f + Vector3.up * 2.2f,
                             UnityEngine.Random.Range(0.35f, 0.6f) * k, UnityEngine.Random.Range(0.7f, 1.2f),
                             Color.Lerp(new Color(1f, 0.35f, 0.08f), new Color(1f, 0.85f, 0.3f), UnityEngine.Random.value));
                }

                if (ShouldShowNumbers(hit))
                {
                    Color c = raider ? new Color(1f, 0.6f, 0.2f) : new Color(0.92f, 0.88f, 0.8f);
                    SpawnFloatingText(hit + Vector3.up * 1.2f, Mathf.RoundToInt(damage).ToString(), c, raider ? 1.15f : 0.9f, 0.85f, false);
                }

                if (b != null) TweenJuice.PlayHitPunch(b.gameObject, 0.14f);
            };

            if (delay <= 0.01f) act();
            else Schedule(delay, act);
        }

        public void PlayBuildingDestroyed(NetworkBuilding b, Vector3 pos, int team, int kind, int killerTeam, int killerRole, bool flooded)
        {
            if (FogOfWar.IsPositionHidden(pos)) return;
            Bounds bounds = b != null ? GetBounds(b.gameObject) : new Bounds(pos + Vector3.up * 2f, new Vector3(5f, 4f, 5f));
            float k = FxScale(pos);
            Color teamCol = RTSTeamColors.GetColor(team);
            float radius = Mathf.Max(bounds.extents.x, bounds.extents.z);

            if (flooded)
            {
                PlaySplash(pos, 3.5f);
            }
            else
            {
                for (int i = 0; i < 26; i++)
                {
                    Vector3 p = bounds.center + Vector3.Scale(UnityEngine.Random.insideUnitSphere, bounds.extents);
                    Vector3 v = (p - bounds.center).normalized * UnityEngine.Random.Range(3f, 7f) + Vector3.up * UnityEngine.Random.Range(4f, 9f);
                    Color c = UnityEngine.Random.value < 0.4f ? Color.Lerp(teamCol, Color.black, 0.25f) : Color.Lerp(new Color(0.42f, 0.3f, 0.2f), Color.gray, UnityEngine.Random.value * 0.4f);
                    EmitDebris(p, v, UnityEngine.Random.Range(0.25f, 0.6f) * k, UnityEngine.Random.Range(1.1f, 1.7f), c);
                }
                for (int i = 0; i < 18; i++)
                {
                    Vector3 p = pos + new Vector3(UnityEngine.Random.Range(-radius, radius), UnityEngine.Random.Range(0.2f, 2.5f), UnityEngine.Random.Range(-radius, radius));
                    Emit(_dustPS, p, UnityEngine.Random.insideUnitSphere * 2.5f + Vector3.up * 1.4f, UnityEngine.Random.Range(3f, 5f) * k, UnityEngine.Random.Range(1.2f, 1.9f), new Color(0.6f, 0.55f, 0.48f, 0.6f));
                }
                for (int i = 0; i < 14; i++)
                    Emit(_emberPS, pos + Vector3.up * 1.5f + UnityEngine.Random.insideUnitSphere * radius, UnityEngine.Random.insideUnitSphere * 1.5f + Vector3.up * 3f,
                         UnityEngine.Random.Range(0.4f, 0.8f) * k, UnityEngine.Random.Range(1f, 1.6f), new Color(1f, 0.5f, 0.15f));
            }

            Emit(_ringPS, pos + Vector3.up * 0.2f, Vector3.zero, (radius * 2.8f + 6f) * k, 0.7f, new Color(1f, 0.82f, 0.5f, 0.9f));
            Emit(_ringPS, pos + Vector3.up * 0.25f, Vector3.zero, (radius * 1.8f + 4f) * k, 0.5f, new Color(teamCol.r, teamCol.g, teamCol.b, 0.9f));
            SpawnFloatingText(pos + Vector3.up * (bounds.size.y + 2.5f), "YIKILDI!", new Color(1f, 0.55f, 0.3f), 2.0f, 1.8f, true);

            if (BattleFeedUI.Instance != null)
                BattleFeedUI.Instance.PushBuildingDestroyed(killerTeam, killerRole, team, kind, flooded);
            RegisterCombatEvent(pos, killerTeam, team);
        }

        /// <summary>A short "caravan" of glowing dots travelling from a resource node to the team's camp.</summary>
        public void EmitResourceFlow(Vector3 from, Vector3 to, Color col, int count)
        {
            if (_flowPS == null) return;
            Vector3 d = to - from;
            float dist = d.magnitude;
            if (dist < 3f) return;
            float speed = Mathf.Clamp(dist / 3.2f, 14f, 40f);
            Vector3 dir = d / dist;
            Vector3 vel = dir * speed;
            float k = FxScale(from);
            for (int i = 0; i < count; i++)
            {
                float back = i * 1.6f;
                Vector3 p = from - dir * back + UnityEngine.Random.insideUnitSphere * 0.35f;
                float life = (dist + back) / speed;
                Emit(_flowPS, p, vel, (0.75f - i * 0.08f) * k, life, col);
            }
        }

        public void SpawnRing(Vector3 pos, float size, float life, Color col)
        {
            if (FogOfWar.IsPositionHidden(pos)) return;
            Emit(_ringPS, pos + Vector3.up * 0.2f, Vector3.zero, size * FxScale(pos), life, col);
        }

        public void SpawnDustBurst(Vector3 pos, float radius, int count)
        {
            if (FogOfWar.IsPositionHidden(pos)) return;
            float k = FxScale(pos);
            for (int i = 0; i < count; i++)
            {
                Vector3 p = pos + new Vector3(UnityEngine.Random.Range(-radius, radius), UnityEngine.Random.Range(0.2f, 1.2f), UnityEngine.Random.Range(-radius, radius));
                Emit(_dustPS, p, UnityEngine.Random.insideUnitSphere * 1.5f + Vector3.up * 1.2f, UnityEngine.Random.Range(1.6f, 2.8f) * k,
                     UnityEngine.Random.Range(0.8f, 1.3f), new Color(0.72f, 0.66f, 0.56f, 0.55f));
            }
        }

        public void SpawnSparkle(Vector3 pos, Color col, int count)
        {
            if (FogOfWar.IsPositionHidden(pos)) return;
            float k = FxScale(pos);
            for (int i = 0; i < count; i++)
                Emit(_emberPS, pos + UnityEngine.Random.insideUnitSphere * 1.2f, Vector3.up * UnityEngine.Random.Range(1.5f, 3.5f) + UnityEngine.Random.insideUnitSphere,
                     UnityEngine.Random.Range(0.35f, 0.6f) * k, UnityEngine.Random.Range(0.7f, 1.1f), col);
        }

        public void PlaySplash(Vector3 pos, float strength)
        {
            if (FogOfWar.IsPositionHidden(pos)) return;
            float k = FxScale(pos);
            Color water = new Color(0.55f, 0.8f, 1f, 0.9f);
            int n = Mathf.RoundToInt(5 * strength);
            for (int i = 0; i < n; i++)
            {
                Vector3 v = new Vector3(UnityEngine.Random.Range(-1.5f, 1.5f), UnityEngine.Random.Range(3f, 5.5f), UnityEngine.Random.Range(-1.5f, 1.5f)) * Mathf.Sqrt(strength);
                Emit(_sparkPS, pos + Vector3.up * 0.3f, v, 0.3f * k, 0.5f, water);
            }
            Emit(_ringPS, pos + Vector3.up * 0.12f, Vector3.zero, 2.2f * strength * k, 0.6f, new Color(0.75f, 0.9f, 1f, 0.85f));
        }

        // =====================================================================
        // IMPACT BUILDERS
        // =====================================================================

        private void SpawnUnitImpact(Vector3 victimPos, Vector3 attackerPos, float damage, HitFxFlags flags, bool ranged, int victimTeam)
        {
            float k = FxScale(victimPos);
            Vector3 away = victimPos - attackerPos;
            away.y = 0f;
            away = away.sqrMagnitude > 0.01f ? away.normalized : Vector3.forward;
            Vector3 hit = victimPos + Vector3.up * 1.2f - away * 0.45f;

            bool blocked = (flags & HitFxFlags.Blocked) != 0;
            bool counter = (flags & HitFxFlags.Counter) != 0;
            bool high = (flags & HitFxFlags.HighGround) != 0;

            if (blocked)
            {
                // Shield "clang": cold sparks bouncing back towards the attacker + small ring on the shield
                Color steel = new Color(0.75f, 0.9f, 1f);
                for (int i = 0; i < 7; i++)
                    Emit(_sparkPS, hit, (-away * 5f + UnityEngine.Random.insideUnitSphere * 4f + Vector3.up * 2.5f), 0.2f * k, 0.28f, steel);
                Emit(_ringPS, victimPos + Vector3.up * 0.15f, Vector3.zero, 2.4f * k, 0.3f, new Color(0.7f, 0.88f, 1f, 0.9f));
            }
            else
            {
                Color sparkCol = counter ? new Color(1f, 0.62f, 0.2f) : new Color(1f, 0.92f, 0.6f);
                int sparks = counter ? 10 : 6;
                for (int i = 0; i < sparks; i++)
                    Emit(_sparkPS, hit, (away * 4.5f + UnityEngine.Random.insideUnitSphere * 4f + Vector3.up * 2f), (counter ? 0.26f : 0.2f) * k, 0.3f, sparkCol);

                Color chip = Color.Lerp(RTSTeamColors.GetColor(victimTeam), Color.black, 0.2f);
                int chips = counter ? 4 : 2;
                for (int i = 0; i < chips; i++)
                    EmitDebris(hit, away * 3f + UnityEngine.Random.insideUnitSphere * 2f + Vector3.up * 3f, UnityEngine.Random.Range(0.1f, 0.18f) * k, 0.7f, chip);

                if (counter)
                    Emit(_ringPS, victimPos + Vector3.up * 0.15f, Vector3.zero, 3.6f * k, 0.38f, new Color(1f, 0.55f, 0.2f, 0.95f));
                if (!ranged)
                    Emit(_dustPS, victimPos + Vector3.up * 0.25f, away * 0.6f, 1.0f * k, 0.5f, new Color(0.65f, 0.6f, 0.5f, 0.45f));
            }

            if (!ShouldShowNumbers(victimPos)) return;

            string txt = Mathf.Max(1, Mathf.RoundToInt(damage)).ToString();
            Color col = new Color(1f, 1f, 1f);
            float size = 0.85f;
            if (blocked)
            {
                txt = "BLOK " + txt;
                col = new Color(0.62f, 0.85f, 1f);
                size = 0.8f;
            }
            else if (counter)
            {
                txt = txt + "!";
                col = new Color(1f, 0.58f, 0.18f);
                size = 1.25f;
            }
            else if (high)
            {
                txt = "^" + txt;
                col = new Color(1f, 0.92f, 0.35f);
                size = 1.05f;
            }
            else if ((flags & HitFxFlags.Weak) != 0)
            {
                col = new Color(0.7f, 0.7f, 0.7f);
                size = 0.7f;
            }
            SpawnFloatingText(victimPos + Vector3.up * 2.6f, txt, col, size, 0.85f, counter);
        }

        private bool ShouldShowNumbers(Vector3 pos)
        {
            if (!ShowDamageNumbers || _cam == null) return false;
            return (_cam.transform.position - pos).sqrMagnitude <= DamageNumberMaxCamDistance * DamageNumberMaxCamDistance;
        }

        // =====================================================================
        // PRIMITIVE FX SPAWNERS
        // =====================================================================

        private void Emit(ParticleSystem ps, Vector3 pos, Vector3 vel, float size, float life, Color col)
        {
            if (ps == null) return;
            ParticleSystem.EmitParams ep = new ParticleSystem.EmitParams
            {
                position = pos,
                velocity = vel,
                startSize = size,
                startLifetime = life,
                startColor = col
            };
            ps.Emit(ep, 1);
        }

        private void EmitDebris(Vector3 pos, Vector3 vel, float size, float life, Color col)
        {
            if (_debrisPS == null) return;
            ParticleSystem.EmitParams ep = new ParticleSystem.EmitParams
            {
                position = pos,
                velocity = vel,
                startSize = size,
                startLifetime = life,
                startColor = col,
                rotation3D = new Vector3(UnityEngine.Random.Range(0f, 360f), UnityEngine.Random.Range(0f, 360f), UnityEngine.Random.Range(0f, 360f))
            };
            _debrisPS.Emit(ep, 1);
        }

        public void SpawnArrow(Vector3 from, Vector3 to, Color tint, float arcHeight)
        {
            if (FogOfWar.IsPositionHidden(from) && FogOfWar.IsPositionHidden(to)) return;
            RTSAudioManager.Instance?.PlayArrow();
            Arrow a = _arrowPool.Count > 0 ? _arrowPool.Dequeue() : CreateArrow();
            a.Tf.gameObject.SetActive(true);
            a.Start = from + Vector3.up * 1.5f;
            a.End = to + Vector3.up * 1.1f;
            a.Elapsed = 0f;
            a.Duration = ArrowFlightTime(from, to);
            a.Arc = Mathf.Max(arcHeight, Vector3.Distance(from, to) * 0.16f);

            float k = Mathf.Lerp(1f, FxScale(to), 0.7f);
            a.Tf.localScale = Vector3.one * k;
            a.Tf.position = a.Start;
            RTSTeamColors.ApplyColor(a.Head, tint);

            Color trailCol = Color.Lerp(tint, Color.white, 0.35f);
            Gradient g = new Gradient();
            g.SetKeys(
                new[] { new GradientColorKey(trailCol, 0f), new GradientColorKey(trailCol, 1f) },
                new[] { new GradientAlphaKey(0.85f, 0f), new GradientAlphaKey(0f, 1f) });
            a.Trail.colorGradient = g;
            a.Trail.widthMultiplier = 0.22f * k;
            a.Trail.Clear();
            a.Trail.emitting = true;
            _arrows.Add(a);
        }

        private Arrow CreateArrow()
        {
            GameObject root = new GameObject("Arrow");
            root.transform.SetParent(transform, false);

            GameObject shaft = MakeCube("Shaft", root.transform, Vector3.zero, new Vector3(0.07f, 0.07f, 1.05f));
            RTSTeamColors.ApplyColor(shaft.GetComponent<Renderer>(), new Color(0.42f, 0.3f, 0.18f));
            GameObject head = MakeCube("Head", root.transform, new Vector3(0f, 0f, 0.58f), new Vector3(0.17f, 0.17f, 0.28f));
            GameObject fletch = MakeCube("Fletch", root.transform, new Vector3(0f, 0f, -0.46f), new Vector3(0.03f, 0.24f, 0.24f));
            RTSTeamColors.ApplyColor(fletch.GetComponent<Renderer>(), new Color(0.95f, 0.95f, 0.92f));

            TrailRenderer tr = root.AddComponent<TrailRenderer>();
            tr.sharedMaterial = _vertexMat;
            tr.time = 0.2f;
            tr.minVertexDistance = 0.25f;
            tr.widthCurve = new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(1f, 0f));
            tr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            tr.receiveShadows = false;
            tr.emitting = false;

            return new Arrow { Tf = root.transform, Trail = tr, Head = head.GetComponent<Renderer>() };
        }

        private GameObject MakeCube(string cubeName, Transform parent, Vector3 localPos, Vector3 localScale)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = cubeName;
            Collider c = go.GetComponent<Collider>();
            if (c != null) Destroy(c);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = localScale;
            Renderer r = go.GetComponent<Renderer>();
            r.sharedMaterial = _opaqueMat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            return go;
        }

        private void SpawnSlash(Vector3 center, Vector3 fwd, float radius, float sweepDeg, float tilt, float duration, Color col, float width)
        {
            RTSAudioManager.Instance?.PlayMeleeHit();
            Slash s;
            if (_slashPool.Count > 0) s = _slashPool.Dequeue();
            else
            {
                GameObject go = new GameObject("SlashArc");
                go.transform.SetParent(transform, false);
                LineRenderer lr = go.AddComponent<LineRenderer>();
                lr.sharedMaterial = _vertexMat;
                lr.useWorldSpace = true;
                lr.positionCount = SlashPoints;
                lr.numCapVertices = 2;
                lr.widthCurve = new AnimationCurve(new Keyframe(0f, 0.05f), new Keyframe(0.55f, 1f), new Keyframe(1f, 0.15f));
                lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                lr.receiveShadows = false;
                s = new Slash { Lr = lr };
            }

            s.Center = center;
            s.Fwd = fwd;
            s.Right = new Vector3(fwd.z, 0f, -fwd.x);
            s.Radius = radius;
            s.Sweep = sweepDeg;
            s.Tilt = tilt;
            s.Duration = duration;
            s.Elapsed = 0f;
            s.Col = col;
            s.Width = width;
            s.Lr.enabled = true;
            s.Lr.gameObject.SetActive(true);
            UpdateSlash(s);
            _slashes.Add(s);
        }

        private void UpdateSlash(Slash s)
        {
            float p = Mathf.Clamp01(s.Elapsed / s.Duration);
            float head = Mathf.Clamp01(p * 1.6f);
            float tail = Mathf.Clamp01(p * 1.6f - 0.55f);
            float halfSweep = s.Sweep * 0.5f * Mathf.Deg2Rad;

            for (int i = 0; i < SlashPoints; i++)
            {
                float u = Mathf.Lerp(tail, head, i / (float)(SlashPoints - 1));
                float ang = Mathf.Lerp(-halfSweep, halfSweep, u);
                Vector3 dir = s.Fwd * Mathf.Cos(ang) + s.Right * Mathf.Sin(ang);
                Vector3 pt = s.Center + dir * s.Radius + Vector3.up * (Mathf.Sin(ang) * s.Tilt * s.Radius);
                s.Lr.SetPosition(i, pt);
            }

            float alpha = 1f - p * p;
            Color c0 = new Color(s.Col.r, s.Col.g, s.Col.b, 0f);
            Color c1 = new Color(s.Col.r, s.Col.g, s.Col.b, alpha);
            s.Lr.startColor = c0;
            s.Lr.endColor = c1;
            s.Lr.widthMultiplier = s.Width * (1f + 0.3f * (1f - p));
        }

        public void SpawnFloatingText(Vector3 pos, string text, Color col, float size, float duration, bool bold)
        {
            if (FogOfWar.IsPositionHidden(pos)) return;
            if (_texts.Count >= MaxFloatingTexts)
            {
                // Recycle the oldest so the newest (most relevant) always shows
                FloatText old = _texts[0];
                _texts.RemoveAt(0);
                old.Tf.gameObject.SetActive(false);
                _textPool.Enqueue(old);
            }

            FloatText ft;
            if (_textPool.Count > 0) ft = _textPool.Dequeue();
            else
            {
                GameObject go = new GameObject("FloatText");
                go.transform.SetParent(transform, false);
                TextMesh tm = go.AddComponent<TextMesh>();
                tm.font = _font;
                tm.fontSize = 128;
                tm.characterSize = 0.5f;
                tm.anchor = TextAnchor.MiddleCenter;
                tm.alignment = TextAlignment.Center;
                tm.richText = true;
                MeshRenderer mr = go.GetComponent<MeshRenderer>();
                if (_font != null) mr.sharedMaterial = _font.material;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
                ft = new FloatText { Tf = go.transform, Tm = tm };
            }

            ft.Tm.text = text;
            ft.Tm.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            ft.Origin = pos;
            ft.Drift = new Vector3(UnityEngine.Random.Range(-0.6f, 0.6f), 0f, UnityEngine.Random.Range(-0.3f, 0.3f));
            ft.Elapsed = 0f;
            ft.Duration = duration;
            ft.Col = col;
            ft.Size = size;
            ft.Tf.gameObject.SetActive(true);
            _texts.Add(ft);
        }

        private void SpawnCorpse(GameObject visual, Color team, Vector3 killerPos, float fallDelay, bool drowned)
        {
            if (_corpses.Count >= MaxCorpses)
            {
                Corpse oldest = _corpses[0];
                _corpses.RemoveAt(0);
                if (oldest.Tf != null) Destroy(oldest.Tf.gameObject);
            }

            Transform src = visual.transform;
            GameObject clone = Instantiate(visual, src.position, src.rotation);
            clone.name = "Corpse";
            clone.transform.SetParent(transform, true);
            clone.transform.localScale = src.lossyScale;
            clone.SetActive(true);

            Collider[] cols = clone.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++) Destroy(cols[i]);

            // Instantiate does not copy MaterialPropertyBlocks -> re-tint (slightly darkened team colour)
            Renderer[] srcR = visual.GetComponentsInChildren<Renderer>(true);
            Renderer[] dstR = clone.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < dstR.Length && i < srcR.Length; i++)
            {
                _mpb.Clear();
                srcR[i].GetPropertyBlock(_mpb);
                bool tinted = !_mpb.isEmpty;
                Color own = tinted ? _mpb.GetColor("_BaseColor") : team;
                Color dead = Color.Lerp(own, new Color(0.15f, 0.15f, 0.15f), 0.35f);
                _mpb.Clear();
                if (tinted)
                {
                    _mpb.SetColor("_BaseColor", dead);
                    _mpb.SetColor("_Color", dead);
                }
                dstR[i].SetPropertyBlock(_mpb);
                dstR[i].enabled = srcR[i].enabled;
                dstR[i].shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }

            Vector3 away = src.position - killerPos;
            away.y = 0f;
            if (away.sqrMagnitude < 0.01f) away = -src.forward;
            away.Normalize();
            // Topple away from the killer: rotate around the horizontal axis perpendicular to 'away'
            Vector3 axis = Vector3.Cross(Vector3.up, away);
            Quaternion end = Quaternion.AngleAxis(drowned ? 35f : 84f, axis) * src.rotation;

            _corpses.Add(new Corpse
            {
                Tf = clone.transform,
                Elapsed = 0f,
                FallDelay = fallDelay,
                StartPos = clone.transform.position,
                StartRot = clone.transform.rotation,
                EndRot = end,
                Drowned = drowned
            });
        }

        private Hotspot CreateHotspot(int idx)
        {
            GameObject ring = GameObject.CreatePrimitive(PrimitiveType.Quad);
            ring.name = $"BattleHotspot_{idx}";
            Collider c = ring.GetComponent<Collider>();
            if (c != null) Destroy(c);
            ring.transform.SetParent(transform, false);
            ring.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
            Renderer rr = ring.GetComponent<Renderer>();
            rr.sharedMaterial = _ringMat;
            rr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            rr.receiveShadows = false;
            ring.SetActive(false);

            GameObject lbl = new GameObject($"BattleHotspotLabel_{idx}");
            lbl.transform.SetParent(transform, false);
            TextMesh tm = lbl.AddComponent<TextMesh>();
            tm.font = _font;
            tm.fontSize = 128;
            tm.characterSize = 0.5f;
            tm.anchor = TextAnchor.LowerCenter;
            tm.alignment = TextAlignment.Center;
            tm.fontStyle = FontStyle.Bold;
            tm.richText = true;
            MeshRenderer mr = lbl.GetComponent<MeshRenderer>();
            if (_font != null) mr.sharedMaterial = _font.material;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lbl.SetActive(false);

            return new Hotspot { Ring = ring.transform, RingR = rr, LabelTf = lbl.transform, Label = tm };
        }

        // =====================================================================
        // HOTSPOTS
        // =====================================================================

        public void RegisterCombatEvent(Vector3 pos, int teamA, int teamB)
        {
            if (FogOfWar.IsPositionHidden(pos)) return; // battles inside the fog leave no marker
            int mask = 0;
            if (teamA >= 0 && teamA < 4) mask |= 1 << teamA;
            if (teamB >= 0 && teamB < 4) mask |= 1 << teamB;
            _events.Add(new CombatEvt { Pos = pos, Mask = mask, Time = Time.time });
            if (_events.Count > 600) _events.RemoveRange(0, 100);
        }

        private class Cluster
        {
            public Vector3 Sum;
            public int Count;
            public int Mask;
            public float MaxDistSq;
            public Vector3 Center => Sum / Mathf.Max(1, Count);
        }

        private void RebuildHotspots()
        {
            float now = Time.time;
            _events.RemoveAll(e => now - e.Time > EventWindow);

            List<Cluster> clusters = new List<Cluster>();
            for (int i = 0; i < _events.Count; i++)
            {
                CombatEvt e = _events[i];
                Cluster best = null;
                float bestD = ClusterRadius * ClusterRadius;
                for (int c = 0; c < clusters.Count; c++)
                {
                    Vector3 d = clusters[c].Center - e.Pos;
                    d.y = 0f;
                    float dSq = d.sqrMagnitude;
                    if (dSq < bestD) { bestD = dSq; best = clusters[c]; }
                }
                if (best == null)
                {
                    best = new Cluster();
                    clusters.Add(best);
                }
                Vector3 off = best.Count > 0 ? (e.Pos - best.Center) : Vector3.zero;
                off.y = 0f;
                best.MaxDistSq = Mathf.Max(best.MaxDistSq, off.sqrMagnitude);
                best.Sum += e.Pos;
                best.Count++;
                best.Mask |= e.Mask;
            }

            clusters.RemoveAll(c => c.Count < MinEventsForHotspot);
            clusters.Sort((a, b) => b.Count.CompareTo(a.Count));
            if (clusters.Count > MaxHotspots) clusters.RemoveRange(MaxHotspots, clusters.Count - MaxHotspots);

            for (int h = 0; h < _hotspots.Count; h++) _hotspots[h].Wanted = false;

            bool[] claimed = new bool[_hotspots.Count];
            for (int c = 0; c < clusters.Count; c++)
            {
                Cluster cl = clusters[c];
                Vector3 center = cl.Center;
                int pick = -1;
                float pickD = 34f * 34f;
                for (int h = 0; h < _hotspots.Count; h++)
                {
                    if (claimed[h] || _hotspots[h].Alpha <= 0.01f) continue;
                    float dSq = (_hotspots[h].Pos - center).sqrMagnitude;
                    if (dSq < pickD) { pickD = dSq; pick = h; }
                }
                if (pick < 0)
                {
                    for (int h = 0; h < _hotspots.Count; h++)
                    {
                        if (!claimed[h] && _hotspots[h].Alpha <= 0.01f) { pick = h; break; }
                    }
                }
                if (pick < 0) continue;

                claimed[pick] = true;
                Hotspot hs = _hotspots[pick];
                bool fresh = hs.Alpha <= 0.01f;
                hs.Wanted = true;
                hs.TargetPos = center;
                hs.TargetRadius = Mathf.Clamp(Mathf.Sqrt(cl.MaxDistSq) * 1.25f + 7f, 9f, 28f);
                hs.Count = cl.Count;
                hs.Mask = cl.Mask;
                if (fresh)
                {
                    hs.Pos = center;
                    hs.Radius = hs.TargetRadius * 0.4f;
                }
                hs.Label.text = BuildHotspotLabel(hs.Mask, hs.Count);
            }
        }

        private static string BuildHotspotLabel(int mask, int count)
        {
            string teams = "";
            for (int t = 0; t < 4; t++)
            {
                if ((mask & (1 << t)) == 0) continue;
                if (teams.Length > 0) teams += "  vs  ";
                Color c = Color.Lerp(RTSTeamColors.GetColor(t), Color.white, 0.2f);
                teams += $"<color=#{ColorUtility.ToHtmlStringRGB(c)}>T{t + 1}</color>";
            }
            string title = count >= 18 ? "<color=#FF5A3C>BÜYÜK ÇATIŞMA</color>" : "<color=#FFB347>ÇATIŞMA</color>";
            return title + "\n" + teams;
        }

        private void UpdateHotspots(float dt)
        {
            float t = Time.unscaledTime;
            for (int i = 0; i < _hotspots.Count; i++)
            {
                Hotspot hs = _hotspots[i];
                float targetAlpha = (hs.Wanted && ShowBattleMarkers) ? 1f : 0f;
                hs.Alpha = Mathf.MoveTowards(hs.Alpha, targetAlpha, dt * (targetAlpha > hs.Alpha ? 3f : 1.2f));

                bool vis = hs.Alpha > 0.01f;
                if (hs.Ring.gameObject.activeSelf != vis) hs.Ring.gameObject.SetActive(vis);
                if (hs.LabelTf.gameObject.activeSelf != vis) hs.LabelTf.gameObject.SetActive(vis);
                if (!vis) continue;

                hs.Pos = Vector3.Lerp(hs.Pos, hs.TargetPos, 1f - Mathf.Exp(-3f * dt));
                hs.Radius = Mathf.Lerp(hs.Radius, hs.TargetRadius, 1f - Mathf.Exp(-4f * dt));

                float intensity = Mathf.Clamp01(hs.Count / 20f);
                float pulse = 1f + 0.06f * Mathf.Sin(t * (4f + 4f * intensity) + i);
                float diameter = hs.Radius * 2f * pulse;
                hs.Ring.position = hs.Pos + Vector3.up * 0.35f;
                hs.Ring.rotation = Quaternion.Euler(90f, t * 22f + i * 40f, 0f);
                hs.Ring.localScale = new Vector3(diameter, diameter, 1f);

                Color ringCol = Color.Lerp(new Color(1f, 0.72f, 0.25f), new Color(1f, 0.28f, 0.18f), intensity);
                ringCol.a = hs.Alpha * (0.55f + 0.25f * Mathf.Sin(t * 6f + i));
                _mpb.Clear();
                _mpb.SetColor("_Color", ringCol);
                _mpb.SetColor("_BaseColor", ringCol);
                hs.RingR.SetPropertyBlock(_mpb);

                float k = _cam != null ? Mathf.Clamp(Vector3.Distance(_cam.transform.position, hs.Pos) / 55f, 1f, 3.6f) : 1f;
                hs.LabelTf.position = hs.Pos + Vector3.up * (5.5f + 1.6f * k);
                hs.LabelTf.localScale = Vector3.one * (0.2f * k * (1f + 0.3f * intensity));
                if (_cam != null) hs.LabelTf.rotation = _cam.transform.rotation;
                Color lc = hs.Label.color;
                lc.a = hs.Alpha;
                hs.Label.color = lc;
            }
        }

        private void HandleHotkeys()
        {
            Keyboard kb = Keyboard.current;
            if (kb == null || !kb.bKey.wasPressedThisFrame) return;
            if (RTSCameraController.Instance == null) return;

            List<Hotspot> live = new List<Hotspot>();
            for (int i = 0; i < _hotspots.Count; i++)
                if (_hotspots[i].Wanted) live.Add(_hotspots[i]);
            if (live.Count == 0) return;

            live.Sort((a, b) => b.Count.CompareTo(a.Count));
            _focusCycle = (_focusCycle + 1) % live.Count;
            RTSCameraController.Instance.FocusWorldPoint(live[_focusCycle].Pos);
        }

        // =====================================================================
        // UPDATE LOOP
        // =====================================================================

        private void Schedule(float delay, Action act)
        {
            _scheduled.Add(new Scheduled { FireTime = Time.time + delay, Act = act });
        }

        private float FxScale(Vector3 worldPos)
        {
            if (_cam == null) return 1f;
            float d = Vector3.Distance(_cam.transform.position, worldPos);
            float k = Mathf.Clamp(d / 60f, 1f, 3.2f);
            return Mathf.Lerp(1f, k, 0.6f);
        }

        private static Bounds GetBounds(GameObject go)
        {
            Collider c = go.GetComponent<Collider>();
            if (c != null) return c.bounds;
            Renderer[] rs = go.GetComponentsInChildren<Renderer>();
            if (rs.Length == 0) return new Bounds(go.transform.position + Vector3.up * 2f, new Vector3(4f, 4f, 4f));
            Bounds b = rs[0].bounds;
            for (int i = 1; i < rs.Length; i++) b.Encapsulate(rs[i].bounds);
            return b;
        }

        private void Update()
        {
            _cam = Camera.main;
            float dt = Time.deltaTime;

            // Scheduled FX
            float now = Time.time;
            for (int i = _scheduled.Count - 1; i >= 0; i--)
            {
                if (_scheduled[i].FireTime <= now)
                {
                    Action a = _scheduled[i].Act;
                    _scheduled.RemoveAt(i);
                    try { if (a != null) a(); }
                    catch (Exception ex) { Debug.LogWarning("[BattleVFX] " + ex.Message); }
                }
            }

            UpdateArrows(dt);
            UpdateSlashes(dt);
            UpdateTexts(dt);
            UpdateCorpses(dt);

            _clusterTimer -= dt;
            if (_clusterTimer <= 0f)
            {
                _clusterTimer = 0.25f;
                RebuildHotspots();
            }
            UpdateHotspots(Time.unscaledDeltaTime);
            HandleHotkeys();
        }

        private void UpdateArrows(float dt)
        {
            for (int i = _arrows.Count - 1; i >= 0; i--)
            {
                Arrow a = _arrows[i];
                a.Elapsed += dt;
                float t = Mathf.Clamp01(a.Elapsed / a.Duration);
                Vector3 pos = Vector3.Lerp(a.Start, a.End, t);
                pos.y += Mathf.Sin(t * Mathf.PI) * a.Arc;

                float tn = Mathf.Min(1f, t + 0.04f);
                Vector3 next = Vector3.Lerp(a.Start, a.End, tn);
                next.y += Mathf.Sin(tn * Mathf.PI) * a.Arc;
                Vector3 dir = next - pos;
                if (dir.sqrMagnitude > 0.00001f)
                    a.Tf.rotation = Quaternion.LookRotation(dir);
                a.Tf.position = pos;

                if (t >= 1f)
                {
                    float k = FxScale(a.End);
                    Emit(_dustPS, a.End - Vector3.up * 0.7f, Vector3.up * 0.4f, 0.7f * k, 0.4f, new Color(0.7f, 0.65f, 0.55f, 0.4f));
                    a.Trail.emitting = false;
                    a.Tf.gameObject.SetActive(false);
                    _arrowPool.Enqueue(a);
                    _arrows.RemoveAt(i);
                }
            }
        }

        private void UpdateSlashes(float dt)
        {
            for (int i = _slashes.Count - 1; i >= 0; i--)
            {
                Slash s = _slashes[i];
                s.Elapsed += dt;
                if (s.Elapsed >= s.Duration)
                {
                    s.Lr.enabled = false;
                    s.Lr.gameObject.SetActive(false);
                    _slashPool.Enqueue(s);
                    _slashes.RemoveAt(i);
                    continue;
                }
                UpdateSlash(s);
            }
        }

        private void UpdateTexts(float dt)
        {
            Quaternion camRot = _cam != null ? _cam.transform.rotation : Quaternion.identity;
            for (int i = _texts.Count - 1; i >= 0; i--)
            {
                FloatText ft = _texts[i];
                ft.Elapsed += dt;
                float t = Mathf.Clamp01(ft.Elapsed / ft.Duration);
                if (t >= 1f)
                {
                    ft.Tf.gameObject.SetActive(false);
                    _textPool.Enqueue(ft);
                    _texts.RemoveAt(i);
                    continue;
                }

                float k = _cam != null ? Mathf.Clamp(Vector3.Distance(_cam.transform.position, ft.Origin) / 55f, 0.9f, 3.2f) : 1f;
                float rise = 1f - (1f - t) * (1f - t);
                ft.Tf.position = ft.Origin + (Vector3.up * 1.9f + ft.Drift) * rise * k;
                ft.Tf.rotation = camRot;

                float pop = t < 0.15f ? Mathf.Lerp(1.6f, 1f, t / 0.15f) : 1f;
                ft.Tf.localScale = Vector3.one * (0.13f * ft.Size * k * pop);

                Color c = ft.Col;
                c.a = t < 0.6f ? 1f : 1f - (t - 0.6f) / 0.4f;
                ft.Tm.color = c;
            }
        }

        private void UpdateCorpses(float dt)
        {
            for (int i = _corpses.Count - 1; i >= 0; i--)
            {
                Corpse c = _corpses[i];
                if (c.Tf == null)
                {
                    _corpses.RemoveAt(i);
                    continue;
                }

                c.Elapsed += dt;
                float t = c.Elapsed - c.FallDelay;
                if (t < 0f) continue; // still standing: the killing arrow hasn't landed yet

                if (t < CorpseFall)
                {
                    float f = t / CorpseFall;
                    float eased = f * f;
                    c.Tf.rotation = Quaternion.SlerpUnclamped(c.StartRot, c.EndRot, eased);
                    c.Tf.position = c.StartPos + Vector3.down * (c.Drowned ? 0.6f * f : 0f);
                }
                else if (t < CorpseFall + 0.12f)
                {
                    // Tiny bounce on impact
                    float f = (t - CorpseFall) / 0.12f;
                    c.Tf.rotation = Quaternion.SlerpUnclamped(c.StartRot, c.EndRot, 1f - 0.06f * Mathf.Sin(f * Mathf.PI));
                }
                else if (t < CorpseFall + CorpseLie)
                {
                    c.Tf.rotation = c.EndRot;
                }
                else if (t < CorpseFall + CorpseLie + CorpseSink)
                {
                    float f = (t - CorpseFall - CorpseLie) / CorpseSink;
                    c.Tf.position = c.StartPos + Vector3.down * ((c.Drowned ? 0.6f : 0f) + 1.8f * f * f);
                }
                else
                {
                    Destroy(c.Tf.gameObject);
                    _corpses.RemoveAt(i);
                }
            }
        }
    }
}
