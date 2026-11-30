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
    /// Resolution-independent 1920x1080 uGUI HUD & Player Command Deck:
    /// - Northgard-style Top-Center Season Capsule + 45s Crisis Warning + Sub-Event Jump Pill
    /// - Left Broadcast Cards for all 4 Teams (non-raycast backgrounds so drag-box selection never snags!)
    /// - Upgraded Human Command Deck:
    ///   * Live Player Resource & Supply Strip (Erzak, Odun, Altin/Komur, Nufus, Bakim)
    ///   * Clickable Control Group Quick Pills ([1]..[6] + Shift+1..9 hint)
    ///   * Two-Line Action Cards showing exact costs with missing resources highlighted in RED
    ///   * Rich Hover Tooltip Card explaining what every Unit, Building, and Upgrade does + exact missing requirements
    ///   * High-Visibility Action Toast Banner ("What I Lack" instant feedback!)
    /// </summary>
    public class NorthgardHUD : MonoBehaviour
    {
        public static NorthgardHUD Instance { get; private set; }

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

        // Bottom Human Command Deck
        private GameObject _humanDeckRoot;
        private Text _playerEconomyStripText;
        private Text _modeStatusText;

        private class DeckCardUI
        {
            public Image Bg;
            public Text TitleText;
            public Text CostText;
        }
        private readonly DeckCardUI[] _deckCards = new DeckCardUI[13];

        // Control Group Quick Pills (1..6 displayed on bar; 1..9 supported via keyboard)
        private readonly Image[] _groupPillBgs = new Image[6];
        private readonly Text[] _groupPillTexts = new Text[6];

        // Hover Tooltip Card
        private GameObject _tooltipPanel;
        private Text _tooltipTitleText;
        private Text _tooltipCostText;
        private Text _tooltipDescText;
        private Text _tooltipReqText;
        private int _hoveredActionIdx = -1;

        // Player Feedback Toast ("What I Lack" / Control Group / Placement Alerts)
        private GameObject _toastBanner;
        private Image _toastBg;
        private Text _toastText;
        private CanvasGroup _toastGroup;
        private float _toastTimer;
        private const float ToastDuration = 3.8f;

        // Victory & Monte Carlo Modals
        private GameObject _victoryBanner;
        private Text _victoryText;
        private GameObject _mcModal;
        private Text _mcReportText;

        // Drag Selection Box on Canvas (rendered on top with crisp outline!)
        private RectTransform _selectionBoxRect;

        private void Awake()
        {
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this)
                Instance = null;
        }

        private void Start()
        {
            BuildCanvasHierarchy();
        }

        public void ShowPlayerToast(string message, bool isError)
        {
            if (_toastBanner == null || string.IsNullOrEmpty(message)) return;
            _toastText.text = isError ? $"⚠  {message}" : $"✓  {message}";
            _toastBg.color = isError
                ? new Color(0.56f, 0.14f, 0.12f, 0.96f)
                : new Color(0.14f, 0.42f, 0.26f, 0.96f);
            _toastTimer = ToastDuration;
            _toastGroup.alpha = 1f;
            _toastBanner.SetActive(true);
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

            BuildLobbyModal(canvasGo.transform);
            BuildInGameHUD(canvasGo.transform);
            BuildMonteCarloModal(canvasGo.transform);

            // Selection Box overlay created LAST so it renders cleanly on top with crisp 2px border!
            GameObject selGo = CreatePanel("DragSelectionBox", canvasGo.transform, new Color(0.24f, 0.78f, 1f, 0.20f), blockRaycasts: false);
            Outline selOutline = selGo.AddComponent<Outline>();
            selOutline.effectColor = new Color(0.42f, 0.90f, 1f, 0.92f);
            selOutline.effectDistance = new Vector2(2f, -2f);
            _selectionBoxRect = selGo.GetComponent<RectTransform>();
            _selectionBoxRect.anchorMin = Vector2.zero;
            _selectionBoxRect.anchorMax = Vector2.zero;
            _selectionBoxRect.pivot = Vector2.zero;
            selGo.SetActive(false);
        }

        private void BuildLobbyModal(Transform parent)
        {
            _lobbyRoot = CreatePanel("LobbyCard", parent, new Color(0.07f, 0.09f, 0.13f, 0.95f), blockRaycasts: true);
            SetRect(_lobbyRoot, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(640f, 470f));

            CreateLabel(_lobbyRoot.transform, "İKLİMİN ŞEKİLLENDİRDİĞİ DÜNYA", 24, FontStyle.Bold, TextAnchor.MiddleCenter,
                new Vector2(0f, 185f), new Vector2(580f, 38f), new Color(0.96f, 0.90f, 0.72f));
            CreateLabel(_lobbyRoot.transform, "Nomadic Island Dynamic RTS  •  NGO Netcode  •  4 AI Archetypes", 15, FontStyle.Normal, TextAnchor.MiddleCenter,
                new Vector2(0f, 150f), new Vector2(580f, 26f), new Color(0.70f, 0.78f, 0.86f));

            CreateLabel(_lobbyRoot.transform, "Map Seed:", 14, FontStyle.Bold, TextAnchor.MiddleRight, new Vector2(-215f, 98f), new Vector2(100f, 32f), Color.white);
            _seedInput = CreateInput(_lobbyRoot.transform, "2026", new Vector2(-105f, 98f), new Vector2(100f, 32f));

            CreateLabel(_lobbyRoot.transform, "IP / Port:", 14, FontStyle.Bold, TextAnchor.MiddleRight, new Vector2(5f, 98f), new Vector2(85f, 32f), Color.white);
            _ipInput = CreateInput(_lobbyRoot.transform, "127.0.0.1", new Vector2(118f, 98f), new Vector2(125f, 32f));
            _portInput = CreateInput(_lobbyRoot.transform, "7777", new Vector2(228f, 98f), new Vector2(75f, 32f));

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
            GameObject topCapsule = CreatePanel("NorthgardTimelineCapsule", _inGameRoot.transform, new Color(0.06f, 0.08f, 0.11f, 0.92f), blockRaycasts: false);
            SetRect(topCapsule, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -12f), new Vector2(620f, 92f));

            GameObject seasonPill = CreatePanel("SeasonHeaderPill", topCapsule.transform, new Color(0.22f, 0.48f, 0.30f, 1f), blockRaycasts: false);
            SetRect(seasonPill, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -8f), new Vector2(596f, 34f));
            _seasonHeaderBg = seasonPill.GetComponent<Image>();
            _seasonTitleText = CreateLabel(seasonPill.transform, "ILIMAN / TEMPERATE", 16, FontStyle.Bold, TextAnchor.MiddleCenter, Vector2.zero, new Vector2(580f, 32f), Color.white);

            GameObject track = CreatePanel("ProgressTrack", topCapsule.transform, new Color(0.16f, 0.19f, 0.24f, 1f), blockRaycasts: false);
            SetRect(track, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -46f), new Vector2(596f, 10f));

            GameObject fill = CreatePanel("ProgressFill", track.transform, new Color(0.96f, 0.80f, 0.26f, 1f), blockRaycasts: false);
            _seasonProgressFill = fill.GetComponent<RectTransform>();
            _seasonProgressFill.anchorMin = new Vector2(0f, 0f);
            _seasonProgressFill.anchorMax = new Vector2(0f, 1f);
            _seasonProgressFill.pivot = new Vector2(0f, 0.5f);
            _seasonProgressFill.anchoredPosition = Vector2.zero;
            _seasonProgressFill.sizeDelta = new Vector2(200f, 0f);

            GameObject warnPill = CreatePanel("WarningStrip", topCapsule.transform, new Color(0.14f, 0.17f, 0.22f, 0.95f), blockRaycasts: false);
            SetRect(warnPill, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 6f), new Vector2(596f, 26f));
            _warningBannerBg = warnPill.GetComponent<Image>();
            _warningBannerText = CreateLabel(warnPill.transform, "Next Forecast: Drought", 13, FontStyle.Bold, TextAnchor.MiddleCenter, Vector2.zero, new Vector2(580f, 24f), new Color(0.95f, 0.90f, 0.72f));

            _subEventPill = CreatePanel("SubEventAlertPill", _inGameRoot.transform, new Color(0.14f, 0.34f, 0.22f, 0.94f), blockRaycasts: false);
            SetRect(_subEventPill, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -110f), new Vector2(560f, 38f));
            _subEventText = CreateLabel(_subEventPill.transform, "MUFFALO MIGRATION", 14, FontStyle.Bold, TextAnchor.MiddleLeft, new Vector2(-52f, 0f), new Vector2(420f, 32f), new Color(1f, 0.94f, 0.68f));
            CreateButton(_subEventPill.transform, "Git", new Vector2(224f, 0f), new Vector2(92f, 28f), new Color(0.28f, 0.58f, 0.36f, 1f), 13, () =>
            {
                if (RTSCameraController.Instance != null && RTSMatchManager.Instance != null)
                    RTSCameraController.Instance.FocusWorldPoint(RTSMatchManager.Instance.ClimateNet.Value.SubEventWorldPos);
            });
            _subEventPill.SetActive(false);

            // --- 2. TOP-LEFT 4-ARCHETYPE BROADCAST CARDS (non-raycast backgrounds so drag-box passes cleanly!) ---
            for (int i = 0; i < 4; i++)
            {
                int teamIdx = i;
                Color tCol = RTSTeamColors.GetColor(i);
                GameObject card = CreatePanel($"TeamCard_{i}", _inGameRoot.transform, new Color(0.06f, 0.08f, 0.11f, 0.86f), blockRaycasts: false);
                SetRect(card, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(14f, -12f - i * 112f), new Vector2(356f, 104f));

                GameObject stripe = CreatePanel("TeamStripe", card.transform, tCol, blockRaycasts: false);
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
            GameObject rightBar = CreatePanel("TopRightControls", _inGameRoot.transform, new Color(0.06f, 0.08f, 0.11f, 0.90f), blockRaycasts: false);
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

            // --- 4. BOTTOM HUMAN COMMAND DECK (Rich Costs, Live Economy Strip, Control Groups & Tooltips!) ---
            BuildHumanCommandDeck();

            // Victory Banner
            _victoryBanner = CreatePanel("VictoryBanner", _inGameRoot.transform, new Color(0.08f, 0.14f, 0.22f, 0.96f), blockRaycasts: false);
            SetRect(_victoryBanner, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(640f, 110f));
            _victoryText = CreateLabel(_victoryBanner.transform, "VICTORY!", 22, FontStyle.Bold, TextAnchor.MiddleCenter, Vector2.zero, new Vector2(600f, 90f), new Color(1f, 0.88f, 0.36f));
            _victoryBanner.SetActive(false);
        }

        private void BuildHumanCommandDeck()
        {
            // Offset +160px right so it never overlaps the bottom-left ObjectiveCard (370px)!
            _humanDeckRoot = CreatePanel("HumanCommandDeck", _inGameRoot.transform, new Color(0.05f, 0.07f, 0.10f, 0.95f), blockRaycasts: true);
            SetRect(_humanDeckRoot, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(160f, 10f), new Vector2(1380f, 152f));

            GameObject topStripe = CreatePanel("DeckAccent", _humanDeckRoot.transform, new Color(0.28f, 0.68f, 0.95f, 0.90f), blockRaycasts: false);
            SetRect(topStripe, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), Vector2.zero, new Vector2(0f, 3f));

            // Row A: Prominent Live Player Resources & Supply Bar (left) + Quick Control Group Pills (right)
            GameObject ecoBar = CreatePanel("PlayerEconomyBar", _humanDeckRoot.transform, new Color(0.09f, 0.12f, 0.17f, 0.96f), blockRaycasts: false);
            SetRect(ecoBar, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -6f), new Vector2(-16f, 34f));

            _playerEconomyStripText = CreateLabel(ecoBar.transform, "", 14, FontStyle.Bold, TextAnchor.MiddleLeft,
                new Vector2(-215f, 0f), new Vector2(910f, 30f), Color.white);
            _playerEconomyStripText.supportRichText = true;
            _playerEconomyStripText.horizontalOverflow = HorizontalWrapMode.Overflow;

            // Control Group Quick Pills [1]..[6] + Shift+1 hint
            CreateLabel(ecoBar.transform, "<color=#9AA7B4>Gruplar (Shift+1..9 Ata):</color>", 11, FontStyle.Normal, TextAnchor.MiddleRight,
                new Vector2(288f, 0f), new Vector2(150f, 26f), Color.white).supportRichText = true;

            for (int g = 0; g < 6; g++)
            {
                int groupNum = g + 1;
                GameObject pill = CreateButton(ecoBar.transform, $"[{groupNum}]", new Vector2(390f + g * 48f, 0f), new Vector2(44f, 26f),
                    new Color(0.16f, 0.20f, 0.28f, 1f), 11, () =>
                    {
                        if (RTSPlayerController.Instance != null)
                            RTSPlayerController.Instance.RecallControlGroup(groupNum);
                    });
                _groupPillBgs[g] = pill.GetComponent<Image>();
                _groupPillTexts[g] = pill.GetComponentInChildren<Text>();
            }

            // Row B: Selection & Control Hint Bar
            _modeStatusText = CreateLabel(_humanDeckRoot.transform,
                "Kutu Seç / Ctrl+Sol Tık: Çoklu Seç  •  Çift Tık: Aynı Türü Seç  •  Shift+1..9: Grup Ata  •  Sağ Tık: Hat Yürüyüşü",
                12, FontStyle.Normal, TextAnchor.MiddleCenter, new Vector2(0f, 20f), new Vector2(1350f, 20f), new Color(0.76f, 0.86f, 0.94f));
            _modeStatusText.supportRichText = true;

            // Row C: 13 Two-Line Command Cards (Title + Live Color-Coded Cost/Requirement!)
            string[] titles =
            {
                "[Z] Kalkanlı", "[X] Okçu", "[C] Akıncı",
                "[Q] Çadır +5", "[E] Kaynak K.", "[T] Savaş K.", "[G] Ocak", "[Y] Gözcü K.",
                "[R] Göç Et", "[V] Kamp Sök", "Kalkan Duv.+", "Tepe Oku+", "Meşale+"
            };

            float cardWidth = 100f;
            float spacing = 104.5f;
            float startX = -spacing * 6f;

            for (int b = 0; b < titles.Length; b++)
            {
                int idx = b;
                GameObject cardGo = CreatePanel($"CmdCard_{b}", _humanDeckRoot.transform, new Color(0.14f, 0.20f, 0.28f, 1f), blockRaycasts: true);
                RectTransform crt = cardGo.GetComponent<RectTransform>();
                crt.anchoredPosition = new Vector2(startX + b * spacing, -31f);
                crt.sizeDelta = new Vector2(cardWidth, 68f);

                Button btn = cardGo.AddComponent<Button>();
                btn.targetGraphic = cardGo.GetComponent<Image>();
                btn.onClick.AddListener(() => TriggerHumanDeckAction(idx));

                // Hover listeners for detailed unit/building tooltip!
                EventTrigger trig = cardGo.AddComponent<EventTrigger>();
                EventTrigger.Entry enterEntry = new EventTrigger.Entry { eventID = EventTriggerType.PointerEnter };
                enterEntry.callback.AddListener(_ => _hoveredActionIdx = idx);
                trig.triggers.Add(enterEntry);

                EventTrigger.Entry exitEntry = new EventTrigger.Entry { eventID = EventTriggerType.PointerExit };
                exitEntry.callback.AddListener(_ => { if (_hoveredActionIdx == idx) _hoveredActionIdx = -1; });
                trig.triggers.Add(exitEntry);

                Text titleTxt = CreateLabel(cardGo.transform, titles[b], 12, FontStyle.Bold, TextAnchor.MiddleCenter,
                    new Vector2(0f, 15f), new Vector2(cardWidth - 4f, 24f), Color.white);
                titleTxt.supportRichText = true;

                Text costTxt = CreateLabel(cardGo.transform, "", 10, FontStyle.Normal, TextAnchor.MiddleCenter,
                    new Vector2(0f, -13f), new Vector2(cardWidth - 4f, 34f), new Color(0.84f, 0.90f, 0.96f));
                costTxt.supportRichText = true;
                costTxt.lineSpacing = 1.05f;

                _deckCards[b] = new DeckCardUI
                {
                    Bg = cardGo.GetComponent<Image>(),
                    TitleText = titleTxt,
                    CostText = costTxt
                };
            }

            // Floating Rich Tooltip Panel right above the Command Deck!
            _tooltipPanel = CreatePanel("CommandTooltipPanel", _inGameRoot.transform, new Color(0.05f, 0.07f, 0.11f, 0.97f), blockRaycasts: false);
            SetRect(_tooltipPanel, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(160f, 168f), new Vector2(690f, 134f));
            Outline tipOutline = _tooltipPanel.AddComponent<Outline>();
            tipOutline.effectColor = new Color(0.35f, 0.72f, 0.98f, 0.75f);
            tipOutline.effectDistance = new Vector2(1.5f, -1.5f);

            _tooltipTitleText = CreateLabel(_tooltipPanel.transform, "", 15, FontStyle.Bold, TextAnchor.MiddleLeft,
                new Vector2(0f, 46f), new Vector2(660f, 24f), new Color(1f, 0.90f, 0.55f));
            _tooltipTitleText.supportRichText = true;

            _tooltipCostText = CreateLabel(_tooltipPanel.transform, "", 12, FontStyle.Bold, TextAnchor.MiddleLeft,
                new Vector2(0f, 22f), new Vector2(660f, 22f), new Color(0.82f, 0.94f, 1f));
            _tooltipCostText.supportRichText = true;

            _tooltipDescText = CreateLabel(_tooltipPanel.transform, "", 12, FontStyle.Normal, TextAnchor.UpperLeft,
                new Vector2(0f, -8f), new Vector2(660f, 38f), new Color(0.88f, 0.91f, 0.95f));
            _tooltipDescText.supportRichText = true;
            _tooltipDescText.horizontalOverflow = HorizontalWrapMode.Wrap;

            _tooltipReqText = CreateLabel(_tooltipPanel.transform, "", 13, FontStyle.Bold, TextAnchor.MiddleLeft,
                new Vector2(0f, -46f), new Vector2(660f, 24f), new Color(0.55f, 0.95f, 0.65f));
            _tooltipReqText.supportRichText = true;

            _tooltipPanel.SetActive(false);

            // High-Visibility Action Feedback Toast ("What I Lack" instant alert!)
            _toastBanner = CreatePanel("PlayerActionToast", _inGameRoot.transform, new Color(0.56f, 0.14f, 0.12f, 0.96f), blockRaycasts: false);
            SetRect(_toastBanner, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(160f, 310f), new Vector2(760f, 42f));
            _toastBg = _toastBanner.GetComponent<Image>();
            _toastGroup = _toastBanner.AddComponent<CanvasGroup>();
            _toastGroup.blocksRaycasts = false;
            _toastGroup.interactable = false;
            _toastText = CreateLabel(_toastBanner.transform, "", 14, FontStyle.Bold, TextAnchor.MiddleCenter,
                Vector2.zero, new Vector2(736f, 36f), Color.white);
            _toastText.supportRichText = true;
            _toastBanner.SetActive(false);
        }

        private void BuildMonteCarloModal(Transform parent)
        {
            _mcModal = CreatePanel("MonteCarloModal", parent, new Color(0.05f, 0.07f, 0.10f, 0.98f), blockRaycasts: true);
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
            UpdateToastFade();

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

        private void UpdateToastFade()
        {
            if (_toastBanner == null || !_toastBanner.activeSelf) return;
            _toastTimer -= Time.unscaledDeltaTime;
            if (_toastTimer <= 0f)
            {
                _toastBanner.SetActive(false);
                return;
            }
            _toastGroup.alpha = _toastTimer < 0.7f ? Mathf.Clamp01(_toastTimer / 0.7f) : 1f;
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
                bool isFinalFlood = next == ClimatePhase.Flood && c.PermanentWaterTier >= 2;
                _warningBannerText.text = isFinalFlood
                    ? $"⚠ {c.PhaseTimeRemaining:F0} SN SONRA BÜYÜK SON SEL: PLATOLAR DA BATACAK → MERKEZ TAÇ KALESİ'NE GÖÇ ET!"
                    : $"⚠ {c.PhaseTimeRemaining:F0} SN SONRA KRİZ: {FormatPhaseTitle(next)}";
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

        private void ComputeTeamIncomePerSec(RTSMatchManager mgr, int teamIdx, out float inF, out float inT, out float inG, out int zones, out int outposts)
        {
            inF = 0f; inT = 0f; inG = 0f;
            zones = 0; outposts = 0;
            bool scoutPhase = mgr.CurrentPhase == ClimatePhase.ScoutSetup;
            SimBalanceConfig cfg = mgr.Config;
            NetworkBuilding th = RTSPlayerController.FindTeamTownHall(teamIdx);

            if (!scoutPhase && th != null && th.CurrentTHState == TownHallState.Deployed)
            {
                float scav = mgr.IsTeamUnderdog(teamIdx) ? 1.35f : 1f;
                inF += 1.6f * scav; inT += 1.5f * scav; inG += 1.35f * scav;
            }

            for (int n = 0; n < NetworkResourceNode.AllNodes.Count; n++)
            {
                NetworkResourceNode node = NetworkResourceNode.AllNodes[n];
                if (node == null || !node.IsSpawned || node.OwnerPlayerId.Value != teamIdx) continue;
                zones++;
                if (!node.HasOutpost.Value) continue;
                outposts++;
                if (scoutPhase || node.IsSubmerged()) continue;
                float mult = mgr.ComputeNodeClimateMultiplier(teamIdx, node) * node.YieldMultiplier.Value;
                if (node.Type == ResourceType.Food) inF += cfg.BaseFoodYield * mult;
                else if (node.Type == ResourceType.Timber) inT += cfg.BaseTimberYield * mult;
                else inG += cfg.BaseGoldCoalYield * mult;
            }
        }

        private void RefreshTeamCards()
        {
            _cardRefreshTimer -= Time.unscaledDeltaTime;
            if (_cardRefreshTimer > 0f) return;
            _cardRefreshTimer = 0.2f;

            RTSMatchManager mgr = RTSMatchManager.Instance;
            int myTeam = mgr.GetLocalPlayerTeamId();
            int leader = mgr.EvaluateLeaderId();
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

                ComputeTeamIncomePerSec(mgr, i, out float inF, out float inT, out float inG, out int zones, out int outposts);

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
                    $"<color=#7A8590>|</color> {zones} bölge, {outposts} kamp";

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

        private static string FormatColoredBundleShort(NetPlayerEconomyState ps, ResourceBundle c)
        {
            System.Collections.Generic.List<string> parts = new System.Collections.Generic.List<string>(3);
            if (c.Food > 0f)
            {
                string col = ps.Food + 0.01f >= c.Food ? "#FFDB6B" : "#FF5858";
                parts.Add($"<color={col}>{c.Food:F0}E</color>");
            }
            if (c.Timber > 0f)
            {
                string col = ps.Timber + 0.01f >= c.Timber ? "#8CE36B" : "#FF5858";
                parts.Add($"<color={col}>{c.Timber:F0}O</color>");
            }
            if (c.GoldCoal > 0f)
            {
                string col = ps.GoldCoal + 0.01f >= c.GoldCoal ? "#FFB32E" : "#FF5858";
                parts.Add($"<color={col}>{c.GoldCoal:F0}A</color>");
            }
            return string.Join(" ", parts);
        }

        private void RefreshHumanDeck()
        {
            RTSMatchManager mgr = RTSMatchManager.Instance;
            int myTeam = mgr.GetLocalPlayerTeamId();
            bool showDeck = myTeam >= 0 && myTeam < mgr.PlayersNet.Count;
            if (_humanDeckRoot.activeSelf != showDeck)
            {
                _humanDeckRoot.SetActive(showDeck);
                if (!showDeck && _tooltipPanel != null)
                    _tooltipPanel.SetActive(false);
            }

            if (!showDeck || RTSPlayerController.Instance == null) return;

            RTSPlayerController pc = RTSPlayerController.Instance;
            NetPlayerEconomyState ps = mgr.PlayersNet[myTeam];
            ComputeTeamIncomePerSec(mgr, myTeam, out float inF, out float inT, out float inG, out int zones, out int outposts);

            float upkeepPerSec = ps.CurrentSupply * mgr.Config.BaseUpkeepPerSupply * ps.UpkeepMultiplier;
            float netFood = inF - (mgr.CurrentPhase == ClimatePhase.ScoutSetup ? 0f : upkeepPerSec);
            string netFoodStr = netFood >= 0f ? $"<color=#8BE39A>+{netFood:F1}/s</color>" : $"<color=#FF6858>{netFood:F1}/s</color>";

            bool supplyTight = ps.CurrentSupply + 1.0f > ps.SupplyCap;
            string supplyCol = supplyTight ? "#FF5C5C" : "#9BE38A";
            string supplyWarn = supplyTight ? " <color=#FF6858>(DOLU → [Q] Çadır Kur!)</color>" : "";
            string starveWarn = ps.IsStarving ? "   <color=#FF4C3B>⚠ AÇLIK (-%22 Güç)!</color>" : "";

            _playerEconomyStripText.text =
                $"<color=#FFDB6B>ERZAK:</color> {ps.Food:F0} ({netFoodStr})    " +
                $"<color=#8CE36B>ODUN:</color> {ps.Timber:F0} (<color=#8BE39A>+{inT:F1}/s</color>)    " +
                $"<color=#FFB32E>ALTIN:</color> {ps.GoldCoal:F0} (<color=#8BE39A>+{inG:F1}/s</color>)    " +
                $"<color=#8FD3FF>NÜFUS:</color> <color={supplyCol}>{ps.CurrentSupply:F0}/{ps.SupplyCap}</color>{supplyWarn}" +
                $"    <color=#7A8590>Bölge:{zones} Kamp:{outposts}</color>{starveWarn}";

            // Control Group Quick Pills
            for (int g = 0; g < 6; g++)
            {
                int cnt = pc.GetControlGroupCount(g + 1);
                _groupPillTexts[g].text = cnt > 0 ? $"{g + 1}:{cnt}" : $"{g + 1}";
                _groupPillBgs[g].color = cnt > 0
                    ? new Color(0.20f, 0.44f, 0.62f, 1f)
                    : new Color(0.14f, 0.17f, 0.23f, 0.9f);
            }

            // Selection / Placement status line
            if (pc.CurrentMode != PlacementCommandMode.None)
            {
                string modeTr = FormatPlacementModeTr(pc.CurrentMode);
                _modeStatusText.text = $"<color=#FFE27A><b>>>> YERLEŞTİRME MODU: {modeTr} — Haritaya Sol Tıkla (İptal: Sağ Tık / Esc) <<<</b></color>";
            }
            else if (pc.SelectedUnits.Count > 0)
            {
                int sv = 0, sr = 0, sa = 0, sc = 0;
                for (int i = 0; i < pc.SelectedUnits.Count; i++)
                {
                    NetworkUnit u = pc.SelectedUnits[i];
                    if (u == null) continue;
                    if (u.IsScout.Value) sc++;
                    else if (u.Role == UnitType.Vanguard) sv++;
                    else if (u.Role == UnitType.Ranger) sr++;
                    else sa++;
                }
                _modeStatusText.text =
                    $"<b>Seçili ({pc.SelectedUnits.Count}):</b>  <color=#FF9A5C>{sv} Kalkanlı</color>  <color=#9BE38A>{sr} Okçu</color>  <color=#FFD36A>{sa} Akıncı</color>" +
                    (sc > 0 ? $"  <color=#8FD3FF>{sc} Keşifçi</color>" : "") +
                    "   |   <color=#9AA7B4>Shift+1..9: Grup Ata  •  Ctrl+Sol Tık: Ekle/Çıkar  •  Çift Tık: Aynı Tür  •  Sağ Tık: Emir</color>";
            }
            else
            {
                _modeStatusText.text =
                    "Kutu Çiz veya Sol Tık: Asker Seç   |   <b>Ctrl+Sol Tık</b>: Çoklu Seç   |   <b>Çift Tık</b>: Ekrandaki Aynı Türü Seç   |   <b>Shift+1..9</b>: Hızlı Grup Ata   |   <b>[F]</b> Tüm Ordu";
            }

            // Update all 13 Command Cards (live affordability + missing tags!)
            for (int b = 0; b < 13; b++)
            {
                EvaluateDeckActionDisplay(mgr, myTeam, ps, pc.CurrentMode, b,
                    out string subLine, out Color cardCol);
                _deckCards[b].CostText.text = subLine;
                _deckCards[b].Bg.color = cardCol;
            }

            RefreshHoverTooltip(mgr, myTeam, ps);
        }

        private static string FormatPlacementModeTr(PlacementCommandMode mode)
        {
            switch (mode)
            {
                case PlacementCommandMode.BuildNomadYurt: return "[Q] ÇADIR (+5 Nüfus)";
                case PlacementCommandMode.BuildResourceOutpost: return "[E] KAYNAK KAMPI (Ele Geçirdiğin Kaynağın Üzerine Tıkla!)";
                case PlacementCommandMode.BuildWarCamp: return "[T] SAVAŞ KAMPI";
                case PlacementCommandMode.BuildHearth: return "[G] OCAK (Isı ve Şifa)";
                case PlacementCommandMode.BuildWatchtower: return "[Y] GÖZCÜ KULESİ";
                case PlacementCommandMode.RelocateNomadCamp: return "[R] ANA KAMP GÖÇÜ (Yeni Kamp Yeri Seç)";
                default: return mode.ToString();
            }
        }

        private void EvaluateDeckActionDisplay(RTSMatchManager mgr, int teamId, NetPlayerEconomyState ps,
                                               PlacementCommandMode activeMode, int index,
                                               out string subText, out Color bgColor)
        {
            Color readyUnitCol = new Color(0.15f, 0.30f, 0.44f, 1f);
            Color readyBuildCol = new Color(0.16f, 0.32f, 0.26f, 1f);
            Color readyUpgCol = new Color(0.28f, 0.22f, 0.42f, 1f);
            Color lockedCol = new Color(0.20f, 0.14f, 0.15f, 0.92f);
            Color activeModeCol = new Color(0.24f, 0.54f, 0.36f, 1f);

            switch (index)
            {
                case 0:
                case 1:
                case 2:
                {
                    UnitType uType = index == 0 ? UnitType.Vanguard : index == 1 ? UnitType.Ranger : UnitType.Raider;
                    bool ok = mgr.CanQueueUnitDetailed(teamId, uType, out ResourceBundle cost, out _);
                    string costStr = FormatColoredBundleShort(ps, cost);
                    float neededSup = uType == UnitType.Raider ? mgr.Config.RaiderSupply : 1f;
                    string extra = ps.CurrentSupply + neededSup > ps.SupplyCap ? "\n<color=#FF6858>NÜFUS DOLU</color>" : "\n<color=#8FA4B8>Asker Üret</color>";
                    subText = costStr + extra;
                    bgColor = ok ? readyUnitCol : lockedCol;
                    return;
                }

                case 3:
                case 4:
                case 5:
                case 6:
                case 7:
                {
                    BuildingType bType = index == 3 ? BuildingType.NomadYurt
                                       : index == 4 ? BuildingType.ResourceOutpost
                                       : index == 5 ? BuildingType.WarCamp
                                       : index == 6 ? BuildingType.Hearth
                                       : BuildingType.Watchtower;
                    PlacementCommandMode m = (PlacementCommandMode)(index - 2);
                    bool ok = mgr.CanConstructBuildingDetailed(teamId, bType, out ResourceBundle cost, out _);
                    string costStr = FormatColoredBundleShort(ps, cost);

                    string roleHint = bType == BuildingType.NomadYurt ? "\n<color=#9BE38A>+5 Nüfus</color>"
                                    : bType == BuildingType.ResourceOutpost ? (ok ? "\n<color=#8FD3FF>Oto Gelir</color>" : "\n<color=#FF8858>Bölge Al!</color>")
                                    : bType == BuildingType.WarCamp ? "\n<color=#FFD36A>+Sıra & Terfi</color>"
                                    : bType == BuildingType.Hearth ? "\n<color=#FFB36B>Kış Isı+Şifa</color>"
                                    : "\n<color=#8FA4B8>Savunma Ok</color>";

                    subText = costStr + roleHint;
                    bgColor = (activeMode == m) ? activeModeCol : (ok ? readyBuildCol : lockedCol);
                    return;
                }

                case 8:
                    subText = "<color=#9BE38A>Ücretsiz</color>\n<color=#FFE27A>Kervan Taşı</color>";
                    bgColor = activeMode == PlacementCommandMode.RelocateNomadCamp ? activeModeCol : new Color(0.24f, 0.28f, 0.18f, 1f);
                    return;

                case 9:
                    subText = "<color=#FFD36A>+%50 İade</color>\n<color=#8FA4B8>Sel Öncesi</color>";
                    bgColor = new Color(0.28f, 0.24f, 0.18f, 1f);
                    return;

                default:
                {
                    LineUpgradeFlags flag = index == 10 ? LineUpgradeFlags.ShieldwallBrace
                                          : index == 11 ? LineUpgradeFlags.HighGroundVolley
                                          : LineUpgradeFlags.TorchRaid;
                    bool unlocked = ((LineUpgradeFlags)ps.UpgradesMask & flag) != 0;
                    if (unlocked)
                    {
                        subText = "<color=#7EE88A><b>AÇILDI ✓</b></color>\n<color=#9BE38A>Aktif Terfi</color>";
                        bgColor = new Color(0.14f, 0.38f, 0.24f, 1f);
                        return;
                    }

                    bool ok = mgr.CanUnlockUpgradeDetailed(teamId, flag, out ResourceBundle cost, out _);
                    bool hasWarCamp = false;
                    for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
                    {
                        var b = NetworkBuilding.AllBuildings[i];
                        if (b != null && b.IsSpawned && b.OwnerTeamId.Value == teamId && b.BType == BuildingType.WarCamp)
                        { hasWarCamp = true; break; }
                    }
                    string extra = !hasWarCamp ? "\n<color=#FF8858>Savaş K. Yok</color>" : "\n<color=#C9B3FF>Kalıcı Terfi</color>";
                    subText = FormatColoredBundleShort(ps, cost) + extra;
                    bgColor = ok ? readyUpgCol : lockedCol;
                    return;
                }
            }
        }

        private void RefreshHoverTooltip(RTSMatchManager mgr, int teamId, NetPlayerEconomyState ps)
        {
            if (_tooltipPanel == null) return;
            if (_hoveredActionIdx < 0 || _hoveredActionIdx >= 13)
            {
                if (_tooltipPanel.activeSelf)
                    _tooltipPanel.SetActive(false);
                return;
            }

            if (!_tooltipPanel.activeSelf)
                _tooltipPanel.SetActive(true);

            SimBalanceConfig cfg = mgr.Config;
            string title = "";
            string costLine = "";
            string desc = "";
            string reqLine = "";
            bool isOk = true;

            switch (_hoveredActionIdx)
            {
                case 0:
                {
                    isOk = mgr.CanQueueUnitDetailed(teamId, UnitType.Vanguard, out ResourceBundle c, out string fail);
                    title = "KALKANLI (Ön Hat Piyadesi)  —  Kısayol: [Z]";
                    costLine = $"Maliyet: 55 Erzak, 25 Odun, 15 Altın   •   Nüfus: 1.0   •   Can: 165 HP   •   Süre: {cfg.VanguardTrainTime:F1} sn";
                    desc = "Ağır kalkanlı ön hat savaşçısı. Kaynak bölgelerini 1.6x EN HIZLI ele geçirir, yan yana durduğunda Kalkan Duvarı açar (-%24 ön hasar) ve Akıncıları ezer (2.15x).";
                    reqLine = isOk ? "<color=#7EE88A>✓ Üretime Hazır — Tıkla veya [Z]'ye bas</color>" : $"<color=#FF6858>⚠ {fail}</color>";
                    break;
                }
                case 1:
                {
                    isOk = mgr.CanQueueUnitDetailed(teamId, UnitType.Ranger, out ResourceBundle c, out string fail);
                    title = "OKÇU (Menzilli Nişancı)  —  Kısayol: [X]";
                    costLine = $"Maliyet: 40 Erzak, 30 Odun, 20 Altın   •   Nüfus: 1.0   •   Can: 86 HP   •   Menzil: 17.5m (+4.5m Tepe)";
                    desc = "Arka hat okçusu. Yüksek platolardan vadi ve kuru nehir geçişlerine +%32 pusu hasarı ve +4.5m menzil kazanır. Kalkanlıları eritir (1.65x); korumasızsa Akıncılara yem olur.";
                    reqLine = isOk ? "<color=#7EE88A>✓ Üretime Hazır — Tıkla veya [X]'e bas</color>" : $"<color=#FF6858>⚠ {fail}</color>";
                    break;
                }
                case 2:
                {
                    isOk = mgr.CanQueueUnitDetailed(teamId, UnitType.Raider, out ResourceBundle c, out string fail);
                    title = "AKINCI (Hızlı Süvari & Kuşatmacı)  —  Kısayol: [C]";
                    costLine = $"Maliyet: 35 Erzak, 15 Odun, 42 Altın   •   Nüfus: 1.25   •   Can: 104 HP   •   Hız: Çok Yüksek";
                    desc = "Kanatlardan sızan hızlı atlı. Korumasız Okçuları biçer (2.25x) ve Binalara 2.15x (göç halindeki Kervanlara ekstra 1.55x!) yıkıcı hasar verir.";
                    reqLine = isOk ? "<color=#7EE88A>✓ Üretime Hazır — Tıkla veya [C]'ye bas</color>" : $"<color=#FF6858>⚠ {fail}</color>";
                    break;
                }
                case 3:
                {
                    isOk = mgr.CanConstructBuildingDetailed(teamId, BuildingType.NomadYurt, out _, out string fail);
                    title = "ÇADIR / EV (Göçebe Konut)  —  Kısayol: [Q]";
                    costLine = "Maliyet: 35 Odun   •   Dayanıklılık: 380 HP   •   Göçebe (Ana Kampla Birlikte Taşınır)";
                    desc = "Maksimum Nüfus Sınırını +5 artırır (en fazla 36) ve ordunun Erzak bakım tüketimini %2.5 azaltır. Ana Kamp göç ettiğinde kervan olup peşinden gelir!";
                    reqLine = isOk ? "<color=#7EE88A>✓ Kurmaya Hazır — Tıkla ve haritada kuru bir zemin seç</color>" : $"<color=#FF6858>⚠ {fail}</color>";
                    break;
                }
                case 4:
                {
                    isOk = mgr.CanConstructBuildingDetailed(teamId, BuildingType.ResourceOutpost, out _, out string fail);
                    title = "KAYNAK KAMPI (İşçisiz Otomatik Üretim)  —  Kısayol: [E]";
                    costLine = "Maliyet: 40 Odun, 10 Altın   •   Sabit Yapı (Sel Öncesi [V] ile %50 İadeli Sökülebilir)";
                    desc = "Askerlerinle ele geçirdiğin (senin rengine dönen) Erzak, Odun veya Altın/Kömür noktasının üzerine kurulur ve işçiye gerek kalmadan sürekli otomatik gelir üretir!";
                    reqLine = isOk ? "<color=#7EE88A>✓ Kurmaya Hazır — Tıkla ve ele geçirdiğin kaynak noktasına yerleştir</color>" : $"<color=#FF6858>⚠ {fail}</color>";
                    break;
                }
                case 5:
                {
                    isOk = mgr.CanConstructBuildingDetailed(teamId, BuildingType.WarCamp, out _, out string fail);
                    title = "SAVAŞ KAMPI (İkinci Kışla & Terfi Merkezi)  —  Kısayol: [T]";
                    costLine = "Maliyet: 20 Erzak, 65 Odun, 25 Altın   •   Can: 750 HP   •   En Fazla 2 Adet (Göçebe)";
                    desc = "İkinci paralel asker üretim kuyruğu açar (ordunu 2x hızlı büyütür) VE Kalkan Duvarı+, Tepe Oku+, Meşale+ kalıcı ordu geliştirmelerinin kilidini açar!";
                    reqLine = isOk ? "<color=#7EE88A>✓ Kurmaya Hazır — Tıkla ve üssünün yakınına yerleştir</color>" : $"<color=#FF6858>⚠ {fail}</color>";
                    break;
                }
                case 6:
                {
                    isOk = mgr.CanConstructBuildingDetailed(teamId, BuildingType.Hearth, out _, out string fail);
                    title = "OCAK (Kış Isısı & Asker Şifa Alanı)  —  Kısayol: [G]";
                    costLine = "Maliyet: 45 Odun, 20 Altın   •   Can: 460 HP   •   Etki Çapı: 22m (Sabit Yapı)";
                    desc = "22m çevresindeki dost askerleri saniyede +4.5 HP iyileştirir ve Kış & Don krizinde yakındaki Kaynak Kamplarının -%50 donma cezasını tamamen engeller!";
                    reqLine = isOk ? "<color=#7EE88A>✓ Kurmaya Hazır — Kaynakların veya savunma hattının yanına kur</color>" : $"<color=#FF6858>⚠ {fail}</color>";
                    break;
                }
                case 7:
                {
                    isOk = mgr.CanConstructBuildingDetailed(teamId, BuildingType.Watchtower, out _, out string fail);
                    title = "GÖZCÜ KULESİ (Savunma Kulesi)  —  Kısayol: [Y]";
                    costLine = "Maliyet: 45 Odun, 10 Altın   •   Can: 520 HP   •   Hasar: 17 Ok / sn (Menzil: 24m)";
                    desc = "Dar taş köprüleri, dağ geçidi ağızlarını ve üs kanatlarını otomatik ok atışlarıyla savunur. Sel sularında batar; yüksek platolara kurmak güvenlidir.";
                    reqLine = isOk ? "<color=#7EE88A>✓ Kurmaya Hazır — Köprü veya üs girişine yerleştir</color>" : $"<color=#FF6858>⚠ {fail}</color>";
                    break;
                }
                case 8:
                    title = "GÖÇEBE KAMP TAŞIMA (Kervan Göçü)  —  Kısayol: [R]";
                    costLine = "Maliyet: ÜCRETSİZ   •   Ana Kamp + Tüm Çadırlar + Savaş Kampları Birlikte Taşınır!";
                    desc = "Sel dalgası yaklaşırken alçak kıyılardan Yüksek Platolara veya Merkez Taç Kalesi'ne taşınmanı sağlar. Göç sırasında kervanlar Akıncı baskınlarına karşı savunmasızdır!";
                    reqLine = "<color=#7EE88A>✓ Hazır — Tıkla ve taşınmak istediğin yüksek/güvenli bölgeyi seç</color>";
                    break;
                case 9:
                    title = "ALÇAK KAYNAK KAMPLARINI SÖK  —  Kısayol: [V]";
                    costLine = "İade: +%50 Odun ve Altın (20 Odun + 5 Altın / kamp)";
                    desc = "45 sn Sel Erken Uyarısı çaldığında sular altında kalacak kıyı ve vadi Kaynak Kamplarını yıkılmadan önce sökerek kaynaklarının yarısını kurtarır!";
                    reqLine = "<color=#FFE27A>Tıkla veya [V]'ye bas: Yüksek Plato altındaki tüm kaynak kamplarını anında söker</color>";
                    break;
                case 10:
                case 11:
                case 12:
                {
                    LineUpgradeFlags flag = _hoveredActionIdx == 10 ? LineUpgradeFlags.ShieldwallBrace
                                          : _hoveredActionIdx == 11 ? LineUpgradeFlags.HighGroundVolley
                                          : LineUpgradeFlags.TorchRaid;
                    bool unlocked = ((LineUpgradeFlags)ps.UpgradesMask & flag) != 0;
                    isOk = mgr.CanUnlockUpgradeDetailed(teamId, flag, out _, out string fail);

                    if (_hoveredActionIdx == 10)
                    {
                        title = "KALKAN DUVARI DESTEĞİ (Kalıcı Terfi)";
                        desc = "Kalkanlıların Kalkan Duvarı hasar azaltmasını %24'ten %38'e çıkarır ve yakın dövüş hasarlarını +%22 artırır.";
                    }
                    else if (_hoveredActionIdx == 11)
                    {
                        title = "TEPE YAYLIMI (Kalıcı Terfi)";
                        desc = "Tüm Okçuların yaylım ateşi hasarını kalıcı olarak +%18 artırır; yüksek plato ve köprü savunmalarını ölümcül yapar.";
                    }
                    else
                    {
                        title = "MEŞALE BASKINI (Kalıcı Terfi)";
                        desc = "Akıncıların hareket hızını +%15 ve düşman binalarına/kervanlarına verdikleri kuşatma hasarını +%30 artırır.";
                    }
                    costLine = "Maliyet: 35 Erzak, 35 Odun, 80 Altın   •   Gereksinim: Savaş Kampı";
                    reqLine = unlocked ? "<color=#7EE88A>✓ Bu geliştirme zaten aktif!</color>"
                            : isOk ? "<color=#7EE88A>✓ Araştırmaya Hazır — Anında açmak için tıkla</color>"
                            : $"<color=#FF6858>⚠ {fail}</color>";
                    break;
                }
            }

            _tooltipTitleText.text = title;
            _tooltipCostText.text = costLine;
            _tooltipDescText.text = desc;
            _tooltipReqText.text = reqLine;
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
                case 3: if (pc != null) pc.TryBeginPlacementMode(myTeam, PlacementCommandMode.BuildNomadYurt); break;
                case 4: if (pc != null) pc.TryBeginPlacementMode(myTeam, PlacementCommandMode.BuildResourceOutpost); break;
                case 5: if (pc != null) pc.TryBeginPlacementMode(myTeam, PlacementCommandMode.BuildWarCamp); break;
                case 6: if (pc != null) pc.TryBeginPlacementMode(myTeam, PlacementCommandMode.BuildHearth); break;
                case 7: if (pc != null) pc.TryBeginPlacementMode(myTeam, PlacementCommandMode.BuildWatchtower); break;
                case 8: if (pc != null) pc.TryBeginPlacementMode(myTeam, PlacementCommandMode.RelocateNomadCamp); break;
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
        private GameObject CreatePanel(string name, Transform parent, Color color, bool blockRaycasts = true)
        {
            GameObject go = new GameObject(name);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.SetParent(parent, false);
            Image img = go.AddComponent<Image>();
            img.color = color;
            img.raycastTarget = blockRaycasts;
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
            GameObject go = CreatePanel("Btn_" + label, parent, bgColor, blockRaycasts: true);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            Button btn = go.AddComponent<Button>();
            btn.targetGraphic = go.GetComponent<Image>();
            btn.onClick.AddListener(onClick);
            CreateLabel(go.transform, label, fontSize, FontStyle.Bold, TextAnchor.MiddleCenter, Vector2.zero, size - new Vector2(6f, 4f), Color.white);
            return go;
        }

        private InputField CreateInput(Transform parent, string defaultVal, Vector2 pos, Vector2 size)
        {
            GameObject go = CreatePanel("Input", parent, new Color(0.14f, 0.18f, 0.24f, 1f), blockRaycasts: true);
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
