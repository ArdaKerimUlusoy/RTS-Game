using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;
using RTS.Simulation;

namespace RTS.Gameplay
{
    /// <summary>
    /// Resolution-independent 1920x1080 uGUI HUD & Spectator Broadcast Overlay:
    /// - Zero overlapping panels at any Editor Game View size
    /// - Zero messy world-space floating text spam
    /// - Northgard-style Top-Center Season Capsule + 45s Crisis Warning + Sub-Event Jump Pill
    /// - Left Broadcast Cards for watching all 4 AI Archetypes (Resources, Pop, Live Intent, Focus Camp / Focus Scout)
    /// - Top-Right Sim Speed (1x/2x/4x), Tactical Vectors Toggle, and Monte Carlo Modal
    /// </summary>
    public class NorthgardHUD : MonoBehaviour
    {
        private Font _font;
        private Canvas _canvas;

        // Lobby UI
        private GameObject _lobbyRoot;
        private InputField _ipInput;
        private InputField _portInput;
        private InputField _seedInput;

        // Top-Center Northgard Timeline Capsule
        private GameObject _inGameRoot;
        private Image _seasonHeaderBg;
        private Text _seasonTitleText;
        private RectTransform _seasonProgressFill;
        private Image _warningBannerBg;
        private Text _warningBannerText;
        private GameObject _subEventPill;
        private Text _subEventText;

        // Left 4-Team Broadcast Cards
        private class TeamCardUI
        {
            public Image Bg;
            public Text HeaderText;
            public Text StatsText;
            public Text ArmyText;
            public Text IntentText;
        }
        private readonly TeamCardUI[] _teamCards = new TeamCardUI[4];

        // Top-Right Controls
        private Text _vectorsBtnText;

        // Bottom Human Command Deck (hidden in 4-AI Spectate mode for unobstructed viewing!)
        private GameObject _humanDeckRoot;
        private Text _modeStatusText;

        // Victory & Monte Carlo Modals
        private GameObject _victoryBanner;
        private Text _victoryText;
        private GameObject _mcModal;
        private Text _mcReportText;

        // Drag Selection Box on Canvas
        private RectTransform _selectionBoxRect;

        private void Start()
        {
            BuildCanvasHierarchy();
        }

        private void BuildCanvasHierarchy()
        {
            _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

            if (FindFirstObjectByType<EventSystem>() == null)
            {
                GameObject es = new GameObject("EventSystem");
                es.AddComponent<EventSystem>();
                es.AddComponent<InputSystemUIInputModule>();
            }

            GameObject canvasGo = new GameObject("RTS_NorthgardCanvas");
            canvasGo.transform.SetParent(transform, false);
            _canvas = canvasGo.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 20;

            CanvasScaler scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            canvasGo.AddComponent<GraphicRaycaster>();

            // Selection Box overlay
            GameObject selGo = CreatePanel("DragSelectionBox", canvasGo.transform, new Color(0.25f, 0.75f, 1f, 0.22f));
            _selectionBoxRect = selGo.GetComponent<RectTransform>();
            _selectionBoxRect.anchorMin = Vector2.zero;
            _selectionBoxRect.anchorMax = Vector2.zero;
            _selectionBoxRect.pivot = Vector2.zero;
            selGo.GetComponent<Image>().raycastTarget = false;
            selGo.SetActive(false);

            BuildLobbyModal(canvasGo.transform);
            BuildInGameHUD(canvasGo.transform);
            BuildMonteCarloModal(canvasGo.transform);
        }

        private void BuildLobbyModal(Transform parent)
        {
            _lobbyRoot = CreatePanel("LobbyCard", parent, new Color(0.07f, 0.09f, 0.13f, 0.95f));
            SetRect(_lobbyRoot, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(640f, 470f));

            CreateLabel(_lobbyRoot.transform, "IKLIMIN SEKILLENDIRDIGI DUNYA", 24, FontStyle.Bold, TextAnchor.MiddleCenter,
                new Vector2(0f, 185f), new Vector2(580f, 38f), new Color(0.96f, 0.90f, 0.72f));
            CreateLabel(_lobbyRoot.transform, "Nomadic Island Dynamic RTS  •  NGO Netcode  •  4 AI Archetypes", 15, FontStyle.Normal, TextAnchor.MiddleCenter,
                new Vector2(0f, 150f), new Vector2(580f, 26f), new Color(0.70f, 0.78f, 0.86f));

            // Seed & Network Inputs Row
            CreateLabel(_lobbyRoot.transform, "Map Seed:", 14, FontStyle.Bold, TextAnchor.MiddleRight, new Vector2(-215f, 98f), new Vector2(100f, 32f), Color.white);
            _seedInput = CreateInput(_lobbyRoot.transform, "2026", new Vector2(-105f, 98f), new Vector2(100f, 32f));

            CreateLabel(_lobbyRoot.transform, "IP / Port:", 14, FontStyle.Bold, TextAnchor.MiddleRight, new Vector2(5f, 98f), new Vector2(85f, 32f), Color.white);
            _ipInput = CreateInput(_lobbyRoot.transform, "127.0.0.1", new Vector2(118f, 98f), new Vector2(125f, 32f));
            _portInput = CreateInput(_lobbyRoot.transform, "7777", new Vector2(228f, 98f), new Vector2(75f, 32f));

            // Highlighted Primary Button: Watch 4 AI Archetypes Compete!
            CreateButton(_lobbyRoot.transform, "▶  WATCH 4 AI ARCHETYPES COMPETE LIVE", new Vector2(0f, 28f), new Vector2(540f, 54f),
                new Color(0.18f, 0.52f, 0.34f, 1f), 17, () =>
                {
                    ApplyLobbySettings();
                    if (RTSMatchManager.Instance != null) RTSMatchManager.Instance.SpectateAllAI = true;
                    NetworkManager.Singleton.StartHost();
                });

            CreateButton(_lobbyRoot.transform, "PLAY AS HOST (You vs 3 AI Archetypes + Open to Clients)", new Vector2(0f, -38f), new Vector2(540f, 46f),
                new Color(0.18f, 0.38f, 0.62f, 1f), 15, () =>
                {
                    ApplyLobbySettings();
                    if (RTSMatchManager.Instance != null) RTSMatchManager.Instance.SpectateAllAI = false;
                    NetworkManager.Singleton.StartHost();
                });

            CreateButton(_lobbyRoot.transform, "JOIN MULTIPLAYER MATCH AS CLIENT", new Vector2(0f, -94f), new Vector2(540f, 42f),
                new Color(0.22f, 0.26f, 0.34f, 1f), 14, () =>
                {
                    ApplyLobbySettings();
                    NetworkManager.Singleton.StartClient();
                });

            CreateButton(_lobbyRoot.transform, "RUN 400-MATCH MONTE CARLO BALANCE BENCHMARK", new Vector2(0f, -155f), new Vector2(540f, 40f),
                new Color(0.42f, 0.30f, 0.16f, 1f), 14, () =>
                {
                    int seed = int.TryParse(_seedInput.text, out int s) ? s : 2026;
                    var sum = MonteCarloRunner.RunBatch(400, seed);
                    _mcReportText.text = sum.FormatReport();
                    _mcModal.SetActive(true);
                });
        }

        private void BuildInGameHUD(Transform parent)
        {
            _inGameRoot = new GameObject("InGameHUD");
            RectTransform rt = _inGameRoot.AddComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            _inGameRoot.SetActive(false);

            // --- 1. TOP-CENTER NORTHGARD SEASON & TIMELINE CAPSULE ---
            GameObject topCapsule = CreatePanel("NorthgardTimelineCapsule", _inGameRoot.transform, new Color(0.06f, 0.08f, 0.11f, 0.92f));
            SetRect(topCapsule, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -12f), new Vector2(620f, 92f));

            GameObject seasonPill = CreatePanel("SeasonHeaderPill", topCapsule.transform, new Color(0.22f, 0.48f, 0.30f, 1f));
            SetRect(seasonPill, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -8f), new Vector2(596f, 34f));
            _seasonHeaderBg = seasonPill.GetComponent<Image>();
            _seasonTitleText = CreateLabel(seasonPill.transform, "ILIMAN / TEMPERATE", 16, FontStyle.Bold, TextAnchor.MiddleCenter, Vector2.zero, new Vector2(580f, 32f), Color.white);

            // Progress Track
            GameObject track = CreatePanel("ProgressTrack", topCapsule.transform, new Color(0.16f, 0.19f, 0.24f, 1f));
            SetRect(track, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -46f), new Vector2(596f, 10f));

            GameObject fill = CreatePanel("ProgressFill", track.transform, new Color(0.96f, 0.80f, 0.26f, 1f));
            _seasonProgressFill = fill.GetComponent<RectTransform>();
            _seasonProgressFill.anchorMin = new Vector2(0f, 0f);
            _seasonProgressFill.anchorMax = new Vector2(0f, 1f);
            _seasonProgressFill.pivot = new Vector2(0f, 0.5f);
            _seasonProgressFill.anchoredPosition = Vector2.zero;
            _seasonProgressFill.sizeDelta = new Vector2(200f, 0f);

            // Forecast / 45s Crisis Early Warning Strip
            GameObject warnPill = CreatePanel("WarningStrip", topCapsule.transform, new Color(0.14f, 0.17f, 0.22f, 0.95f));
            SetRect(warnPill, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 6f), new Vector2(596f, 26f));
            _warningBannerBg = warnPill.GetComponent<Image>();
            _warningBannerText = CreateLabel(warnPill.transform, "Next Forecast: Drought", 13, FontStyle.Bold, TextAnchor.MiddleCenter, Vector2.zero, new Vector2(580f, 24f), new Color(0.95f, 0.90f, 0.72f));

            // Sub-Event Alert Pill (Muffalo Migration / Caravan / Driftwood)
            _subEventPill = CreatePanel("SubEventAlertPill", _inGameRoot.transform, new Color(0.14f, 0.34f, 0.22f, 0.94f));
            SetRect(_subEventPill, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -110f), new Vector2(560f, 38f));
            _subEventText = CreateLabel(_subEventPill.transform, "MUFFALO MIGRATION", 14, FontStyle.Bold, TextAnchor.MiddleLeft, new Vector2(-52f, 0f), new Vector2(420f, 32f), new Color(1f, 0.94f, 0.68f));
            CreateButton(_subEventPill.transform, "Git", new Vector2(224f, 0f), new Vector2(92f, 28f), new Color(0.28f, 0.58f, 0.36f, 1f), 13, () =>
            {
                if (RTSCameraController.Instance != null && RTSMatchManager.Instance != null)
                    RTSCameraController.Instance.FocusWorldPoint(RTSMatchManager.Instance.ClimateNet.Value.SubEventWorldPos);
            });
            _subEventPill.SetActive(false);

            // --- 2. TOP-LEFT 4-ARCHETYPE BROADCAST CARDS ---
            for (int i = 0; i < 4; i++)
            {
                int teamIdx = i;
                Color tCol = RTSTeamColors.GetColor(i);
                GameObject card = CreatePanel($"TeamCard_{i}", _inGameRoot.transform, new Color(0.06f, 0.08f, 0.11f, 0.88f));
                SetRect(card, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(14f, -12f - i * 112f), new Vector2(356f, 104f));

                // Left Team Color Accent Stripe
                GameObject stripe = CreatePanel("TeamStripe", card.transform, tCol);
                SetRect(stripe, new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(0f, 0.5f), Vector2.zero, new Vector2(7f, 0f));

                Text header = CreateLabel(card.transform, $"T{i + 1} Warlord", 13, FontStyle.Bold, TextAnchor.MiddleLeft,
                    new Vector2(-46f, 36f), new Vector2(244f, 22f), Color.Lerp(tCol, Color.white, 0.35f));
                header.supportRichText = true;

                Text stats = CreateLabel(card.transform, "", 12, FontStyle.Normal, TextAnchor.MiddleLeft,
                    new Vector2(4f, 13f), new Vector2(336f, 20f), new Color(0.88f, 0.91f, 0.94f));
                stats.supportRichText = true;
                stats.horizontalOverflow = HorizontalWrapMode.Overflow;

                Text army = CreateLabel(card.transform, "", 12, FontStyle.Normal, TextAnchor.MiddleLeft,
                    new Vector2(4f, -10f), new Vector2(336f, 20f), new Color(0.88f, 0.91f, 0.94f));
                army.supportRichText = true;
                army.horizontalOverflow = HorizontalWrapMode.Overflow;

                Text intent = CreateLabel(card.transform, "", 12, FontStyle.Italic, TextAnchor.MiddleLeft,
                    new Vector2(4f, -33f), new Vector2(336f, 20f), new Color(0.62f, 0.88f, 0.98f));
                intent.supportRichText = true;
                intent.horizontalOverflow = HorizontalWrapMode.Overflow;

                // Quick Camera Jump Buttons: [Camp] & [Scout]
                CreateButton(card.transform, "Kamp", new Vector2(104f, 36f), new Vector2(54f, 22f), new Color(0.18f, 0.22f, 0.28f, 1f), 11, () =>
                {
                    NetworkBuilding th = RTSPlayerController.FindTeamTownHall(teamIdx);
                    if (th != null && RTSCameraController.Instance != null)
                        RTSCameraController.Instance.FocusWorldPoint(th.transform.position);
                });

                CreateButton(card.transform, "Ordu", new Vector2(154f, 36f), new Vector2(42f, 22f), new Color(0.16f, 0.32f, 0.38f, 1f), 11, () =>
                {
                    FocusTeamScoutOrArmy(teamIdx);
                });

                _teamCards[i] = new TeamCardUI
                {
                    Bg = card.GetComponent<Image>(),
                    HeaderText = header,
                    StatsText = stats,
                    ArmyText = army,
                    IntentText = intent
                };
            }

            // --- 3. TOP-RIGHT SPEED, TACTICAL VECTORS & MONTE CARLO CAPSULE ---
            GameObject rightBar = CreatePanel("TopRightControls", _inGameRoot.transform, new Color(0.06f, 0.08f, 0.11f, 0.90f));
            SetRect(rightBar, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-14f, -12f), new Vector2(430f, 52f));

            CreateButton(rightBar.transform, "1x", new Vector2(-176f, 0f), new Vector2(52f, 34f), new Color(0.18f, 0.24f, 0.32f, 1f), 13, () => Time.timeScale = 1f);
            CreateButton(rightBar.transform, "2x", new Vector2(-118f, 0f), new Vector2(52f, 34f), new Color(0.18f, 0.24f, 0.32f, 1f), 13, () => Time.timeScale = 2f);
            CreateButton(rightBar.transform, "4x", new Vector2(-60f, 0f), new Vector2(52f, 34f), new Color(0.18f, 0.24f, 0.32f, 1f), 13, () => Time.timeScale = 4f);

            GameObject vecBtn = CreateButton(rightBar.transform, "Vectors: ON", new Vector2(32f, 0f), new Vector2(115f, 34f), new Color(0.16f, 0.42f, 0.34f, 1f), 13, () =>
            {
                if (TacticalVisualDirector.Instance != null)
                {
                    TacticalVisualDirector.Instance.ShowTacticalVectors = !TacticalVisualDirector.Instance.ShowTacticalVectors;
                    _vectorsBtnText.text = TacticalVisualDirector.Instance.ShowTacticalVectors ? "Vectors: ON" : "Vectors: OFF";
                }
            });
            _vectorsBtnText = vecBtn.GetComponentInChildren<Text>();

            CreateButton(rightBar.transform, "Monte Carlo", new Vector2(152f, 0f), new Vector2(108f, 34f), new Color(0.42f, 0.30f, 0.16f, 1f), 13, () =>
            {
                int seed = RTSMatchManager.Instance != null ? RTSMatchManager.Instance.MatchSeed : 2026;
                var sum = MonteCarloRunner.RunBatch(300, seed);
                _mcReportText.text = sum.FormatReport();
                _mcModal.SetActive(true);
            });

            // --- 4. BOTTOM COMMAND BAR (Only visible when playing as Human!) ---
            _humanDeckRoot = CreatePanel("HumanCommandDeck", _inGameRoot.transform, new Color(0.06f, 0.08f, 0.11f, 0.92f));
            SetRect(_humanDeckRoot, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 10f), new Vector2(1180f, 106f));

            _modeStatusText = CreateLabel(_humanDeckRoot.transform, "Left-Drag Select  |  Right-Click Infantry Line Move  |  [Space] Focus Camp",
                13, FontStyle.Normal, TextAnchor.MiddleCenter, new Vector2(0f, 36f), new Vector2(1140f, 22f), new Color(0.76f, 0.86f, 0.94f));

            // Row of clean action buttons
            string[] labels =
            {
                "[Z] Vanguard", "[X] Ranger", "[C] Raider",
                "[1] Yurt +5", "[2] Outpost", "[3] WarCamp", "[4] Hearth", "[5] Tower",
                "[R] Relocate", "[V] Salvage", "Shieldwall+", "Volley+", "Torch+"
            };

            float startX = -530f;
            for (int b = 0; b < labels.Length; b++)
            {
                int idx = b;
                CreateButton(_humanDeckRoot.transform, labels[b], new Vector2(startX + b * 88f, -12f), new Vector2(84f, 44f),
                    new Color(0.16f, 0.22f, 0.30f, 1f), 11, () => TriggerHumanDeckAction(idx));
            }

            // Victory Banner
            _victoryBanner = CreatePanel("VictoryBanner", _inGameRoot.transform, new Color(0.08f, 0.14f, 0.22f, 0.96f));
            SetRect(_victoryBanner, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(640f, 110f));
            _victoryText = CreateLabel(_victoryBanner.transform, "VICTORY!", 22, FontStyle.Bold, TextAnchor.MiddleCenter, Vector2.zero, new Vector2(600f, 90f), new Color(1f, 0.88f, 0.36f));
            _victoryBanner.SetActive(false);
        }

        private void BuildMonteCarloModal(Transform parent)
        {
            _mcModal = CreatePanel("MonteCarloModal", parent, new Color(0.05f, 0.07f, 0.10f, 0.98f));
            SetRect(_mcModal, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(720f, 540f));

            CreateLabel(_mcModal.transform, "MONTE CARLO ECONOMY, INFANTRY LINE & ANTI-SNOWBALL REPORT", 16, FontStyle.Bold, TextAnchor.MiddleCenter,
                new Vector2(0f, 236f), new Vector2(680f, 30f), new Color(0.96f, 0.86f, 0.52f));

            _mcReportText = CreateLabel(_mcModal.transform, "", 14, FontStyle.Normal, TextAnchor.UpperLeft,
                new Vector2(0f, 12f), new Vector2(660f, 390f), new Color(0.88f, 0.94f, 0.90f));

            CreateButton(_mcModal.transform, "Close Report", new Vector2(0f, -228f), new Vector2(220f, 40f),
                new Color(0.24f, 0.32f, 0.42f, 1f), 14, () => _mcModal.SetActive(false));

            _mcModal.SetActive(false);
        }

        private void Update()
        {
            if (_canvas == null) return;

            UpdateDragBoxVisual();

            bool netActive = NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;
            if (_lobbyRoot.activeSelf == netActive)
                _lobbyRoot.SetActive(!netActive);

            bool matchReady = netActive && RTSMatchManager.Instance != null && RTSMatchManager.Instance.IsSpawned;
            if (_inGameRoot.activeSelf != matchReady)
                _inGameRoot.SetActive(matchReady);

            if (!matchReady) return;

            RefreshNorthgardTimeline();
            RefreshTeamCards();
            RefreshHumanDeck();
        }

        private void UpdateDragBoxVisual()
        {
            RTSPlayerController pc = RTSPlayerController.Instance;
            if (pc == null || !pc.IsDraggingSelectionBox || Mouse.current == null)
            {
                if (_selectionBoxRect.gameObject.activeSelf)
                    _selectionBoxRect.gameObject.SetActive(false);
                return;
            }

            Rect guiRect = pc.CurrentSelectionScreenRect;
            float scale = _canvas.scaleFactor > 0.01f ? _canvas.scaleFactor : 1f;
            float bottomY = Screen.height - guiRect.yMax;
            _selectionBoxRect.anchoredPosition = new Vector2(guiRect.xMin / scale, bottomY / scale);
            _selectionBoxRect.sizeDelta = new Vector2(guiRect.width / scale, guiRect.height / scale);
            if (!_selectionBoxRect.gameObject.activeSelf)
                _selectionBoxRect.gameObject.SetActive(true);
        }

        private void RefreshNorthgardTimeline()
        {
            RTSMatchManager mgr = RTSMatchManager.Instance;
            NetClimateState c = mgr.ClimateNet.Value;
            ClimatePhase cur = (ClimatePhase)c.CurrentPhase;
            ClimatePhase next = (ClimatePhase)c.NextPhase;

            _seasonHeaderBg.color = GetPhaseColor(cur);
            _seasonTitleText.text = $"{FormatPhaseTitle(cur)}   •   {c.PhaseTimeRemaining:F0} sn   (Deniz seviyesi {c.PermanentWaterTier}/3)";

            float pct = 1f - Mathf.Clamp01(c.PhaseTimeRemaining / Mathf.Max(1f, c.PhaseDuration));
            _seasonProgressFill.sizeDelta = new Vector2(596f * pct, 0f);

            if (c.EarlyWarningActive)
            {
                float pulse = 0.65f + 0.35f * Mathf.Sin(Time.unscaledTime * 7f);
                _warningBannerBg.color = new Color(0.76f * pulse, 0.18f, 0.12f, 0.96f);
                _warningBannerText.text = $"⚠ {c.PhaseTimeRemaining:F0} SN SONRA KRİZ: {FormatPhaseTitle(next)}";
            }
            else
            {
                _warningBannerBg.color = new Color(0.13f, 0.16f, 0.21f, 0.95f);
                _warningBannerText.text = $"Sıradaki mevsim: {FormatPhaseTitle(next)}";
            }

            SubEventType sub = (SubEventType)c.ActiveSubEvent;
            if (sub != SubEventType.None)
            {
                if (!_subEventPill.activeSelf) _subEventPill.SetActive(true);
                string state = c.SubEventIsWarning ? $"{c.SubEventTimer:F0} sn sonra" : $"AKTİF {c.SubEventTimer:F0} sn";
                _subEventText.text = $"★ {FormatSubEventName(sub)} ({state})";
            }
            else if (_subEventPill.activeSelf)
            {
                _subEventPill.SetActive(false);
            }

            if (c.WinnerPlayerId >= 0)
            {
                if (!_victoryBanner.activeSelf) _victoryBanner.SetActive(true);
                AIArchetype arch = (AIArchetype)mgr.PlayersNet[c.WinnerPlayerId].Archetype;
                _victoryText.text = $"T{c.WinnerPlayerId + 1} ({ArchetypeTr(arch)}) ADAYI FETHETTİ!";
            }
        }

        private float _cardRefreshTimer;

        private static string ArchetypeTr(AIArchetype a)
        {
            switch (a)
            {
                case AIArchetype.Warlord: return "Savaş Lordu";
                case AIArchetype.Outrider: return "Akıncı Beyi";
                case AIArchetype.Highlander: return "Dağlı";
                case AIArchetype.NomadKing: return "Göçebe Han";
                default: return a.ToString();
            }
        }

        private static string IntentTr(AIActionIntent intent)
        {
            switch (intent)
            {
                case AIActionIntent.ScoutingIsland: return "Adayı keşfediyor, kamp yeri arıyor";
                case AIActionIntent.ExpandingNodes: return "Kaynak bölgelerini ele geçiriyor";
                case AIActionIntent.ContestingOasis: return "Ortadaki 2x VAHA için savaşıyor";
                case AIActionIntent.ContestingWinterCoal: return "2x KÖMÜR bölgesi için savaşıyor";
                case AIActionIntent.HoldingBridgeChoke: return "Köprüde kalkan duvarı tutuyor";
                case AIActionIntent.FertileValleyRush: return "2x verimli vadiye koşuyor";
                case AIActionIntent.ChasingSubEvent: return "Bonus olayı (sürü/kervan) kovalıyor";
                case AIActionIntent.EvacuatingFlood: return "Selden kaçıyor, yükseğe taşınıyor";
                case AIActionIntent.RaidingEnemyCamp: return "Düşman kampına baskın yapıyor!";
                case AIActionIntent.PressuringLeader: return "Lidere karşı ortak saldırı";
                case AIActionIntent.DefendingHome: return "Ana Kampı savunuyor";
                case AIActionIntent.RegroupingLine: return "Ordusunu topluyor, hat kuruyor";
                default: return intent.ToString();
            }
        }

        private static string StateTr(TownHallState s)
        {
            switch (s)
            {
                case TownHallState.Deployed: return "Kamp kurulu";
                case TownHallState.Packing: return "Kamp toplanıyor";
                case TownHallState.Mobile: return "Kervan yolda";
                default: return "Kamp kuruluyor";
            }
        }

        private void RefreshTeamCards()
        {
            // Text rebuild is cheap but not free: 5 Hz is plenty for a broadcast card
            _cardRefreshTimer -= Time.unscaledDeltaTime;
            if (_cardRefreshTimer > 0f) return;
            _cardRefreshTimer = 0.2f;

            RTSMatchManager mgr = RTSMatchManager.Instance;
            int myTeam = mgr.GetLocalPlayerTeamId();
            int leader = mgr.EvaluateLeaderId();
            SimBalanceConfig cfg = mgr.Config;
            bool scoutPhase = mgr.CurrentPhase == ClimatePhase.ScoutSetup;

            for (int i = 0; i < 4 && i < mgr.PlayersNet.Count; i++)
            {
                NetPlayerEconomyState p = mgr.PlayersNet[i];
                TeamCardUI ui = _teamCards[i];

                string roleTag = (i == myTeam) ? "SEN" : ArchetypeTr((AIArchetype)p.Archetype);
                NetworkBuilding th = RTSPlayerController.FindTeamTownHall(i);
                string thTag = p.IsEliminated ? "ELENDİ"
                             : th != null ? $"{StateTr(th.CurrentTHState)} {th.Health.Value:F0}HP" : "Kamp yok";
                string crown = (!p.IsEliminated && i == leader && !scoutPhase) ? "  <color=#FFD36A>★LİDER</color>" : "";
                ui.HeaderText.text = $"T{i + 1} {roleTag}  •  {thTag}{crown}";

                if (p.IsEliminated)
                {
                    ui.StatsText.text = "<color=#FF6A4C>Ana Kamp yıkıldı</color>";
                    ui.ArmyText.text = "";
                    ui.IntentText.text = "Oyun dışı";
                    continue;
                }

                // Gross income per second (Town Hall trickle + outposts, same formulas as the server)
                float inF = 0f, inT = 0f, inG = 0f;
                if (!scoutPhase && th != null && th.CurrentTHState == TownHallState.Deployed)
                {
                    float scav = mgr.IsTeamUnderdog(i) ? 1.35f : 1f;
                    inF += 1.6f * scav; inT += 1.5f * scav; inG += 1.35f * scav;
                }
                int outF = 0, outT = 0, outG = 0, zones = 0;
                for (int n = 0; n < NetworkResourceNode.AllNodes.Count; n++)
                {
                    NetworkResourceNode node = NetworkResourceNode.AllNodes[n];
                    if (node == null || !node.IsSpawned || node.OwnerPlayerId.Value != i) continue;
                    zones++;
                    if (!node.HasOutpost.Value) continue;
                    if (node.Type == ResourceType.Food) outF++; else if (node.Type == ResourceType.Timber) outT++; else outG++;
                    if (scoutPhase || node.IsSubmerged()) continue;
                    float mult = mgr.ComputeNodeClimateMultiplier(i, node) * node.YieldMultiplier.Value;
                    if (node.Type == ResourceType.Food) inF += cfg.BaseFoodYield * mult;
                    else if (node.Type == ResourceType.Timber) inT += cfg.BaseTimberYield * mult;
                    else inG += cfg.BaseGoldCoalYield * mult;
                }

                string alert = p.IsStarving ? "  <color=#FF5A3C>AÇLIK!</color>" : (p.UpkeepReliefTimer > 0f ? "  <color=#FFD36A>SÜRÜ BONUSU</color>" : "");
                ui.StatsText.text =
                    $"<color=#FFDB6B>Erzak</color> {p.Food:F0}<color=#8BE39A>+{inF:F1}</color>  " +
                    $"<color=#8CE36B>Odun</color> {p.Timber:F0}<color=#8BE39A>+{inT:F1}</color>  " +
                    $"<color=#FFB32E>Altın</color> {p.GoldCoal:F0}<color=#8BE39A>+{inG:F1}</color><color=#7A8590>/s</color>{alert}";

                int v = 0, r = 0, a = 0;
                for (int u = 0; u < NetworkUnit.AllUnits.Count; u++)
                {
                    NetworkUnit unit = NetworkUnit.AllUnits[u];
                    if (unit == null || !unit.IsSpawned || unit.OwnerTeamId.Value != i || unit.IsScout.Value) continue;
                    if (unit.Role == UnitType.Vanguard) v++; else if (unit.Role == UnitType.Ranger) r++; else a++;
                }
                ui.ArmyText.text =
                    $"Ordu <b>{v + r + a}</b> <color=#7A8590>({p.CurrentSupply:F0}/{p.SupplyCap})</color>: " +
                    $"<color=#FF9A5C>{v} Kalkanlı</color> <color=#9BE38A>{r} Okçu</color> <color=#FFD36A>{a} Akıncı</color>  " +
                    $"<color=#7A8590>|</color> {zones} bölge, {outF + outT + outG} kamp";

                string training = "";
                int queued = 0;
                for (int b = 0; b < NetworkBuilding.AllBuildings.Count; b++)
                {
                    NetworkBuilding bld = NetworkBuilding.AllBuildings[b];
                    if (bld == null || !bld.IsSpawned || bld.OwnerTeamId.Value != i) continue;
                    if (bld.CraftQueueCount.Value > 0)
                    {
                        queued += bld.CraftQueueCount.Value;
                        if (training.Length == 0 && bld.CraftingRole.Value >= 0)
                            training = BattleFeedUI.UnitName(bld.CraftingRole.Value, false);
                    }
                }
                string trainStr = queued > 0 ? $"  <color=#9BE38A>· Üretim: {training}{(queued > 1 ? $" (+{queued - 1})" : "")}</color>" : "";
                ui.IntentText.text = p.IsAI
                    ? $"► {IntentTr((AIActionIntent)p.IntentCode)}{trainStr}"
                    : $"Bakım {p.UpkeepMultiplier:F2}x{trainStr}";
            }
        }

        private void RefreshHumanDeck()
        {
            int myTeam = RTSMatchManager.Instance.GetLocalPlayerTeamId();
            bool showDeck = myTeam >= 0;
            if (_humanDeckRoot.activeSelf != showDeck)
                _humanDeckRoot.SetActive(showDeck);

            if (!showDeck || RTSPlayerController.Instance == null) return;
            var pc = RTSPlayerController.Instance;
            _modeStatusText.text = pc.CurrentMode != PlacementCommandMode.None
                ? $">>> CLICK TERRAIN TO PLACE: {pc.CurrentMode}  (Right-Click to Cancel) <<<"
                : $"Selected Squad: {pc.SelectedUnits.Count}   |   Right-Click: Infantry Line Move   |   [F] Select All   |   [Space] Focus Camp";
        }

        private void TriggerHumanDeckAction(int index)
        {
            RTSMatchManager mgr = RTSMatchManager.Instance;
            RTSPlayerController pc = RTSPlayerController.Instance;
            if (mgr == null) return;
            int myTeam = mgr.GetLocalPlayerTeamId();
            if (myTeam < 0) return;

            switch (index)
            {
                case 0: mgr.QueueUnitRpc(myTeam, (int)UnitType.Vanguard); break;
                case 1: mgr.QueueUnitRpc(myTeam, (int)UnitType.Ranger); break;
                case 2: mgr.QueueUnitRpc(myTeam, (int)UnitType.Raider); break;
                case 3: if (pc != null) pc.CurrentMode = PlacementCommandMode.BuildNomadYurt; break;
                case 4: if (pc != null) pc.CurrentMode = PlacementCommandMode.BuildResourceOutpost; break;
                case 5: if (pc != null) pc.CurrentMode = PlacementCommandMode.BuildWarCamp; break;
                case 6: if (pc != null) pc.CurrentMode = PlacementCommandMode.BuildHearth; break;
                case 7: if (pc != null) pc.CurrentMode = PlacementCommandMode.BuildWatchtower; break;
                case 8: if (pc != null) pc.CurrentMode = PlacementCommandMode.RelocateNomadCamp; break;
                case 9: mgr.SalvageLowlandOutpostsRpc(myTeam); break;
                case 10: mgr.UnlockLineUpgradeRpc(myTeam, (int)LineUpgradeFlags.ShieldwallBrace); break;
                case 11: mgr.UnlockLineUpgradeRpc(myTeam, (int)LineUpgradeFlags.HighGroundVolley); break;
                case 12: mgr.UnlockLineUpgradeRpc(myTeam, (int)LineUpgradeFlags.TorchRaid); break;
            }
        }

        private void FocusTeamScoutOrArmy(int teamIdx)
        {
            if (RTSCameraController.Instance == null) return;
            NetworkUnit fallback = null;
            for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
            {
                var u = NetworkUnit.AllUnits[i];
                if (u == null || !u.IsSpawned || u.OwnerTeamId.Value != teamIdx) continue;
                if (u.IsScout.Value)
                {
                    RTSCameraController.Instance.FocusWorldPoint(u.transform.position);
                    return;
                }
                fallback = u;
            }
            if (fallback != null)
                RTSCameraController.Instance.FocusWorldPoint(fallback.transform.position);
        }

        private void ApplyLobbySettings()
        {
            if (int.TryParse(_seedInput.text, out int seed) && RTSMatchManager.Instance != null)
                RTSMatchManager.Instance.MatchSeed = seed;

            UnityTransport utp = NetworkManager.Singleton.GetComponent<UnityTransport>();
            if (utp != null && ushort.TryParse(_portInput.text, out ushort port))
                utp.SetConnectionData(_ipInput.text, port);
        }

        // --- UI Factory Helpers ---
        private GameObject CreatePanel(string name, Transform parent, Color color)
        {
            GameObject go = new GameObject(name);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.SetParent(parent, false);
            Image img = go.AddComponent<Image>();
            img.color = color;
            return go;
        }

        private Text CreateLabel(Transform parent, string content, int fontSize, FontStyle style, TextAnchor align, Vector2 pos, Vector2 size, Color color)
        {
            GameObject go = new GameObject("Label");
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            Text t = go.AddComponent<Text>();
            t.font = _font;
            t.text = content;
            t.fontSize = fontSize;
            t.fontStyle = style;
            t.alignment = align;
            t.color = color;
            t.raycastTarget = false;
            return t;
        }

        private GameObject CreateButton(Transform parent, string label, Vector2 pos, Vector2 size, Color bgColor, int fontSize, UnityEngine.Events.UnityAction onClick)
        {
            GameObject go = CreatePanel("Btn_" + label, parent, bgColor);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            Button btn = go.AddComponent<Button>();
            btn.targetGraphic = go.GetComponent<Image>();
            btn.onClick.AddListener(onClick);
            CreateLabel(go.transform, label, fontSize, FontStyle.Bold, TextAnchor.MiddleCenter, Vector2.zero, size - new Vector2(8f, 4f), Color.white);
            return go;
        }

        private InputField CreateInput(Transform parent, string defaultVal, Vector2 pos, Vector2 size)
        {
            GameObject go = CreatePanel("Input", parent, new Color(0.14f, 0.18f, 0.24f, 1f));
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            Text txt = CreateLabel(go.transform, defaultVal, 14, FontStyle.Normal, TextAnchor.MiddleCenter, Vector2.zero, size - new Vector2(10f, 4f), Color.white);
            txt.supportRichText = false;
            InputField inp = go.AddComponent<InputField>();
            inp.textComponent = txt;
            inp.text = defaultVal;
            return inp;
        }

        private static void SetRect(GameObject go, Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot, Vector2 pos, Vector2 size)
        {
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.pivot = pivot;
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
        }

        private static string FormatPhaseTitle(ClimatePhase p)
        {
            switch (p)
            {
                case ClimatePhase.ScoutSetup: return "00 KEŞİF VE KURULUM";
                case ClimatePhase.Temperate: return "ILIMAN DÖNEM";
                case ClimatePhase.Drought: return "01 KURAKLIK";
                case ClimatePhase.WinterFreeze: return "02 KIŞ VE DON";
                case ClimatePhase.Flood: return "03 SEL";
                case ClimatePhase.FloodRetreat2x: return "SEL ÇEKİLDİ: VADİLER 2x";
                default: return p.ToString();
            }
        }

        private static string FormatSubEventName(SubEventType s)
        {
            switch (s)
            {
                case SubEventType.MuffaloMigration: return "MUFFALO SÜRÜSÜ: bonus Erzak";
                case SubEventType.FrozenCaravan: return "DONMUŞ KERVAN: bonus Altın";
                case SubEventType.HighTideDriftwood: return "SÜRÜKLENEN KÜTÜK: bonus Odun";
                default: return s.ToString();
            }
        }

        private static Color GetPhaseColor(ClimatePhase p)
        {
            switch (p)
            {
                case ClimatePhase.ScoutSetup: return new Color(0.18f, 0.46f, 0.62f, 1f);
                case ClimatePhase.Drought: return new Color(0.72f, 0.42f, 0.14f, 1f);
                case ClimatePhase.WinterFreeze: return new Color(0.18f, 0.44f, 0.68f, 1f);
                case ClimatePhase.Flood: return new Color(0.14f, 0.28f, 0.56f, 1f);
                case ClimatePhase.FloodRetreat2x: return new Color(0.18f, 0.58f, 0.28f, 1f);
                default: return new Color(0.24f, 0.46f, 0.28f, 1f);
            }
        }
    }
}
