#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Rendering;
using RTS.Simulation;

namespace RTS.Gameplay
{
    /// <summary>
    /// NOMARA trailer shoot (editor only). Started by Tools > RTS > NOMARA Trailer Çekimi.
    /// Starts a 4-bot "AI showcase" match, then films a fixed list of cinematic shots with the main camera,
    /// forcing climate phases / sub-events right before the shots that need them. Each shot is recorded to
    /// its own MP4 by the editor-side NomaraTrailerRecorder (Unity Recorder) through NomaraTrailerBridge.
    /// Shot timing is counted in frames (Recorder runs at a constant 30 fps), so every take has an exact length.
    /// </summary>
    public class NomaraTrailerDirector : MonoBehaviour
    {
        public const int Fps = 30;

        private Camera _cam;
        private Behaviour _rtsCamController;
        private readonly List<Canvas> _hiddenCanvases = new List<Canvas>();
        private bool _cleanFrame = true;
        private float _labelSweep;

        public static void Launch()
        {
            if (FindFirstObjectByType<NomaraTrailerDirector>() != null) return;
            GameObject go = new GameObject("NOMARA_TrailerDirector");
            DontDestroyOnLoad(go);
            go.AddComponent<NomaraTrailerDirector>();
        }

        private void Start()
        {
            RenderPipelineManager.beginCameraRendering += OnBeginCamera;
            RenderPipelineManager.endCameraRendering += OnEndCamera;
            StartCoroutine(Run());
        }

        private void OnDestroy()
        {
            RenderPipelineManager.beginCameraRendering -= OnBeginCamera;
            RenderPipelineManager.endCameraRendering -= OnEndCamera;
            RestoreOverlays();
        }

        private void Log(string m) => Debug.Log("[NOMARA Trailer] " + m);

        // =====================================================================
        // MAIN SCRIPT
        // =====================================================================
        private IEnumerator Run()
        {
            Log("Maç hazırlanıyor (Yapay Zeka Gösterisi)...");
            yield return WaitUntilReal(() => MainMenuUI.Instance != null && NetworkManager.Singleton != null, 30f);
            if (!NetworkManager.Singleton.IsListening) InvokeStartWatchAI();

            yield return WaitUntilReal(() => RTSMatchManager.Instance != null && RTSMatchManager.Instance.IsSpawned
                                             && RTSMatchManager.Instance.LobbySlots.Count == 4, 30f);
            RTSMatchManager mm = RTSMatchManager.Instance;
            if (mm == null) { Fail("RTSMatchManager bulunamadı."); yield break; }
            if (!mm.MatchStarted.Value) InvokePrivate(mm, "ServerStartMatch");
            yield return WaitUntilReal(() => mm.MatchStarted.Value && NetworkBuilding.AllBuildings.Count >= 4, 30f);
            yield return WaitReal(2.0f);

            _cam = Camera.main;
            if (_cam == null) { Fail("Ana kamera yok."); yield break; }
            _rtsCamController = _cam.GetComponent<RTSCameraController>();
            if (_rtsCamController != null) _rtsCamController.enabled = false;
            SetCleanFrame(true);
            PrepareWorldForFilming();

            Vector3 th = TownHallOf(0);
            Vector3 th2 = TownHallOf(2);

            // ---- 01 Island reveal: from the open sea toward the island (scout setup, calm) ----
            Speed(1f);
            yield return Shot("01_island_reveal", 9f, t =>
            {
                float e = Ease(t);
                Vector3 p = Vector3.Lerp(new Vector3(-40f, 165f, -470f), new Vector3(0f, 118f, -235f), e);
                return (p, Vector3.Lerp(new Vector3(0f, 0f, -40f), new Vector3(0f, 0f, 10f), e));
            });

            // ---- 02 Crown citadel low fly-over ----
            yield return Shot("02_crown_flyover", 7f, t =>
            {
                float a = Mathf.Lerp(-140f, -40f, Ease(t)) * Mathf.Deg2Rad;
                Vector3 p = new Vector3(Mathf.Cos(a) * 46f, Mathf.Lerp(30f, 22f, t), Mathf.Sin(a) * 46f);
                return (p, new Vector3(0f, 9f, 0f));
            });

            // Let the AI build up a bit (fast) so the bases have buildings, then show them
            Speed(4f);
            yield return WaitGame(70f);
            Speed(1f);

            // ---- 03 Base orbit: nomad town hall + yurts ----
            th = TownHallOf(0);
            yield return Shot("03_base_orbit", 7f, t => Orbit(th, 34f, 17f, -30f + 70f * Ease(t), 2.5f));

            // ---- 04 Gameplay with HUD (the player's view) ----
            SetCleanFrame(false);
            yield return Shot("04_hud_gameplay", 6f, t =>
            {
                Vector3 target = TownHallOf(0) + new Vector3(Mathf.Lerp(-6f, 6f, t), 0f, 4f);
                return (target + new Vector3(0f, 62f, -42f), target);
            });
            SetCleanFrame(true);

            // ---- 14 Second clan's base (another team) ----
            Vector3 th2b = TownHallOf(2);
            yield return Shot("14_base_two", 6f, t => Orbit(th2b, 30f, 13f, 150f + 60f * Ease(t), 3f));

            // ---- 05 Army on the move (lock onto one group so the camera never jumps) ----
            LockGroup(-1);
            yield return Shot("05_army_march", 7f, t =>
            {
                Vector3 c = Smooth(FollowGroup(out Vector3 heading), 0.08f);
                Vector3 back = heading.sqrMagnitude > 0.01f ? -heading.normalized : Vector3.back;
                Vector3 side = Vector3.Cross(Vector3.up, back);
                Vector3 p = c + back * Mathf.Lerp(22f, 15f, t) + side * 8f + Vector3.up * Mathf.Lerp(12f, 8f, t);
                return (p, c + Vector3.up * 1.5f);
            });

            // ---- 15 Another clan on the move (side tracking shot) ----
            LockGroup(_lockTeam);
            yield return Shot("15_army_side", 6f, t =>
            {
                Vector3 c = Smooth(FollowGroup(out Vector3 heading), 0.08f);
                Vector3 f = heading.sqrMagnitude > 0.01f ? heading.normalized : Vector3.forward;
                Vector3 side = Vector3.Cross(Vector3.up, f);
                Vector3 p = c + side * 14f + f * Mathf.Lerp(-6f, 6f, t) + Vector3.up * 5f;
                return (p, c + Vector3.up * 1.2f);
            });

            // ---- 06 Muffalo migration (force the event during a temperate phase) ----
            ForcePhase(mm, ClimatePhase.Temperate, -1);
            yield return WaitGame(1.5f);
            ForceMuffalo(mm);
            yield return WaitUntilReal(() => NetworkSubEventActor.ActiveInstance != null
                                             && NetworkSubEventActor.ActiveInstance.Type == SubEventType.MuffaloMigration, 25f);
            yield return WaitGame(2f);
            yield return Shot("06_muffalo_herd", 7f, t =>
            {
                Transform herd = NetworkSubEventActor.ActiveInstance != null ? NetworkSubEventActor.ActiveInstance.transform : null;
                Vector3 c = Smooth(herd != null ? herd.position : Vector3.zero, 0.1f);
                Vector3 f = herd != null ? herd.forward : Vector3.forward;
                Vector3 side = Vector3.Cross(Vector3.up, f).normalized;
                Vector3 p = c + side * Mathf.Lerp(22f, 16f, t) + f * Mathf.Lerp(12f, -2f, t) + Vector3.up * 8f;
                return (p, c + Vector3.up * 1.6f);
            });
            yield return Shot("16_muffalo_high", 6f, t =>
            {
                Transform herd = NetworkSubEventActor.ActiveInstance != null ? NetworkSubEventActor.ActiveInstance.transform : null;
                Vector3 c = Smooth(herd != null ? herd.position : Vector3.zero, 0.1f);
                return Orbit(c, Mathf.Lerp(30f, 24f, t), Mathf.Lerp(26f, 18f, t), 300f + 40f * t, 1f);
            });

            // ---- 07 Battle (fast-forward until two armies clash) ----
            Speed(4f);
            yield return WaitUntilReal(() => BattleScore(out _) >= 7, 150f);
            Speed(1f);
            BattleScore(out _battleSpot);
            yield return Shot("07_battle_orbit", 8f, t =>
                Orbit(Smooth(FollowBattle(), 0.05f), Mathf.Lerp(24f, 17f, t), Mathf.Lerp(11f, 7f, t), 20f + 55f * t, 1.2f));
            yield return Shot("08_battle_close", 6f, t =>
                Orbit(Smooth(FollowBattle(), 0.05f), 12f, 4.5f, 200f - 25f * t, 1.4f));
            yield return Shot("17_battle_high", 6f, t =>
                Orbit(Smooth(FollowBattle(), 0.05f), 20f, Mathf.Lerp(16f, 30f, Ease(t)), 110f + 30f * t, 0.5f));

            // ---- second clash somewhere else ----
            Speed(4f);
            Vector3 first = _battleSpot;
            yield return WaitUntilReal(() => BattleScore(out Vector3 s2) >= 6 && (s2 - first).sqrMagnitude > 40f * 40f, 90f);
            Speed(1f);
            BattleScore(out _battleSpot);
            yield return Shot("18_battle_two", 6f, t =>
                Orbit(Smooth(FollowBattle(), 0.05f), Mathf.Lerp(18f, 13f, t), 6f, 330f - 50f * t, 1.2f));
            yield return Shot("19_battle_low", 5f, t =>
                Orbit(Smooth(FollowBattle(), 0.05f), 9f, 3f, 60f + 30f * t, 1.3f));

            // ---- 09 Drought: dry riverbed ----
            ForcePhase(mm, ClimatePhase.Drought, -1);
            yield return WaitGame(6f);
            yield return Shot("09_drought_river", 6f, t =>
            {
                float z = Mathf.Lerp(-150f, -70f, Ease(t));
                return (new Vector3(-34f, 34f, z - 30f), new Vector3(0f, 0f, z + 25f));
            });

            // ---- 10 Winter freeze ----
            ForcePhase(mm, ClimatePhase.WinterFreeze, -1);
            yield return WaitGame(6f);
            yield return Shot("10_winter_freeze", 6f, t => Orbit(Vector3.zero, 70f, Mathf.Lerp(52f, 44f, t), 120f + 25f * t, 0f));

            // ---- 11 Flood: watch the sea swallow the valleys (slow-motion so the rise reads) ----
            ForcePhase(mm, ClimatePhase.Temperate, 0);
            yield return WaitGame(4f);
            Vector3 valley = th + (Vector3.zero - th).normalized * 40f;
            Speed(0.5f);
            ForcePhase(mm, ClimatePhase.Flood, 0);
            yield return Shot("11_flood_rise", 9f, t =>
            {
                Vector3 p = valley + new Vector3(0f, Mathf.Lerp(26f, 40f, t), 0f) + (valley - Vector3.zero).normalized * Mathf.Lerp(30f, 44f, t);
                return (p, valley);
            });
            Vector3 valley2 = TownHallOf(2) + (Vector3.zero - TownHallOf(2)).normalized * 40f;
            yield return Shot("20_flood_two", 6f, t =>
                Orbit(valley2, Mathf.Lerp(40f, 34f, t), Mathf.Lerp(18f, 26f, t), 200f + 30f * t, 0f));
            Speed(1f);

            // ---- 12 The last flood: only the crown remains ----
            ForcePhase(mm, ClimatePhase.Temperate, 2);
            yield return WaitGame(4f);
            Speed(0.5f);
            ForcePhase(mm, ClimatePhase.Flood, 3);
            yield return Shot("12_final_flood", 10f, t =>
            {
                float e = Ease(t);
                Vector3 p = new Vector3(Mathf.Lerp(30f, 0f, e), Mathf.Lerp(26f, 150f, e), Mathf.Lerp(-48f, -150f, e));
                return (p, new Vector3(0f, 8f, 0f));
            });
            Speed(1f);

            // ---- 13 Logo plate background: calm high view of the crown above the sea ----
            yield return Shot("13_crown_end", 7f, t => Orbit(Vector3.zero, 95f, 70f, 250f + 20f * t, 4f));

            Log("Tüm çekimler bitti.");
            if (_rtsCamController != null) _rtsCamController.enabled = true;
            SetCleanFrame(false);
            NomaraTrailerBridge.Finished?.Invoke();
        }

        // =====================================================================
        // SHOTS
        // =====================================================================
        private IEnumerator Shot(string name, float seconds, Func<float, (Vector3 pos, Vector3 look)> path)
        {
            int frames = Mathf.RoundToInt(seconds * Fps);
            _pullDist = -1f;
            _smoothInit = false;
            // pre-roll: place the camera before recording so frame 0 is already framed
            Place(path(0f));
            yield return null;
            Log($"Çekim: {name} ({seconds:F1} sn)");
            NomaraTrailerBridge.StartShot?.Invoke(name);
            yield return null; // recorder starts capturing on the next frame
            for (int f = 0; f <= frames; f++)
            {
                Place(path(f / (float)frames));
                if (_cleanFrame) SweepLabels();
                yield return null;
            }
            NomaraTrailerBridge.StopShot?.Invoke();
            yield return null;
        }

        private Vector3 _lastLook;
        private void Place((Vector3 pos, Vector3 look) pl)
        {
            if (_cam == null) return;
            if (_rtsCamController != null && _rtsCamController.enabled) _rtsCamController.enabled = false;
            pl.pos = SafePosition(pl.pos, pl.look);
            _cam.transform.position = pl.pos;
            Vector3 d = pl.look - pl.pos;
            if (d.sqrMagnitude > 0.001f) _cam.transform.rotation = Quaternion.LookRotation(d.normalized, Vector3.up);
            _lastLook = pl.look;
        }

        private float _pullDist = -1f;

        // ---- smoothing + locked tracking so follow shots never jump between groups ----
        private Vector3 _smooth; private bool _smoothInit;
        private Vector3 Smooth(Vector3 target, float k)
        {
            if (!_smoothInit) { _smooth = target; _smoothInit = true; }
            _smooth = Vector3.Lerp(_smooth, target, k);
            return _smooth;
        }

        private int _lockTeam = -1;
        private Vector3 _lockCenter, _lockPrev, _lockHeading = Vector3.forward;
        private void LockGroup(int excludeTeam)
        {
            NetworkUnit best = null; int bestN = 0;
            List<NetworkUnit> all = NetworkUnit.AllUnits;
            foreach (NetworkUnit u in all)
            {
                if (u == null || u.OwnerTeamId.Value == excludeTeam) continue;
                int n = 0;
                foreach (NetworkUnit o in all)
                    if (o != null && o.OwnerTeamId.Value == u.OwnerTeamId.Value && (o.transform.position - u.transform.position).sqrMagnitude < 144f) n++;
                if (n > bestN) { bestN = n; best = u; }
            }
            if (best == null) { _lockTeam = -1; _lockCenter = TownHallOf(0); }
            else { _lockTeam = best.OwnerTeamId.Value; _lockCenter = best.transform.position; _lockHeading = best.transform.forward; }
            _lockPrev = _lockCenter;
        }

        private Vector3 FollowGroup(out Vector3 heading)
        {
            Vector3 sum = Vector3.zero; int n = 0;
            foreach (NetworkUnit u in NetworkUnit.AllUnits)
                if (u != null && u.OwnerTeamId.Value == _lockTeam && (u.transform.position - _lockCenter).sqrMagnitude < 196f)
                { sum += u.transform.position; n++; }
            if (n > 0) _lockCenter = sum / n;
            Vector3 d = _lockCenter - _lockPrev; d.y = 0f;
            if (d.sqrMagnitude > 0.0004f) _lockHeading = Vector3.Slerp(_lockHeading, d.normalized, 0.05f);
            _lockPrev = _lockCenter;
            heading = _lockHeading;
            return _lockCenter;
        }

        private Vector3 _battleSpot;
        private Vector3 FollowBattle()
        {
            Vector3 sum = Vector3.zero; int n = 0;
            foreach (NetworkUnit u in NetworkUnit.AllUnits)
                if (u != null && (u.transform.position - _battleSpot).sqrMagnitude < 256f) { sum += u.transform.position; n++; }
            if (n > 0) _battleSpot = Vector3.Lerp(_battleSpot, sum / n, 0.1f);
            return _battleSpot;
        }

        /// <summary>Keeps the camera above the ground and, when a hill or cliff stands between it and the
        /// target, cranes it up just enough to see over it (eased, so the move stays smooth). The camera is never
        /// pulled toward the target, so wide shots keep their framing.</summary>
        private Vector3 SafePosition(Vector3 pos, Vector3 look)
        {
            Terrain terrain = Terrain.activeTerrain;
            if (terrain == null) return pos;
            float ty = terrain.transform.position.y;
            float need = terrain.SampleHeight(pos) + ty + 3.5f;
            for (int i = 4; i <= 16; i++)
            {
                float f = i / 16f;                       // 0.25 .. 1 of the way from target to camera
                Vector3 q = Vector3.Lerp(look, pos, f);
                float clear = terrain.SampleHeight(q) + ty + 1.5f;
                float camY = look.y + (clear - look.y) / f; // camera height that keeps the sight line above q
                if (camY > need) need = camY;
            }
            need = Mathf.Min(need, pos.y + 25f);
            float lift = Mathf.Max(0f, need - pos.y);
            if (_pullDist < 0f) _pullDist = lift;
            _pullDist = lift > _pullDist ? lift : Mathf.Lerp(_pullDist, lift, 0.06f);
            pos.y += _pullDist;
            return pos;
        }

        private static (Vector3, Vector3) Orbit(Vector3 c, float radius, float height, float angleDeg, float lookUp)
        {
            float a = angleDeg * Mathf.Deg2Rad;
            return (c + new Vector3(Mathf.Cos(a) * radius, height, Mathf.Sin(a) * radius), c + Vector3.up * lookUp);
        }

        private static float Ease(float t) => t * t * (3f - 2f * t);

        // =====================================================================
        // WORLD QUERIES
        // =====================================================================
        private static Vector3 TownHallOf(int team)
        {
            Vector3 any = Vector3.zero;
            foreach (NetworkBuilding b in NetworkBuilding.AllBuildings)
            {
                if (b == null || b.BType != BuildingType.TownHall) continue;
                any = b.transform.position;
                if (b.OwnerTeamId.Value == team) return b.transform.position;
            }
            return any;
        }

        private static Vector3 LargestGroupCenter(out Vector3 heading)
        {
            heading = Vector3.forward;
            NetworkUnit best = null; int bestN = 0;
            List<NetworkUnit> all = NetworkUnit.AllUnits;
            for (int i = 0; i < all.Count; i++)
            {
                NetworkUnit u = all[i];
                if (u == null) continue;
                int n = 0;
                for (int k = 0; k < all.Count; k++)
                    if (all[k] != null && all[k].OwnerTeamId.Value == u.OwnerTeamId.Value &&
                        (all[k].transform.position - u.transform.position).sqrMagnitude < 144f) n++;
                if (n > bestN) { bestN = n; best = u; }
            }
            if (best == null) return TownHallOf(0);
            Vector3 sum = Vector3.zero; int cnt = 0;
            for (int k = 0; k < all.Count; k++)
                if (all[k] != null && all[k].OwnerTeamId.Value == best.OwnerTeamId.Value &&
                    (all[k].transform.position - best.transform.position).sqrMagnitude < 144f)
                { sum += all[k].transform.position; cnt++; }
            heading = best.transform.forward;
            return sum / Mathf.Max(1, cnt);
        }

        /// <summary>Number of enemy pairs fighting near the hottest spot; outputs that spot.</summary>
        private static int BattleScore(out Vector3 spot)
        {
            spot = Vector3.zero;
            int best = 0;
            List<NetworkUnit> all = NetworkUnit.AllUnits;
            for (int i = 0; i < all.Count; i++)
            {
                NetworkUnit u = all[i];
                if (u == null) continue;
                int enemies = 0, friends = 0;
                Vector3 sum = Vector3.zero;
                for (int k = 0; k < all.Count; k++)
                {
                    NetworkUnit o = all[k];
                    if (o == null || (o.transform.position - u.transform.position).sqrMagnitude > 16f * 16f) continue;
                    if (TeamRelations.AreEnemies(u.OwnerTeamId.Value, o.OwnerTeamId.Value)) enemies++; else friends++;
                    sum += o.transform.position;
                }
                int score = Mathf.Min(enemies, friends) * 2 + Mathf.Max(enemies, friends) / 2;
                if (enemies >= 2 && score > best) { best = score; spot = sum / Mathf.Max(1, enemies + friends); }
            }
            return best;
        }

        // =====================================================================
        // GAME CONTROL
        // =====================================================================
        private static void Speed(float s)
        {
            if (RTSMatchManager.Instance != null) RTSMatchManager.Instance.ServerSetGameSpeed(s);
        }

        private void ForcePhase(RTSMatchManager mm, ClimatePhase phase, int waterTier)
        {
            NetClimateState c = mm.ClimateNet.Value;
            c.NextPhase = (int)phase;
            c.PhaseTimeRemaining = 0.01f;
            if (waterTier >= 0) c.PermanentWaterTier = waterTier;
            mm.ClimateNet.Value = c;
            Log($"İklim: {phase} (su seviyesi {waterTier})");
        }

        private void ForceMuffalo(RTSMatchManager mm)
        {
            if (NetworkSubEventActor.ActiveInstance != null && NetworkSubEventActor.ActiveInstance.IsSpawned)
                NetworkSubEventActor.ActiveInstance.NetworkObject.Despawn(true);
            NetClimateState c = mm.ClimateNet.Value;
            c.ActiveSubEvent = (int)SubEventType.None;
            mm.ClimateNet.Value = c;
            FieldInfo f = typeof(RTSMatchManager).GetField("_subEventCooldown", BindingFlags.Instance | BindingFlags.NonPublic);
            if (f != null) f.SetValue(mm, 0f);
            StartCoroutine(SkipSubEventWarning(mm));
        }

        private IEnumerator SkipSubEventWarning(RTSMatchManager mm)
        {
            yield return WaitUntilReal(() => mm.ClimateNet.Value.ActiveSubEvent != (int)SubEventType.None, 10f);
            NetClimateState c = mm.ClimateNet.Value;
            if (c.SubEventIsWarning) { c.SubEventTimer = 0.01f; mm.ClimateNet.Value = c; }
        }

        private void InvokeStartWatchAI()
        {
            MethodInfo m = typeof(MainMenuUI).GetMethod("StartLocal", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (m == null) { Fail("MainMenuUI.StartLocal bulunamadı."); return; }
            Type modeType = m.GetParameters()[0].ParameterType;
            m.Invoke(MainMenuUI.Instance, new[] { Enum.Parse(modeType, "WatchAI") });
        }

        private static void InvokePrivate(object target, string method)
        {
            MethodInfo m = target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            m?.Invoke(target, null);
        }

        // =====================================================================
        // CLEAN FRAME (no HUD, no floating labels) for cinematic shots
        // =====================================================================
        private void SetCleanFrame(bool clean)
        {
            _cleanFrame = clean;
            if (clean)
            {
                foreach (Canvas cv in FindObjectsByType<Canvas>(FindObjectsSortMode.None))
                    if (cv.isRootCanvas && cv.renderMode != RenderMode.WorldSpace && cv.enabled && cv.gameObject.name != "NOMARA_Keep")
                    { cv.enabled = false; _hiddenCanvases.Add(cv); }
                SweepLabels();
            }
            else
            {
                foreach (Canvas cv in _hiddenCanvases) if (cv != null) cv.enabled = true;
                _hiddenCanvases.Clear();
                foreach (TextMesh tm in FindObjectsByType<TextMesh>(FindObjectsSortMode.None))
                {
                    MeshRenderer r = tm.GetComponent<MeshRenderer>();
                    if (r != null) r.enabled = true;
                }
            }
        }

        private void SweepLabels()
        {
            foreach (TextMesh tm in FindObjectsByType<TextMesh>(FindObjectsSortMode.None))
            {
                MeshRenderer r = tm.GetComponent<MeshRenderer>();
                if (r != null && r.enabled) r.enabled = false;
            }
            // also hide newly created overlay canvases (toasts, banners)
            foreach (Canvas cv in FindObjectsByType<Canvas>(FindObjectsSortMode.None))
                if (cv.isRootCanvas && cv.renderMode != RenderMode.WorldSpace && cv.enabled)
                { cv.enabled = false; _hiddenCanvases.Add(cv); }
        }

        private void PrepareWorldForFilming()
        {
            // The ocean is a finite slab; seen from the cinematic heights its edge shows the grey skybox ground.
            // Make it much larger and let the distance fog + a fog-coloured skybox ground hide the horizon line.
            foreach (Renderer r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
                if (r != null && r.gameObject.name == "RisingIslandOcean")
                {
                    Vector3 s = r.transform.localScale;
                    r.transform.localScale = new Vector3(s.x * 12f, s.y, s.z * 12f);
                }
            if (_cam != null) _cam.farClipPlane = Mathf.Max(_cam.farClipPlane, 4000f);
            if (BattleVFX.Instance != null) BattleVFX.Instance.ShowBattleMarkers = false;
            TacticalVisualDirector tvd = FindFirstObjectByType<TacticalVisualDirector>();
            if (tvd != null) tvd.enabled = false;
        }

        // Overlays (labels, order lines, rings, badges...) are re-enabled by their own scripts every frame,
        // so they are hidden right before the camera renders and restored right after.
        private static readonly string[] OverlayNameKeys =
            { "ring", "disc", "badge", "beacon", "label", "floattext", "shieldwallarc", "aura", "placementpreview", "radar" };
        private readonly Dictionary<int, bool> _overlayCache = new Dictionary<int, bool>();
        private readonly List<Renderer> _hiddenThisFrame = new List<Renderer>();

        private bool IsOverlay(Renderer r)
        {
            int id = r.GetInstanceID();
            if (_overlayCache.TryGetValue(id, out bool v)) return v;
            v = false;
            if (r is LineRenderer) v = r.gameObject.name != "SlashArc";
            else if (r.GetComponent<TextMesh>() != null) v = true;
            else
            {
                for (Transform t = r.transform; t != null && !v; t = t.parent)
                {
                    string n = t.name.ToLowerInvariant();
                    for (int k = 0; k < OverlayNameKeys.Length; k++)
                        if (n.Contains(OverlayNameKeys[k])) { v = true; break; }
                    if (t.GetComponent<NetworkUnit>() != null || t.GetComponent<NetworkBuilding>() != null) break;
                }
            }
            _overlayCache[id] = v;
            return v;
        }

        private void OnBeginCamera(ScriptableRenderContext ctx, Camera cam)
        {
            if (cam != _cam || !_cleanFrame) return;
            if (RenderSettings.skybox != null && RenderSettings.skybox.HasProperty("_GroundColor"))
                RenderSettings.skybox.SetColor("_GroundColor", RenderSettings.fogColor);
            _hiddenThisFrame.Clear();
            foreach (Renderer r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
                if (r != null && r.enabled && IsOverlay(r)) { r.enabled = false; _hiddenThisFrame.Add(r); }
        }

        private void OnEndCamera(ScriptableRenderContext ctx, Camera cam)
        {
            if (cam != _cam) return;
            RestoreOverlays();
        }

        private void RestoreOverlays()
        {
            for (int i = 0; i < _hiddenThisFrame.Count; i++)
                if (_hiddenThisFrame[i] != null) _hiddenThisFrame[i].enabled = true;
            _hiddenThisFrame.Clear();
        }

        // =====================================================================
        // WAIT HELPERS (real time: game speed changes would distort scaled waits)
        // =====================================================================
        private static IEnumerator WaitReal(float s)
        {
            float end = Time.realtimeSinceStartup + s;
            while (Time.realtimeSinceStartup < end) yield return null;
        }

        private static IEnumerator WaitGame(float s)
        {
            float t = 0f;
            while (t < s) { t += Time.deltaTime; yield return null; }
        }

        private static IEnumerator WaitUntilReal(Func<bool> cond, float timeout)
        {
            float end = Time.realtimeSinceStartup + timeout;
            while (Time.realtimeSinceStartup < end)
            {
                bool ok;
                try { ok = cond(); } catch { ok = false; }
                if (ok) yield break;
                yield return null;
            }
        }

        private void Fail(string msg)
        {
            Debug.LogError("[NOMARA Trailer] " + msg);
            NomaraTrailerBridge.Finished?.Invoke();
        }
    }

    /// <summary>Hooks the editor-side recorder into the runtime director.</summary>
    public static class NomaraTrailerBridge
    {
        public static Action<string> StartShot;
        public static Action StopShot;
        public static Action Finished;
    }
}
#endif
