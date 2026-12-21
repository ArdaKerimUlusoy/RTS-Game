using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;
using RTS.Simulation;

namespace RTS.Gameplay
{
    /// <summary>
    /// In-game HUD, laid out like Age of Empires IV (1920x1080 reference, scales to any resolution):
    /// - TOP BAR: resources with net income per minute (hover = full breakdown), a hanging centre tab with the
    ///   match clock, current season, its progress and the crisis warning; season / event announcements drop down
    ///   from that tab as a ribbon; the bonus sub-event hangs next to it with a "Git" button; speed + MENÜ on the right.
    /// - PLAYER LIST (top-right): compact rows per active slot (army, zones, leader crown); click = focus camera.
    /// - BOTTOM-LEFT: round BİRLİK [U] and İNŞA [H] medallions (+ Geliştir / Göç / Sök) that open an AoE IV
    ///   command card with icon slots, live costs (missing resources in red), production progress and rich tooltips.
    /// - BOTTOM-RIGHT: selection / placement / control-group bar.
    /// - First-unit tutorial for human players, ESC pause menu (with How to Play, speed, dev tools, quit).
    /// Public API kept: Instance, ShowPlayerToast, ShowMonteCarlo; new: ShowEvent, IsPauseMenuOpen.
    /// </summary>
    public class NorthgardHUD : MonoBehaviour
    {
        public static NorthgardHUD Instance { get; private set; }

        /// <summary>True while the ESC menu is open (player input is blocked).</summary>
        public static bool IsPauseMenuOpen { get; private set; }

        private Canvas _canvas;
        private Canvas _overlayCanvas;
        private GameObject _inGameRoot;

        // ---------------------------------------------------------------- top bar
        private class ResChip
        {
            public Text Amount;
            public Text Rate;
        }
        private readonly ResChip[] _resChips = new ResChip[4];
        private Text _topClockText, _topPhaseText, _topNextText, _topFollowText;
        private RectTransform _phaseFill;
        private Image _phaseFillImg;
        private GameObject _followPrev, _followNext;
        private GameObject _resTooltip;
        private Text _resTooltipText;
        private int _hoverRes = -1;
        private int _followTeam = -1;
        private float _topRefresh;
        private readonly Image[] _speedBtnImgs = new Image[3];
        private readonly Button[] _speedBtns = new Button[6];

        /// <summary>True while the single-player ESC pause holds Time.timeScale at 0.</summary>
        public static bool IsTimePaused { get; private set; }

        // sub-event pill (hangs under the bar, right of the centre tab)
        private GameObject _subEventPill;
        private Text _subEventText;

        // event ribbon (drops down from the centre tab)
        private GameObject _eventRoot;
        private CanvasGroup _eventGroup;
        private Image _eventRibbon;
        private Text _eventTitle, _eventBody;
        private float _eventTimer;
        private const float EventDuration = 7.5f;

        // ---------------------------------------------------------------- player list
        private GameObject _scoreRoot;
        private RectTransform _scoreRect;
        private class ScoreRow
        {
            public GameObject Root;
            public Image Stripe;
            public Text Name;
            public Text Stats;
            public Text Intent;
        }
        private readonly ScoreRow[] _scoreRows = new ScoreRow[4];
        private float _scoreRefresh;

        // ---------------------------------------------------------------- command cluster
        private GameObject _cmdRoot;
        private Button _unitBtn, _buildBtn, _upgBtn, _migrateBtn, _salvageBtn;
        private Image _unitBtnImg, _buildBtnImg, _upgBtnImg;
        private enum CmdPage { None, Units, Build, Upgrades }
        private CmdPage _page = CmdPage.None;
        private readonly GameObject[] _pages = new GameObject[4];

        private class CmdSlot
        {
            public int Action;
            public GameObject Root;
            public Image Frame;
            public Image Icon;
            public Text Cost;
            public Text Badge;
        }
        private readonly List<CmdSlot> _slots = new List<CmdSlot>();
        private readonly Dictionary<int, CmdSlot> _slotByAction = new Dictionary<int, CmdSlot>();

        private class ProdRow
        {
            public GameObject Root;
            public Text Label;
            public RectTransform Fill;
            public Image[] Icons;
        }
        private readonly Dictionary<NetworkBuilding, int> _lastQueueCount = new Dictionary<NetworkBuilding, int>();

        // counter ("who beats whom") panel next to the units page
        private GameObject _counterPanel;
        private Text _counterAdvice;
        private int _recommendedRole = -1;
        private float _counterRefresh;

        // captions / badge on the small dock buttons
        private Text _upgBadge;
        private readonly ProdRow[] _prodRows = new ProdRow[2];
        private Text _prodEmpty;

        // tooltip
        private GameObject _tooltipPanel;
        private Text _tooltipTitleText, _tooltipCostText, _tooltipDescText, _tooltipReqText;
        private int _hoveredActionIdx = -1;

        // selection bar (bottom-right)
        private GameObject _selBar;
        private Text _selText;
        private Button _demolishBtn;
        private readonly Image[] _groupPillBgs = new Image[6];
        private readonly Text[] _groupPillTexts = new Text[6];

        // toast
        private GameObject _toastBanner;
        private Image _toastBg;
        private Text _toastText;
        private CanvasGroup _toastGroup;
        private float _toastTimer;
        private const float ToastDuration = 3.8f;

        // victory + monte carlo
        private GameObject _victoryBanner;
        private Text _victoryText;
        private GameObject _mcModal;
        private Text _mcReportText;

        // pause menu
        private GameObject _pauseRoot;
        private Text _pauseTitle, _pauseHint, _pauseVectorsLabel, _pauseCrisisWarnLabel;
        private GameObject _helpPage;
        private Button _pauseMenuBtn, _pauseQuitBtn;
        private int _confirmAction; // 0 none, 1 = main menu armed, 2 = quit armed
        private float _confirmTimer;
        private float _speedBeforePause = 1f;
        private bool _pausedTime;

        // tutorial
        private GameObject _tutRoot;
        private Text _tutText;
        private RectTransform _tutArrow;
        private RectTransform _tutGlow;
        private int _tutStep = -1;          // -1 = not started, 99 = finished
        private Button _tutActionBtn;
        private readonly List<GameObject> _resChipRoots = new List<GameObject>();
        private int _lastUnlockStage = -1;

        // Players who have not finished the guide get the HUD piece by piece (stage = tutorial step).
        private const string TutorialDoneKey = "NOMARA_TutorialDone";
        public static bool TutorialDone
        {
            get => PlayerPrefs.GetInt(TutorialDoneKey, 0) == 1;
            set { PlayerPrefs.SetInt(TutorialDoneKey, value ? 1 : 0); PlayerPrefs.Save(); }
        }
        private const int StageResources = 1, StageBuildBasic = 2, StageUnits = 4, StageBuildAdvanced = 6, StageUpgrades = 7, StageMigrate = 8;
        private int _tutMinUnits = int.MaxValue;
        private int _tutInitialOutposts = -1;
        private int _tutInitialOwnedNodes = -1;
        private float _tutIncomeTimer;
        private float _tutDoneTimer;
        private float _tutPingTimer;

        // selection drag box + League-style enemy target sword reticle
        private RectTransform _selectionBoxRect;
        private RectTransform _swordReticleRect;
        private Image _swordReticleImg;

        private bool _wasMatchReady;

        private static readonly string[] ActionIcons =
        {
            "unit_vanguard", "unit_ranger", "unit_raider",
            "bld_yurt", "bld_outpost", "bld_warcamp", "bld_hearth", "bld_tower",
            "act_migrate", "act_salvage", "upg_shield", "upg_volley", "upg_torch"
        };
        private static readonly string[] ActionNames =
        {
            "Kalkanlı", "Okçu", "Akıncı",
            "Çadır", "Kaynak Kampı", "Savaş Kampı", "Ocak", "Gözcü Kulesi",
            "Göç Et", "Kamp Sök", "Kalkan Duvarı+", "Tepe Oku+", "Meşale+"
        };
        private static readonly string[] ActionKeys = { "Z", "X", "C", "Q", "E", "T", "G", "Y", "R", "V", "", "", "" };

        // =====================================================================
        // LIFECYCLE
        // =====================================================================

        private void Awake()
        {
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            IsPauseMenuOpen = false;
            RTSPlayerController.InputBlocked = false;
            IsTimePaused = false;
        }

        private void Start()
        {
            BuildCanvasHierarchy();
            if (GetComponent<MainMenuUI>() == null) gameObject.AddComponent<MainMenuUI>();
            if (GetComponent<GameplayAlertsUI>() == null) gameObject.AddComponent<GameplayAlertsUI>();
            if (GetComponent<FogOfWar>() == null) gameObject.AddComponent<FogOfWar>();
        }

        public void ShowMonteCarlo()
        {
            int seed = RTSMatchManager.Instance != null ? RTSMatchManager.Instance.MatchSeed : 2026;
            var sum = MonteCarloRunner.RunBatch(400, seed);
            _mcReportText.text = sum.FormatReport();
            _mcModal.SetActive(true);
            _mcModal.transform.SetAsLastSibling();
        }

        public void ShowPlayerToast(string message, bool isError)
        {
            if (_toastBanner == null || string.IsNullOrEmpty(message)) return;
            _toastText.text = message;
            _toastBg.color = isError ? new Color(1f, 0.62f, 0.58f, 1f) : new Color(0.7f, 1f, 0.78f, 1f);
            _toastTimer = ToastDuration;
            _toastGroup.alpha = 1f;
            _toastBanner.SetActive(true);
            if (RTSAudioManager.Instance != null)
            {
                if (isError) RTSAudioManager.Instance.PlayError();
                else if (message.Contains("MUFFALO") || message.Contains("KERVAN") || message.Contains("KÜTÜK") || message.Contains("ALINDI"))
                    RTSAudioManager.Instance.PlayClaimReward();
                else if (message.Contains("kuruldu") || message.Contains("inşa"))
                    RTSAudioManager.Instance.PlayBuild();
            }
        }

        /// <summary>Event announcement (e.g. elimination): routed through GameplayAlertsUI's left slide-in alert.</summary>
        public void ShowEvent(string title, string body, Color color)
        {
            if (GameplayAlertsUI.Instance != null)
            {
                GameplayAlertsUI.Instance.ShowLeftAlert("OLAY", title, body, color);
                if (RTSAudioManager.Instance != null)
                {
                    if (!string.IsNullOrEmpty(title) && title.Contains("SEL"))
                        RTSAudioManager.Instance.PlayFlood();
                    else
                        RTSAudioManager.Instance.PlayEventHorn();
                }
                return;
            }
            if (_eventRoot == null) return;
            _eventTitle.text = title;
            _eventTitle.font = UISkin.PickFont(StripTags(title), true);
            _eventBody.text = body;
            Color rc = Color.Lerp(color, Color.white, 0.15f);
            rc.a = 1f;
            _eventRibbon.color = rc;
            _eventTimer = EventDuration;
            _eventRoot.SetActive(true);
            if (RTSAudioManager.Instance != null)
            {
                if (!string.IsNullOrEmpty(title) && title.Contains("SEL"))
                    RTSAudioManager.Instance.PlayFlood();
                else
                    RTSAudioManager.Instance.PlayEventHorn();
            }
        }

        private static string StripTags(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            return System.Text.RegularExpressions.Regex.Replace(s, "<[^>]*>", "");
        }

        // =====================================================================
        // BUILD
        // =====================================================================

        private void BuildCanvasHierarchy()
        {
            if (FindFirstObjectByType<EventSystem>() == null)
            {
                GameObject es = new GameObject("EventSystem");
                es.AddComponent<EventSystem>();
                es.AddComponent<InputSystemUIInputModule>();
            }

            _canvas = MakeCanvas("RTS_HUDCanvas", 20);
            _overlayCanvas = MakeCanvas("RTS_HUDOverlay", 45); // above the main-menu canvas (40)

            _inGameRoot = UISkin.Node("InGameHUD", _canvas.transform);
            Stretch(_inGameRoot);
            _inGameRoot.SetActive(false);

            BuildPlayerList();
            BuildCommandCluster();
            BuildSelectionBar();
            BuildToast();
            BuildTutorial();
            BuildTopBar();       // after the panels so its tooltips draw on top
            BuildVictory();

            BuildPauseMenu(_overlayCanvas.transform);
            BuildMonteCarloModal(_overlayCanvas.transform);

            // Drag selection box (last = on top)
            GameObject selGo = UISkin.Node("DragSelectionBox", _canvas.transform);
            Image si = selGo.AddComponent<Image>();
            si.color = new Color(0.95f, 0.85f, 0.55f, 0.14f);
            si.raycastTarget = false;
            Outline selOutline = selGo.AddComponent<Outline>();
            selOutline.effectColor = new Color(1f, 0.88f, 0.55f, 0.95f);
            selOutline.effectDistance = new Vector2(1.5f, -1.5f);
            _selectionBoxRect = selGo.GetComponent<RectTransform>();
            _selectionBoxRect.anchorMin = Vector2.zero;
            _selectionBoxRect.anchorMax = Vector2.zero;
            _selectionBoxRect.pivot = Vector2.zero;
            selGo.SetActive(false);

            // League-style crimson crossed-swords attack reticle (hover & click confirm on enemy targets)
            _swordReticleImg = UISkin.Icon("AttackSwordReticle", _canvas.transform, "ico_units", Vector2.zero, new Vector2(34f, 34f), Vector2.zero);
            _swordReticleImg.color = new Color(1f, 0.24f, 0.20f, 0.96f);
            Outline swordOut = _swordReticleImg.gameObject.AddComponent<Outline>();
            swordOut.effectColor = new Color(0f, 0f, 0f, 0.9f);
            swordOut.effectDistance = new Vector2(1.5f, -1.5f);
            _swordReticleRect = _swordReticleImg.rectTransform;
            _swordReticleRect.gameObject.SetActive(false);
        }

        private Canvas MakeCanvas(string name, int order)
        {
            GameObject canvasGo = new GameObject(name);
            canvasGo.transform.SetParent(transform, false);
            Canvas c = canvasGo.AddComponent<Canvas>();
            c.renderMode = RenderMode.ScreenSpaceOverlay;
            c.sortingOrder = order;
            CanvasScaler scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;
            canvasGo.AddComponent<GraphicRaycaster>();
            return c;
        }

        private static void Stretch(GameObject go)
        {
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        private static Image Panel(string name, Transform parent, string sprite, Vector2 anchor, Vector2 pivot, Vector2 pos, Vector2 size,
                                   bool raycast = false)
        {
            Image p = UISkin.Panel(name, parent, sprite, Color.white, raycast);
            UISkin.Rect(p.gameObject, anchor, anchor, pivot, pos, size);
            return p;
        }

        private static Text Txt(Transform parent, string content, int size, Color color, TextAnchor align, Vector2 anchor, Vector2 pivot,
                                Vector2 pos, Vector2 dims, bool title = false, bool outline = true)
        {
            Text t = UISkin.LabelAt(parent, content, size, FontStyle.Normal, align, color, anchor, pivot, pos, dims, outline);
            if (title) UISkin.AsTitle(t);
            return t;
        }

        private static Image Flat(string name, Transform parent, Color c, Vector2 anchor, Vector2 pivot, Vector2 pos, Vector2 size)
        {
            GameObject go = UISkin.Node(name, parent);
            UISkin.Rect(go, anchor, anchor, pivot, pos, size);
            Image img = go.AddComponent<Image>();
            img.color = c;
            img.raycastTarget = false;
            return img;
        }

        // ---------------------------------------------------------------- TOP BAR
        private void BuildTopBar()
        {
            Image bar = UISkin.Panel("AoE_TopBar", _inGameRoot.transform, "bar_top", Color.white, raycast: true);
            UISkin.Rect(bar.gameObject, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), Vector2.zero, new Vector2(0f, 56f));
            RectTransform brt = bar.rectTransform;
            brt.anchorMin = new Vector2(0f, 1f);
            brt.anchorMax = new Vector2(1f, 1f);
            Transform b = bar.transform;

            string[] icons = { "res_food", "res_wood", "res_gold", "res_pop" };
            for (int k = 0; k < 4; k++)
            {
                int idx = k;
                GameObject chip = UISkin.Node($"ResChip_{k}", b);
                UISkin.Rect(chip, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(10f + k * 170f, -6f), new Vector2(166f, 44f));
                Image hit = chip.AddComponent<Image>();
                hit.color = new Color(0f, 0f, 0f, 0f);
                UISkin.Icon("Icon", chip.transform, icons[k], new Vector2(22f, 0f), new Vector2(38f, 38f), new Vector2(0f, 0.5f));
                Text amount = Txt(chip.transform, "0", 22, UISkin.TextLight, TextAnchor.MiddleLeft,
                    new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(46f, 7f), new Vector2(118f, 28f));
                amount.fontStyle = FontStyle.Bold;
                Text rate = Txt(chip.transform, "", 13, new Color(0.6f, 0.92f, 0.55f), TextAnchor.MiddleLeft,
                    new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(47f, -13f), new Vector2(118f, 18f));
                _resChips[k] = new ResChip { Amount = amount, Rate = rate };
                _resChipRoots.Add(chip);
                UISkin.Hover(chip, () => _hoverRes = idx, () => { if (_hoverRes == idx) _hoverRes = -1; });
            }

            // Centre clock & season block embedded cleanly inside the top bar (no overlapping hanging box)
            GameObject centerInfo = UISkin.Node("CenterInfo", b);
            UISkin.Rect(centerInfo, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(480f, 52f));
            Transform t = centerInfo.transform;
            UISkin.Icon("ClockIcon", t, "ico_time", new Vector2(-196f, -15f), new Vector2(18f, 18f), new Vector2(0.5f, 1f));
            _topClockText = Txt(t, "00:00", 19, UISkin.Gold, TextAnchor.MiddleLeft, new Vector2(0.5f, 1f), new Vector2(0f, 0.5f),
                new Vector2(-182f, -15f), new Vector2(68f, 24f), title: true);
            _topPhaseText = Txt(t, "", 14, UISkin.TextLight, TextAnchor.MiddleLeft, new Vector2(0.5f, 1f), new Vector2(0f, 0.5f),
                new Vector2(-108f, -15f), new Vector2(340f, 22f));
            _topPhaseText.horizontalOverflow = HorizontalWrapMode.Overflow;
            Image track = Flat("PhaseTrack", t, new Color(0.05f, 0.06f, 0.08f, 0.95f), new Vector2(0.5f, 1f), new Vector2(0.5f, 0.5f),
                new Vector2(0f, -50f), new Vector2(250f, 4f));
            _phaseFillImg = Flat("PhaseFill", track.transform, UISkin.Gold, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), Vector2.zero, new Vector2(0f, 4f));
            _phaseFill = _phaseFillImg.rectTransform;
            _phaseFill.anchorMin = new Vector2(0f, 0f);
            _phaseFill.anchorMax = new Vector2(0f, 1f);
            _phaseFill.sizeDelta = new Vector2(0f, 0f);
            track.gameObject.SetActive(false); // flat HUD
            _topNextText = Txt(t, "", 12, UISkin.TextMuted, TextAnchor.MiddleCenter, new Vector2(0.5f, 1f), new Vector2(0.5f, 0.5f),
                new Vector2(0f, -38f), new Vector2(460f, 18f));
            _topNextText.horizontalOverflow = HorizontalWrapMode.Overflow;

            // Legacy fallback event ribbon (only used if GameplayAlertsUI is absent)
            _eventRoot = UISkin.Node("EventRibbon", _inGameRoot.transform);
            UISkin.Rect(_eventRoot, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -68f), new Vector2(760f, 150f));
            _eventGroup = _eventRoot.AddComponent<CanvasGroup>();
            _eventGroup.blocksRaycasts = false;
            _eventGroup.interactable = false;
            Image bodyPanel = Panel("EventBody", _eventRoot.transform, "panel_dark", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -26f), new Vector2(700f, 112f));
            _eventBody = Txt(bodyPanel.transform, "", 14, UISkin.TextLight, TextAnchor.MiddleCenter, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0f, -12f), new Vector2(660f, 80f));
            _eventBody.lineSpacing = 1.05f;
            _eventRibbon = Panel("Ribbon", _eventRoot.transform, "ribbon", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), Vector2.zero, new Vector2(760f, 50f));
            _eventTitle = Txt(_eventRibbon.transform, "", 22, Color.white, TextAnchor.MiddleCenter, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0f, 1f), new Vector2(640f, 36f), title: true);
            Shadow ts = _eventTitle.gameObject.AddComponent<Shadow>();
            ts.effectColor = new Color(0f, 0f, 0f, 0.9f);
            ts.effectDistance = new Vector2(2f, -2f);
            _eventRoot.SetActive(false);

            // Bonus sub-event pill (cleanly under the top bar, left of PlayerList)
            Image pill = Panel("SubEventPill", _inGameRoot.transform, "panel_dark", new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-382f, -64f),
                new Vector2(360f, 44f), raycast: true);
            _subEventPill = pill.gameObject;
            UISkin.Icon("Icon", pill.transform, "ico_event", new Vector2(22f, 0f), new Vector2(28f, 28f), new Vector2(0f, 0.5f));
            _subEventText = Txt(pill.transform, "", 13, new Color(1f, 0.92f, 0.68f), TextAnchor.MiddleLeft, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(40f, 0f), new Vector2(250f, 38f));
            _subEventText.horizontalOverflow = HorizontalWrapMode.Wrap;
            _subEventText.lineSpacing = 0.95f;
            Button go = UISkin.Button(pill.transform, "Git", new Vector2(-8f, 0f), new Vector2(58f, 28f), () =>
            {
                if (RTSCameraController.Instance != null && RTSMatchManager.Instance != null)
                    RTSCameraController.Instance.FocusWorldPoint(RTSMatchManager.Instance.ClimateNet.Value.SubEventWorldPos);
            }, primary: true, fontSize: 14, anchor: new Vector2(1f, 0.5f));
            ((RectTransform)go.transform).pivot = new Vector2(1f, 0.5f);
            _subEventPill.SetActive(false);

            // Right: follow (spectator), speed, MENÜ
            _topFollowText = Txt(b, "", 15, UISkin.TextLight, TextAnchor.MiddleRight, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(-316f, 0f), new Vector2(250f, 30f));
            _followPrev = UISkin.Button(b, "<", new Vector2(-582f, 0f), new Vector2(28f, 28f), () => CycleFollow(-1), fontSize: 13,
                anchor: new Vector2(1f, 0.5f)).gameObject;
            _followNext = UISkin.Button(b, ">", new Vector2(-296f, 0f), new Vector2(28f, 28f), () => CycleFollow(1), fontSize: 13,
                anchor: new Vector2(1f, 0.5f)).gameObject;
            float[] speeds = { 1f, 2f, 4f };
            for (int s = 0; s < 3; s++)
            {
                float sp = speeds[s];
                Button sb = UISkin.Button(b, $"{sp:0}x", new Vector2(-252f + s * 44f, 0f), new Vector2(40f, 30f), () => SetGameSpeed(sp), fontSize: 13,
                    anchor: new Vector2(1f, 0.5f));
                _speedBtnImgs[s] = sb.GetComponent<Image>();
                _speedBtns[s] = sb;
            }
            Button menu = UISkin.Button(b, "MENÜ", new Vector2(-72f, 0f), new Vector2(120f, 34f), () => SetPauseMenu(true), primary: true, fontSize: 15,
                anchor: new Vector2(1f, 0.5f));

            _resTooltip = Panel("ResourceTooltip", _inGameRoot.transform, "panel_dark", new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(10f, -64f), new Vector2(480f, 236f)).gameObject;
            _resTooltipText = Txt(_resTooltip.transform, "", 14, UISkin.TextLight, TextAnchor.UpperLeft, new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(20f, -16f), new Vector2(440f, 210f));
            _resTooltipText.lineSpacing = 1.08f;
            _resTooltip.SetActive(false);
        }

        private void SetGameSpeed(float s)
        {
            // Only the host may change the speed; it is synced to every player through RTSMatchManager.GameSpeed
            RTSMatchManager mgr = RTSMatchManager.Instance;
            if (mgr == null || !mgr.IsSpawned) return;
            if (!mgr.IsServer)
            {
                ShowPlayerToast("Oyun hızını sadece lobi kurucusu değiştirebilir.", true);
                return;
            }
            mgr.ServerSetGameSpeed(s);
            _speedBeforePause = s;
        }

        // ---------------------------------------------------------------- PLAYER LIST
        private void BuildPlayerList()
        {
            Image p = Panel("PlayerList", _inGameRoot.transform, "panel_dark", new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-10f, -64f),
                new Vector2(360f, 150f));
            _scoreRoot = p.gameObject;
            _scoreRect = p.rectTransform;
            Txt(p.transform, "OYUNCULAR", 13, UISkin.GoldDim, TextAnchor.MiddleLeft, new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(16f, -8f), new Vector2(200f, 20f), title: true);
            for (int i = 0; i < 4; i++)
            {
                int team = i;
                GameObject row = UISkin.Node($"Row{i}", p.transform);
                UISkin.Rect(row, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(10f, -30f - i * 30f), new Vector2(340f, 28f));
                Image hit = row.AddComponent<Image>();
                hit.color = new Color(1f, 1f, 1f, 0.03f);
                Button rb = row.AddComponent<Button>();
                rb.targetGraphic = hit;
                rb.onClick.AddListener(() =>
                {
                    NetworkBuilding th = RTSPlayerController.FindTeamTownHall(team);
                    if (th != null && RTSCameraController.Instance != null) RTSCameraController.Instance.FocusWorldPoint(th.transform.position);
                    else FocusTeamScoutOrArmy(team);
                });
                Image stripe = Flat("Stripe", row.transform, RTSTeamColors.GetColor(i), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, -3f), new Vector2(5f, 22f));
                Text name = Txt(row.transform, "", 14, UISkin.TextLight, TextAnchor.MiddleLeft, new Vector2(0f, 1f), new Vector2(0f, 1f),
                    new Vector2(12f, -1f), new Vector2(170f, 24f));
                name.horizontalOverflow = HorizontalWrapMode.Overflow;
                Text stats = Txt(row.transform, "", 13, UISkin.TextLight, TextAnchor.MiddleRight, new Vector2(1f, 1f), new Vector2(1f, 1f),
                    new Vector2(-4f, -1f), new Vector2(140f, 24f));
                Text intent = Txt(row.transform, "", 11, new Color(0.62f, 0.82f, 0.94f), TextAnchor.MiddleLeft, new Vector2(0f, 1f), new Vector2(0f, 1f),
                    new Vector2(12f, -22f), new Vector2(326f, 16f));
                intent.horizontalOverflow = HorizontalWrapMode.Overflow;
                _scoreRows[i] = new ScoreRow { Root = row, Stripe = stripe, Name = name, Stats = stats, Intent = intent };
            }
        }

        // ---------------------------------------------------------------- COMMAND CLUSTER (bottom-left)
        private void BuildCommandCluster()
        {
            _cmdRoot = UISkin.Node("CommandCluster", _inGameRoot.transform);
            Stretch(_cmdRoot);
            Transform r = _cmdRoot.transform;
            Vector2 bl = Vector2.zero;

            // Clean sharp tactical dock matching the top bar (no bubbly circles or radial blur)
            Image dock = Panel("CommandDock", r, "panel_dark", bl, bl, new Vector2(14f, 14f), new Vector2(224f, 176f), raycast: true);
            Transform dt = dock.transform;

            _unitBtn = UISkin.RoundButton(dt, "ico_units", new Vector2(58f, 62f), 84f, () => TogglePage(CmdPage.Units), bl, "BİRLİK [U]", 13);
            _buildBtn = UISkin.RoundButton(dt, "ico_build", new Vector2(166f, 62f), 84f, () => TogglePage(CmdPage.Build), bl, "İNŞA [H]", 13);
            _upgBtn = UISkin.RoundButton(dt, "ico_upgrade", new Vector2(44f, 140f), 54f, () => TogglePage(CmdPage.Upgrades), bl);
            _migrateBtn = UISkin.RoundButton(dt, "act_migrate", new Vector2(112f, 140f), 54f, () => TriggerHumanDeckAction(8), bl);
            _salvageBtn = UISkin.RoundButton(dt, "act_salvage", new Vector2(180f, 140f), 54f, () => TriggerHumanDeckAction(9), bl);
            DockCaption(_upgBtn, "GELİŞTİR");
            DockCaption(_migrateBtn, "GÖÇ [R]");
            DockCaption(_salvageBtn, "SÖK [V]");
            Image ub = Flat("UpgBadge", _upgBtn.transform, new Color(0.85f, 0.22f, 0.16f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 0.5f), new Vector2(-4f, -4f), new Vector2(20f, 20f));
            _upgBadge = Txt(ub.transform, "", 12, Color.white, TextAnchor.MiddleCenter, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(20f, 20f));
            _upgBadge.fontStyle = FontStyle.Bold;
            ub.gameObject.SetActive(false);
            _unitBtnImg = _unitBtn.GetComponent<Image>();
            _buildBtnImg = _buildBtn.GetComponent<Image>();
            _upgBtnImg = _upgBtn.GetComponent<Image>();
            UISkin.Hover(_upgBtn.gameObject, () => _hoveredActionIdx = 100, () => { if (_hoveredActionIdx == 100) _hoveredActionIdx = -1; });
            UISkin.Hover(_migrateBtn.gameObject, () => _hoveredActionIdx = 8, () => { if (_hoveredActionIdx == 8) _hoveredActionIdx = -1; });
            UISkin.Hover(_salvageBtn.gameObject, () => _hoveredActionIdx = 9, () => { if (_hoveredActionIdx == 9) _hoveredActionIdx = -1; });
            UISkin.Hover(_unitBtn.gameObject, () => _hoveredActionIdx = 101, () => { if (_hoveredActionIdx == 101) _hoveredActionIdx = -1; });
            UISkin.Hover(_buildBtn.gameObject, () => _hoveredActionIdx = 102, () => { if (_hoveredActionIdx == 102) _hoveredActionIdx = -1; });

            _pages[(int)CmdPage.Units] = BuildPage("BİRLİK ÜRET", "Ana Kamp ve Savaş Kampı'nda yetişir", new[] { 0, 1, 2 }, 310f);
            _pages[(int)CmdPage.Build] = BuildPage("İNŞA ET", "Tıkla, sonra haritada yer seç", new[] { 3, 4, 5, 6, 7 }, 0f);
            _pages[(int)CmdPage.Upgrades] = BuildPage("GELİŞTİRMELER", "Savaş Kampı gerekir, kalıcı", new[] { 10, 11, 12 }, 0f);

            // Production queue block on the units page
            Transform up = _pages[(int)CmdPage.Units].transform;
            Txt(up, "ÜRETİM SIRASI", 13, UISkin.GoldDim, TextAnchor.MiddleLeft, new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(342f, -40f), new Vector2(260f, 20f), title: true);
            for (int i = 0; i < 2; i++)
            {
                GameObject rowGo = UISkin.Node($"Prod{i}", up);
                UISkin.Rect(rowGo, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(342f, -62f - i * 54f), new Vector2(270f, 50f));
                Text lbl = Txt(rowGo.transform, "", 13, UISkin.TextLight, TextAnchor.MiddleLeft, new Vector2(0f, 1f), new Vector2(0f, 1f),
                    Vector2.zero, new Vector2(270f, 18f));
                lbl.horizontalOverflow = HorizontalWrapMode.Overflow;
                // queue: [training now, big] [next] [next] [next]
                Image[] icons = new Image[4];
                for (int q = 0; q < 4; q++)
                {
                    float sz = q == 0 ? 30f : 24f;
                    float x = q == 0 ? 15f : 46f + (q - 1) * 28f;
                    Image slotBg = Flat("QSlot" + q, rowGo.transform, new Color(0.04f, 0.05f, 0.07f, 0.9f), new Vector2(0f, 1f), new Vector2(0.5f, 0.5f),
                        new Vector2(x, -34f), new Vector2(sz + 2f, sz + 2f));
                    icons[q] = UISkin.Icon("QIcon" + q, slotBg.transform, "unit_vanguard", Vector2.zero, new Vector2(sz - 2f, sz - 2f));
                }
                Image track = Flat("Track", rowGo.transform, new Color(0.04f, 0.05f, 0.07f, 0.95f), new Vector2(0f, 1f), new Vector2(0f, 1f),
                    new Vector2(134f, -30f), new Vector2(130f, 9f));
                Image fill = Flat("Fill", track.transform, new Color(0.55f, 0.88f, 0.48f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), Vector2.zero, Vector2.zero);
                RectTransform frt = fill.rectTransform;
                frt.anchorMin = new Vector2(0f, 0f);
                frt.anchorMax = new Vector2(0f, 1f);
                _prodRows[i] = new ProdRow { Root = rowGo, Label = lbl, Fill = frt, Icons = icons };
            }
            _prodEmpty = Txt(up, "Sırada birlik yok.\nBir birliğe tıkla (en fazla 4 sıraya girer).\nBüyük simge: şu an yetişen, küçükler: sıradakiler.", 12, UISkin.TextMuted, TextAnchor.UpperLeft,
                new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(342f, -66f), new Vector2(270f, 70f));

            BuildCounterPanel();

            // Tooltip (above the command dock)
            _tooltipPanel = Panel("CommandTooltip", _cmdRoot.transform, "panel_dark", bl, Vector2.zero, new Vector2(14f, 204f), new Vector2(640f, 154f)).gameObject;
            _tooltipTitleText = Txt(_tooltipPanel.transform, "", 16, UISkin.Gold, TextAnchor.MiddleLeft, new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(18f, -12f), new Vector2(604f, 24f), title: false);
            _tooltipTitleText.fontStyle = FontStyle.Bold;
            _tooltipCostText = Txt(_tooltipPanel.transform, "", 12, new Color(0.82f, 0.9f, 0.98f), TextAnchor.MiddleLeft, new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(18f, -38f), new Vector2(604f, 20f));
            _tooltipDescText = Txt(_tooltipPanel.transform, "", 13, UISkin.TextLight, TextAnchor.UpperLeft, new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(18f, -62f), new Vector2(604f, 56f));
            _tooltipReqText = Txt(_tooltipPanel.transform, "", 13, new Color(0.55f, 0.95f, 0.65f), TextAnchor.MiddleLeft, new Vector2(0f, 0f), new Vector2(0f, 0f),
                new Vector2(18f, 10f), new Vector2(604f, 22f));
            _tooltipPanel.SetActive(false);
        }

        private static void DockCaption(Button b, string caption)
        {
            Image strip = Flat("CaptionStrip", b.transform, new Color(0.03f, 0.04f, 0.05f, 0.78f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
                new Vector2(0f, 3f), new Vector2(50f, 13f));
            Text t = Txt(strip.transform, caption, 10, UISkin.Gold, TextAnchor.MiddleCenter, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(60f, 13f));
            t.fontStyle = FontStyle.Bold;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
        }

        // "Who beats whom" + what to build against the enemy army you have seen
        private void BuildCounterPanel()
        {
            Image p = Panel("CounterPanel", _cmdRoot.transform, "panel_dark", Vector2.zero, Vector2.zero, new Vector2(894f, 14f), new Vector2(250f, 176f), raycast: true);
            _counterPanel = p.gameObject;
            Transform t = p.transform;
            Txt(t, "KİM KİMİ YENER?", 14, UISkin.Gold, TextAnchor.MiddleLeft, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(14f, -10f), new Vector2(224f, 20f), title: true);
            string[] icons = { "unit_vanguard", "unit_raider", "unit_ranger" };
            string[] lines =
            {
                "<b>Kalkanlı</b> Akıncı'yı yener",
                "<b>Akıncı</b> Okçu ve binaları yener",
                "<b>Okçu</b> Kalkanlı'yı yener"
            };
            for (int i = 0; i < 3; i++)
            {
                UISkin.Icon("CIcon" + i, t, icons[i], new Vector2(26f, -46f - i * 28f), new Vector2(24f, 24f), new Vector2(0f, 1f));
                Text l = Txt(t, lines[i], 13, UISkin.TextLight, TextAnchor.MiddleLeft, new Vector2(0f, 1f), new Vector2(0f, 1f),
                    new Vector2(44f, -36f - i * 28f), new Vector2(206f, 22f));
                l.horizontalOverflow = HorizontalWrapMode.Overflow;
            }
            _counterAdvice = Txt(t, "", 13, new Color(1f, 0.92f, 0.68f), TextAnchor.MiddleLeft, new Vector2(0f, 0f), new Vector2(0f, 0f),
                new Vector2(14f, 8f), new Vector2(230f, 42f));
            _counterPanel.SetActive(false);
        }

        private static int CounterOf(int role) => role == (int)UnitType.Ranger ? (int)UnitType.Raider
                                                 : role == (int)UnitType.Raider ? (int)UnitType.Vanguard
                                                 : (int)UnitType.Ranger;

        private void RefreshCounterAdvice(int myTeam)
        {
            _counterRefresh -= Time.unscaledDeltaTime;
            if (_counterRefresh > 0f) return;
            _counterRefresh = 0.5f;

            int[] seen = new int[3];
            int total = 0;
            for (int u = 0; u < NetworkUnit.AllUnits.Count; u++)
            {
                NetworkUnit unit = NetworkUnit.AllUnits[u];
                if (unit == null || !unit.IsSpawned || unit.IsScout.Value) continue;
                if (!TeamRelations.AreEnemies(myTeam, unit.OwnerTeamId.Value)) continue;
                if (FogOfWar.IsHidden(unit)) continue; // only what you can actually see
                int r = (int)unit.Role;
                if (r < 0 || r > 2) continue;
                seen[r]++;
                total++;
            }
            if (total == 0)
            {
                _recommendedRole = -1;
                _counterAdvice.text = "<color=#A8A296>Düşman ordusunu görünce ne üretmen gerektiğini burada söyleyeceğim.</color>";
                return;
            }
            int top = 0;
            for (int r = 1; r < 3; r++) if (seen[r] > seen[top]) top = r;
            _recommendedRole = CounterOf(top);
            _counterAdvice.text = $"Düşmanda çok <b>{BattleFeedUI.UnitName(top, false)}</b> var ({seen[top]}/{total})\n" +
                                  $"<color=#9BE38A>Önerilen: <b>{BattleFeedUI.UnitName(_recommendedRole, false)}</b></color>";
        }

        private GameObject BuildPage(string title, string sub, int[] actions, float extraWidth)
        {
            float w = 28f + actions.Length * 100f + extraWidth;
            Image page = Panel("CmdPage_" + title, _cmdRoot.transform, "frame_wood", Vector2.zero, Vector2.zero, new Vector2(248f, 14f), new Vector2(w, 176f), raycast: true);
            Transform t = page.transform;
            Txt(t, title, 16, UISkin.Gold, TextAnchor.MiddleLeft, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(18f, -12f), new Vector2(260f, 22f), title: true);
            Txt(t, sub, 12, UISkin.TextMuted, TextAnchor.MiddleRight, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-18f, -13f), new Vector2(w - 220f, 20f));
            for (int i = 0; i < actions.Length; i++)
            {
                int action = actions[i];
                GameObject root = UISkin.Node("Slot_" + action, t);
                UISkin.Rect(root, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(18f + i * 100f, -38f), new Vector2(90f, 90f));
                Image frame = root.AddComponent<Image>();
                frame.sprite = UISkin.Get("slot_frame");
                frame.type = Image.Type.Sliced;
                frame.raycastTarget = true;
                Button btn = root.AddComponent<Button>();
                btn.targetGraphic = frame;
                ColorBlock cb = btn.colors;
                cb.highlightedColor = new Color(1.2f, 1.15f, 1.05f);
                cb.colorMultiplier = 1.25f;
                btn.colors = cb;
                btn.onClick.AddListener(() => TriggerHumanDeckAction(action));
                Image icon = UISkin.Icon("Icon", root.transform, ActionIcons[action], new Vector2(0f, 2f), new Vector2(62f, 62f));
                if (!string.IsNullOrEmpty(ActionKeys[action]))
                {
                    Image kb = Flat("Key", root.transform, new Color(0.05f, 0.06f, 0.08f, 0.92f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(5f, -5f), new Vector2(20f, 20f));
                    Txt(kb.transform, ActionKeys[action], 13, UISkin.Gold, TextAnchor.MiddleCenter, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                        Vector2.zero, new Vector2(20f, 20f)).fontStyle = FontStyle.Bold;
                }
                Text badge = Txt(root.transform, "", 13, Color.white, TextAnchor.LowerRight, new Vector2(1f, 0f), new Vector2(1f, 0f),
                    new Vector2(-6f, 4f), new Vector2(60f, 20f));
                badge.fontStyle = FontStyle.Bold;
                Text cost = Txt(t, "", 12, UISkin.TextLight, TextAnchor.UpperCenter, new Vector2(0f, 1f), new Vector2(0f, 1f),
                    new Vector2(18f + i * 100f - 5f, -130f), new Vector2(100f, 34f));
                cost.lineSpacing = 0.95f;
                UISkin.Hover(root, () => _hoveredActionIdx = action, () => { if (_hoveredActionIdx == action) _hoveredActionIdx = -1; });

                CmdSlot s = new CmdSlot { Action = action, Root = root, Frame = frame, Icon = icon, Cost = cost, Badge = badge };
                _slots.Add(s);
                _slotByAction[action] = s;
            }
            page.gameObject.SetActive(false);
            return page.gameObject;
        }

        private void TogglePage(CmdPage p)
        {
            SetPage(_page == p ? CmdPage.None : p);
        }

        private void SetPage(CmdPage p)
        {
            _page = p;
            for (int i = 1; i < _pages.Length; i++)
                if (_pages[i] != null && _pages[i].activeSelf != (i == (int)p)) _pages[i].SetActive(i == (int)p);
            if (_counterPanel != null && _counterPanel.activeSelf != (p == CmdPage.Units)) _counterPanel.SetActive(p == CmdPage.Units);
            Sprite on = UISkin.Get("btn_round_active"), off = UISkin.Get("btn_round");
            if (on != null && off != null)
            {
                _unitBtnImg.sprite = p == CmdPage.Units ? on : off;
                _buildBtnImg.sprite = p == CmdPage.Build ? on : off;
                _upgBtnImg.sprite = p == CmdPage.Upgrades ? on : off;
            }
        }

        // ---------------------------------------------------------------- SELECTION BAR (bottom-right)
        private void BuildSelectionBar()
        {
            Image bar = Panel("SelectionBar", _inGameRoot.transform, "panel_dark", new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-12f, 14f),
                new Vector2(760f, 64f), raycast: true);
            _selBar = bar.gameObject;
            _selText = Txt(bar.transform, "", 14, UISkin.TextLight, TextAnchor.MiddleLeft, new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(18f, -8f), new Vector2(724f, 24f));
            _selText.horizontalOverflow = HorizontalWrapMode.Overflow;
            Txt(bar.transform, "Gruplar", 12, UISkin.TextMuted, TextAnchor.MiddleLeft, new Vector2(0f, 0f), new Vector2(0f, 0f),
                new Vector2(18f, 8f), new Vector2(60f, 22f));
            for (int g = 0; g < 6; g++)
            {
                int groupNum = g + 1;
                Button pill = UISkin.Button(bar.transform, $"{groupNum}", new Vector2(110f + g * 52f, 19f), new Vector2(48f, 24f), () =>
                {
                    if (RTSPlayerController.Instance != null) RTSPlayerController.Instance.RecallControlGroup(groupNum);
                }, fontSize: 12, anchor: new Vector2(0f, 0f));
                _groupPillBgs[g] = pill.GetComponent<Image>();
                _groupPillTexts[g] = pill.GetComponentInChildren<Text>();
            }
            _demolishBtn = UISkin.Button(bar.transform, "YIK (+%50 İade) [Del]", new Vector2(-14f, -18f), new Vector2(180f, 26f), () =>
            {
                if (RTSPlayerController.Instance != null && RTSMatchManager.Instance != null)
                    RTSPlayerController.Instance.DemolishSelectedBuilding(RTSMatchManager.Instance.GetLocalPlayerTeamId());
            }, tint: new Color(0.62f, 0.24f, 0.22f), fontSize: 12, anchor: new Vector2(1f, 1f));
            ((RectTransform)_demolishBtn.transform).pivot = new Vector2(1f, 0.5f);
            _demolishBtn.gameObject.SetActive(false);

            Txt(bar.transform, "Shift+1..9: grup ata, F: tüm ordu, Boşluk: Ana Kamp", 12, UISkin.TextMuted, TextAnchor.MiddleRight,
                new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-16f, 8f), new Vector2(330f, 22f));
            _selBar.SetActive(false);
        }

        // ---------------------------------------------------------------- TOAST
        private void BuildToast()
        {
            Image t = Panel("PlayerActionToast", _inGameRoot.transform, "panel_dark", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -132f),
                new Vector2(580f, 38f));
            _toastBanner = t.gameObject;
            _toastBg = t;
            _toastGroup = _toastBanner.AddComponent<CanvasGroup>();
            _toastGroup.blocksRaycasts = false;
            _toastGroup.interactable = false;
            _toastText = Txt(t.transform, "", 14, UISkin.TextLight, TextAnchor.MiddleCenter, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(550f, 34f));
            _toastText.fontStyle = FontStyle.Bold;
            _toastBanner.SetActive(false);
        }

        // ---------------------------------------------------------------- TUTORIAL
        private void BuildTutorial()
        {
            _tutGlow = UISkin.Icon("TutGlow", _cmdRoot.transform, "ring_glow", Vector2.zero, new Vector2(120f, 120f), Vector2.zero).rectTransform;
            _tutGlow.gameObject.SetActive(false);
            _tutArrow = UISkin.Icon("TutArrow", _cmdRoot.transform, "tut_arrow", Vector2.zero, new Vector2(36f, 44f), Vector2.zero).rectTransform;
            _tutArrow.gameObject.SetActive(false);

            Image card = Panel("TutorialCard", _cmdRoot.transform, "frame_wood", Vector2.zero, Vector2.zero, new Vector2(14f, 204f), new Vector2(540f, 150f), raycast: true);
            _tutRoot = card.gameObject;
            UISkin.Icon("Scroll", card.transform, "ico_scroll", new Vector2(32f, -38f), new Vector2(34f, 34f), new Vector2(0f, 1f));
            Txt(card.transform, "REHBER", 13, UISkin.GoldDim, TextAnchor.MiddleLeft, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(58f, -14f),
                new Vector2(200f, 18f), title: true);
            _tutText = Txt(card.transform, "", 17, UISkin.TextLight, TextAnchor.UpperLeft, new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(58f, -34f), new Vector2(460f, 108f));
            _tutText.lineSpacing = 1.08f;
            Button skip = UISkin.Button(card.transform, "Kapat", new Vector2(-12f, -12f), new Vector2(68f, 24f), () => SetTutorialStep(99), fontSize: 12,
                anchor: new Vector2(1f, 1f));
            ((RectTransform)skip.transform).pivot = new Vector2(1f, 1f);
            _tutActionBtn = UISkin.Button(card.transform, "KERVANI YERLEŞTİR", new Vector2(-12f, 12f), new Vector2(200f, 36f), () =>
            {
                RTSMatchManager m = RTSMatchManager.Instance;
                if (m == null) return;
                NetworkBuilding th = RTSPlayerController.FindTeamTownHall(m.GetLocalPlayerTeamId());
                if (th != null && RTSCameraController.Instance != null) RTSCameraController.Instance.FocusWorldPoint(th.transform.position);
                TriggerHumanDeckAction(8);
            }, primary: true, fontSize: 15, anchor: new Vector2(1f, 0f));
            ((RectTransform)_tutActionBtn.transform).pivot = new Vector2(1f, 0f);
            _tutActionBtn.gameObject.SetActive(false);
            _tutRoot.SetActive(false);
        }

        // ---------------------------------------------------------------- VICTORY
        private void BuildVictory()
        {
            Image v = Panel("VictoryBanner", _inGameRoot.transform, "frame_wood", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, 60f),
                new Vector2(860f, 230f), raycast: true);
            _victoryBanner = v.gameObject;
            _victoryText = Txt(v.transform, "", 30, UISkin.Gold, TextAnchor.MiddleCenter, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0f, 18f), new Vector2(800f, 120f));
            _victoryText.font = UISkin.TitleFont;
            UISkin.Button(v.transform, "ANA MENÜYE DÖN", new Vector2(0f, -76f), new Vector2(280f, 50f), () =>
            {
                if (MainMenuUI.Instance != null) MainMenuUI.Instance.ReturnToMainMenu(null);
            }, primary: true, fontSize: 17);
            _victoryBanner.SetActive(false);
        }

        // ---------------------------------------------------------------- PAUSE MENU (ESC)
        private void BuildPauseMenu(Transform parent)
        {
            _pauseRoot = UISkin.Node("PauseMenu", parent);
            Stretch(_pauseRoot);
            Image dim = _pauseRoot.AddComponent<Image>();
            dim.color = new Color(0.02f, 0.03f, 0.05f, 0.62f);
            dim.raycastTarget = true;

            Image p = Panel("PausePanel", _pauseRoot.transform, "frame_wood", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero,
                new Vector2(480f, 760f), raycast: true);
            Transform t = p.transform;
            _pauseTitle = Txt(t, "OYUN DURAKLATILDI", 28, UISkin.Gold, TextAnchor.MiddleCenter, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -30f), new Vector2(440f, 40f), title: true);

            float y = -118f;
            const float step = 58f;
            UISkin.Button(t, "OYUNA DEVAM", new Vector2(0f, y), new Vector2(360f, 50f), () => SetPauseMenu(false), primary: true, fontSize: 18,
                anchor: new Vector2(0.5f, 1f));
            UISkin.Button(t, "NASIL OYNANIR", new Vector2(0f, y - step), new Vector2(360f, 46f), () => _helpPage.SetActive(!_helpPage.activeSelf),
                fontSize: 16, anchor: new Vector2(0.5f, 1f));

            Txt(t, "OYUN HIZI", 13, UISkin.GoldDim, TextAnchor.MiddleLeft, new Vector2(0.5f, 1f), new Vector2(0f, 0.5f), new Vector2(-180f, y - step * 2f),
                new Vector2(140f, 22f), title: true);
            float[] speeds = { 1f, 2f, 4f };
            for (int s = 0; s < 3; s++)
            {
                float sp = speeds[s];
                _speedBtns[3 + s] = UISkin.Button(t, $"{sp:0}x", new Vector2(18f + s * 62f, y - step * 2f), new Vector2(56f, 40f), () => SetGameSpeed(sp), fontSize: 15,
                    anchor: new Vector2(0.5f, 1f));
            }

            Button vec = UISkin.Button(t, "TAKTİK OKLARI: AÇIK", new Vector2(0f, y - step * 3f), new Vector2(360f, 44f), () =>
            {
                if (TacticalVisualDirector.Instance == null) return;
                TacticalVisualDirector.Instance.ShowTacticalVectors = !TacticalVisualDirector.Instance.ShowTacticalVectors;
            }, fontSize: 15, anchor: new Vector2(0.5f, 1f));
            _pauseVectorsLabel = vec.GetComponentInChildren<Text>();
            Button cwarn = UISkin.Button(t, "KRİZ UYARI METNİ: AÇIK", new Vector2(0f, y - step * 4f), new Vector2(360f, 44f), () =>
            {
                GameplayAlertsUI.HideCrisisWarning = !GameplayAlertsUI.HideCrisisWarning;
            }, fontSize: 15, anchor: new Vector2(0.5f, 1f));
            _pauseCrisisWarnLabel = cwarn.GetComponentInChildren<Text>();
            UISkin.Button(t, "DENGE RAPORU (Monte Carlo)", new Vector2(0f, y - step * 5f), new Vector2(360f, 44f), ShowMonteCarlo,
                tint: new Color(0.48f, 0.42f, 0.36f), fontSize: 15, anchor: new Vector2(0.5f, 1f));
            _pauseMenuBtn = UISkin.Button(t, "ANA MENÜYE DÖN", new Vector2(0f, y - step * 6f - 10f), new Vector2(360f, 46f), () => ArmConfirm(1),
                tint: new Color(0.58f, 0.34f, 0.28f), fontSize: 16, anchor: new Vector2(0.5f, 1f));
            _pauseQuitBtn = UISkin.Button(t, "OYUNDAN ÇIK", new Vector2(0f, y - step * 7f - 10f), new Vector2(360f, 46f), () => ArmConfirm(2),
                tint: new Color(0.5f, 0.26f, 0.22f), fontSize: 16, anchor: new Vector2(0.5f, 1f));
            _pauseHint = Txt(t, "", 13, UISkin.TextMuted, TextAnchor.MiddleCenter, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 22f),
                new Vector2(420f, 40f));

            // How to play page (right of the menu)
            Image help = Panel("HowToPlay", _pauseRoot.transform, "frame_parchment", new Vector2(0.5f, 0.5f), new Vector2(0f, 0.5f), new Vector2(262f, 0f),
                new Vector2(560f, 640f), raycast: true);
            _helpPage = help.gameObject;
            Color ink = new Color(0.22f, 0.13f, 0.05f);
            Txt(help.transform, "NASIL OYNANIR?", 24, ink, TextAnchor.MiddleCenter, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -26f),
                new Vector2(500f, 34f), title: true, outline: false);
            Text body = Txt(help.transform,
                "<b>AMAÇ:</b> Rakip takımın bütün <b>Ana Kamp</b>larını yık, son ayakta kalan takım kazanır.\n\n" +
                "<b>1. Bölge al:</b> Askerlerin bir kaynak noktasında durunca bölge senin rengine döner.\n" +
                "<b>2. Kaynak Kampı kur:</b> [E] ile ele geçirdiğin noktaya kur: işçisiz, sürekli gelir.\n" +
                "<b>3. Ordu kur:</b> Sol alttaki <b>BİRLİK</b> düğmesi (U): Kalkanlı [Z], Okçu [X], Akıncı [C].\n" +
                "<b>4. Krizlere hazırlan:</b> Kuraklık, Kış ve Sel haritayı değiştirir; gerekirse [R] ile kampını taşı.\n\n" +
                "<b>Güç döngüsü:</b>  Kalkanlı › Akıncı › Okçu › Kalkanlı\n\n" +
                "<b>Kontroller</b>\n" +
                "Sol tık / kutu çiz: seç, Sağ tık: yürü / saldır\n" +
                "Çift tık: ekrandaki aynı türü seç, F: tüm ordu\n" +
                "Shift+1..9: grup ata, 1..9: grubu seç (çift bas: kamera)\n" +
                "WASD / kenar: kamera, Boşluk: Ana Kamp, B: çatışmaya git\n" +
                "U: Birlik menüsü, H: İnşa menüsü, ESC: bu menü",
                15, ink, TextAnchor.UpperLeft, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -76f), new Vector2(490f, 540f), outline: false);
            body.lineSpacing = 1.1f;
            _helpPage.SetActive(false);

            _pauseRoot.SetActive(false);
        }

        private void ArmConfirm(int which)
        {
            if (_confirmAction == which && _confirmTimer > 0f)
            {
                _confirmAction = 0;
                if (which == 1)
                {
                    SetPauseMenu(false);
                    if (MainMenuUI.Instance != null) MainMenuUI.Instance.ReturnToMainMenu(null);
                }
                else
                {
#if UNITY_EDITOR
                    UnityEditor.EditorApplication.isPlaying = false;
#else
                    Application.Quit();
#endif
                }
                return;
            }
            _confirmAction = which;
            _confirmTimer = 4f;
        }

        private bool CanPauseTime()
        {
            NetworkManager nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsServer) return false;
            return nm.ConnectedClientsIds.Count <= 1;
        }

        private void SetPauseMenu(bool open)
        {
            if (IsPauseMenuOpen == open) return;
            IsPauseMenuOpen = open;
            RTSPlayerController.InputBlocked = open;
            _pauseRoot.SetActive(open);
            _pauseRoot.transform.SetAsLastSibling();
            _helpPage.SetActive(false);
            _confirmAction = 0;
            if (open)
            {
                SetPage(CmdPage.None);
                if (RTSPlayerController.Instance != null) RTSPlayerController.Instance.CurrentMode = PlacementCommandMode.None;
                if (CanPauseTime())
                {
                    _speedBeforePause = Time.timeScale > 0.01f ? Time.timeScale : 1f;
                    Time.timeScale = 0f;
                    _pausedTime = true;
                    IsTimePaused = true;
                }
                if (RTSCameraController.Instance != null) RTSCameraController.Instance.enabled = false;
            }
            else
            {
                if (_pausedTime)
                {
                    _pausedTime = false;
                    IsTimePaused = false;
                    Time.timeScale = RTSMatchManager.Instance != null && RTSMatchManager.Instance.IsSpawned
                        ? Mathf.Max(0.05f, RTSMatchManager.Instance.GameSpeed.Value) : _speedBeforePause;
                }
                if (RTSCameraController.Instance != null) RTSCameraController.Instance.enabled = true;
            }
        }

        private void RefreshPauseMenu()
        {
            _pauseTitle.text = _pausedTime ? "OYUN DURAKLATILDI" : "MENÜ";
            if (_confirmTimer > 0f)
            {
                _confirmTimer -= Time.unscaledDeltaTime;
                if (_confirmTimer <= 0f) _confirmAction = 0;
            }
            bool online = RTSMatchManager.Instance != null && RTSMatchManager.Instance.SessionIsOnline.Value;
            bool host = NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer;
            UISkin.SetButtonLabel(_pauseMenuBtn, _confirmAction == 1 ? "EMİN MİSİN? TEKRAR TIKLA" : "ANA MENÜYE DÖN");
            UISkin.SetButtonLabel(_pauseQuitBtn, _confirmAction == 2 ? "EMİN MİSİN? TEKRAR TIKLA" : "OYUNDAN ÇIK");
            string net = _pausedTime ? "Oyun durdu. ESC ile devam et."
                       : "Çok oyunculu maç duraklatılamaz, oyun arkada sürüyor.";
            if (_confirmAction == 1 && host && online) net = "<color=#FFB08A>Kurucu sensin: ana menüye dönersen maç herkes için kapanır.</color>";
            _pauseHint.text = net;
            bool vec = TacticalVisualDirector.Instance != null && TacticalVisualDirector.Instance.ShowTacticalVectors;
            if (_pauseVectorsLabel != null) _pauseVectorsLabel.text = vec ? "TAKTİK OKLARI: AÇIK" : "TAKTİK OKLARI: KAPALI";
            if (_pauseCrisisWarnLabel != null) _pauseCrisisWarnLabel.text = GameplayAlertsUI.HideCrisisWarning ? "KRİZ UYARI METNİ: KAPALI" : "KRİZ UYARI METNİ: AÇIK";
        }

        private void BuildMonteCarloModal(Transform parent)
        {
            Image m = Panel("MonteCarloModal", parent, "frame_wood", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(760f, 580f), raycast: true);
            _mcModal = m.gameObject;
            Txt(m.transform, "DENGE RAPORU, MONTE CARLO", 20, UISkin.Gold, TextAnchor.MiddleCenter, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -26f), new Vector2(700f, 30f), title: true);
            _mcReportText = Txt(m.transform, "", 14, UISkin.TextLight, TextAnchor.UpperLeft, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -70f), new Vector2(680f, 420f));
            UISkin.Button(m.transform, "KAPAT", new Vector2(0f, 40f), new Vector2(200f, 44f), () => _mcModal.SetActive(false), primary: true, fontSize: 15,
                anchor: new Vector2(0.5f, 0f));
            _mcModal.SetActive(false);
        }

        // =====================================================================
        // UPDATE
        // =====================================================================

        private void Update()
        {
            if (_canvas == null) return;

            UpdateDragBoxVisual();
            UpdateSwordTargetReticle();
            UpdateToastFade();

            bool netActive = NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;
            bool matchReady = netActive && RTSMatchManager.Instance != null && RTSMatchManager.Instance.IsSpawned &&
                              RTSMatchManager.Instance.MatchStarted.Value;
            if (_inGameRoot.activeSelf != matchReady)
                _inGameRoot.SetActive(matchReady);

            if (matchReady != _wasMatchReady)
            {
                _wasMatchReady = matchReady;
                SetPage(CmdPage.None);
                _tutStep = TutorialDone ? 99 : -1;
                _lastUnlockStage = -1;
                _tutMinUnits = int.MaxValue;
                _tutInitialOutposts = -1;
                _tutInitialOwnedNodes = -1;
                _tutIncomeTimer = 0f;
                _tutPingTimer = 0f;
                if (RTSPlayerController.Instance != null)
                    RTSPlayerController.Instance.ResetOnboardingFlags();
                if (!matchReady)
                {
                    // (on match start the narrator may already have queued the first season ribbon this frame)
                    _eventTimer = 0f;
                    if (_eventRoot != null) _eventRoot.SetActive(false);
                    SetPauseMenu(false);
                }
            }

            if (!matchReady) return;

            RTSMatchManager mgr = RTSMatchManager.Instance;
            int myTeam = mgr.GetLocalPlayerTeamId();
            bool isPlayer = myTeam >= 0 && myTeam < mgr.PlayersNet.Count && !mgr.PlayersNet[myTeam].IsEliminated;

            RefreshTopBar(mgr);
            RefreshEventRibbon();
            RefreshPlayerList(mgr, myTeam);
            RefreshCommandCluster(mgr, myTeam, isPlayer);
            ApplyUnlocks();
            RefreshSelectionBar(isPlayer);
            RefreshTutorial(mgr, myTeam, isPlayer);
            RefreshVictory(mgr);
            if (IsPauseMenuOpen) RefreshPauseMenu();

            // Spectators get the battle feed under the player list; players keep a clean screen
            BattleFeedUI.Visible = !isPlayer;
            BattleFeedUI.TopOffset = -64f - _scoreRect.sizeDelta.y - 8f;
        }

        private void LateUpdate()
        {
            if (!_wasMatchReady) return;
            Keyboard kb = Keyboard.current;
            if (kb == null) return;
            if (EventSystem.current != null && EventSystem.current.currentSelectedGameObject != null &&
                EventSystem.current.currentSelectedGameObject.GetComponent<InputField>() != null) return;

            if (kb.escapeKey.wasPressedThisFrame && RTSPlayerController.EscConsumedFrame != Time.frameCount)
            {
                if (_mcModal.activeSelf) _mcModal.SetActive(false);
                else if (IsPauseMenuOpen && _helpPage.activeSelf) _helpPage.SetActive(false);
                else if (!IsPauseMenuOpen && _page != CmdPage.None) SetPage(CmdPage.None);
                else SetPauseMenu(!IsPauseMenuOpen);
            }

            if (IsPauseMenuOpen || !_cmdRoot.activeSelf) return;
            if (kb.uKey.wasPressedThisFrame && !IsPageLocked(true)) TogglePage(CmdPage.Units);
            if (kb.hKey.wasPressedThisFrame && !IsPageLocked(false)) TogglePage(CmdPage.Build);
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
            if (pc == null || !pc.IsDraggingSelectionBox || Mouse.current == null || IsPauseMenuOpen)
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

        private void UpdateSwordTargetReticle()
        {
            if (_swordReticleRect == null) return;
            RTSPlayerController pc = RTSPlayerController.Instance;
            if (pc == null || IsPauseMenuOpen || !_wasMatchReady)
            {
                if (_swordReticleRect.gameObject.activeSelf) _swordReticleRect.gameObject.SetActive(false);
                return;
            }

            float scale = _canvas.scaleFactor > 0.01f ? _canvas.scaleFactor : 1f;
            if (pc.TargetConfirmFlashTimer > 0f && Camera.main != null)
            {
                Vector3 sp = Camera.main.WorldToScreenPoint(pc.TargetConfirmWorldPos);
                if (sp.z > 0f)
                {
                    float t = pc.TargetConfirmFlashTimer / 0.65f;
                    float sz = Mathf.Lerp(28f, 48f, t);
                    _swordReticleRect.anchoredPosition = new Vector2(sp.x / scale, sp.y / scale);
                    _swordReticleRect.sizeDelta = new Vector2(sz, sz);
                    _swordReticleImg.color = new Color(1f, 0.18f, 0.14f, Mathf.Clamp01(t * 1.4f));
                    if (!_swordReticleRect.gameObject.activeSelf) _swordReticleRect.gameObject.SetActive(true);
                    return;
                }
            }

            if (pc.IsHoveringEnemyTarget && Mouse.current != null)
            {
                Vector2 mPos = Mouse.current.position.ReadValue();
                float pulse = 32f + 4f * Mathf.Sin(Time.unscaledTime * 10f);
                _swordReticleRect.anchoredPosition = new Vector2((mPos.x + 16f) / scale, (mPos.y - 16f) / scale);
                _swordReticleRect.sizeDelta = new Vector2(pulse, pulse);
                _swordReticleImg.color = new Color(1f, 0.28f, 0.22f, 0.95f);
                if (!_swordReticleRect.gameObject.activeSelf) _swordReticleRect.gameObject.SetActive(true);
                return;
            }

            if (_swordReticleRect.gameObject.activeSelf)
                _swordReticleRect.gameObject.SetActive(false);
        }

        // ---------------------------------------------------------------- top bar
        private void RefreshTopBar(RTSMatchManager mgr)
        {
            int me = mgr.GetLocalPlayerTeamId();
            bool spectator = me < 0;
            if (!spectator) _followTeam = me;
            else if (_followTeam < 0 || !mgr.IsSlotActive(_followTeam))
            {
                _followTeam = -1;
                for (int t = 0; t < 4; t++) if (mgr.IsSlotActive(t)) { _followTeam = t; break; }
            }
            if (_followPrev.activeSelf != spectator) { _followPrev.SetActive(spectator); _followNext.SetActive(spectator); }

            // clock + season (every frame)
            float clock = mgr.MatchClock.Value;
            _topClockText.text = $"{(int)(clock / 60f):00}:{(int)(clock % 60f):00}";
            NetClimateState c = mgr.ClimateNet.Value;
            ClimatePhase cur = (ClimatePhase)c.CurrentPhase;
            ClimatePhase next = (ClimatePhase)c.NextPhase;
            Color pcol = Color.Lerp(GetPhaseColor(cur), Color.white, 0.45f);
            _topPhaseText.text = $"<color=#{ColorUtility.ToHtmlStringRGB(pcol)}><b>{FormatPhaseTitle(cur)}</b></color>  <color=#A8A296>({c.PhaseTimeRemaining:F0} sn)</color>";
            float pct = 1f - Mathf.Clamp01(c.PhaseTimeRemaining / Mathf.Max(1f, c.PhaseDuration));
            _phaseFill.sizeDelta = new Vector2(250f * pct, 0f);

            if (c.EarlyWarningActive)
            {
                float pulse = 0.6f + 0.4f * Mathf.Sin(Time.unscaledTime * 7f);
                _phaseFillImg.color = Color.Lerp(new Color(0.9f, 0.3f, 0.2f), new Color(1f, 0.7f, 0.4f), pulse);
                bool isFinalFlood = next == ClimatePhase.Flood && c.PermanentWaterTier >= 2;
                _topNextText.text = isFinalFlood
                    ? $"<color=#FFB067><b>{c.PhaseTimeRemaining:F0} sn: BÜYÜK SON SEL, TAÇ KALESİ'NE GÖÇ ET!</b></color>"
                    : $"<color=#FFC878><b>{c.PhaseTimeRemaining:F0} sn sonra kriz: {FormatPhaseTitle(next)}</b></color>";
            }
            else
            {
                _phaseFillImg.color = UISkin.Gold;
                _topNextText.text = $"Sıradaki: {FormatPhaseTitle(next)}, Deniz seviyesi {c.PermanentWaterTier}/3";
            }

            SubEventType sub = (SubEventType)c.ActiveSubEvent;
            bool subOn = sub != SubEventType.None;
            if (_subEventPill.activeSelf != subOn) _subEventPill.SetActive(subOn);
            if (subOn)
            {
                string state;
                if (c.SubEventIsWarning)
                {
                    state = $"<color=#C9BFA8>{c.SubEventTimer:F0} sn sonra belirecek</color>";
                }
                else if (NetworkSubEventActor.ActiveInstance != null)
                {
                    var act = NetworkSubEventActor.ActiveInstance;
                    int claimer = act.ClaimingTeamId.Value;
                    float subPct = Mathf.Clamp01(1f - act.RemainingValue.Value / Mathf.Max(1f, act.MaxValue.Value)) * 100f;
                    state = claimer == -2
                        ? $"<color=#FF7A5C><b>ÇATIŞMA!</b> ({c.SubEventTimer:F0} sn)</color>"
                        : claimer >= 0
                            ? $"<color=#9BE38A>T{claimer + 1} topluyor %{subPct:F0}, {c.SubEventTimer:F0} sn</color>"
                            : $"<color=#FFE27A>Askerini yaklaştır! ({c.SubEventTimer:F0} sn)</color>";
                }
                else
                {
                    state = $"<color=#C9BFA8>AKTİF, {c.SubEventTimer:F0} sn</color>";
                }
                _subEventText.text = $"<b>{FormatSubEventName(sub)}</b>\n{state}";
            }

            // speed button highlight
            float ts = mgr.GameSpeed.Value;
            bool canSpeed = mgr.IsServer;
            for (int s = 0; s < 3; s++)
            {
                float sp = s == 0 ? 1f : s == 1 ? 2f : 4f;
                _speedBtnImgs[s].color = Mathf.Approximately(ts, sp) ? new Color(0.78f, 0.62f, 0.32f) : UISkin.Slate;
            }
            for (int s = 0; s < _speedBtns.Length; s++)
                if (_speedBtns[s] != null && _speedBtns[s].interactable != canSpeed) _speedBtns[s].interactable = canSpeed;

            _topRefresh -= Time.unscaledDeltaTime;
            if (_topRefresh > 0f && _hoverRes < 0) return;
            _topRefresh = 0.16f;

            int team = _followTeam;
            if (team < 0 || team >= mgr.PlayersNet.Count) return;
            NetPlayerEconomyState ps = mgr.PlayersNet[team];
            EcoBreakdown e = ComputeBreakdown(mgr, team);

            Color tc = Color.Lerp(RTSTeamColors.GetColor(team), Color.white, 0.25f);
            _topFollowText.text = spectator
                ? $"<color=#A8A296>İzlenen:</color> <color=#{ColorUtility.ToHtmlStringRGB(tc)}><b>{TeamDisplayName(mgr, team)}</b></color>"
                : $"<color=#{ColorUtility.ToHtmlStringRGB(tc)}><b>{TeamDisplayName(mgr, team)}</b></color>";

            _resChips[0].Amount.text = ps.IsStarving ? $"<color=#FF5A3C>{ps.Food:F0}</color>" : $"{ps.Food:F0}";
            _resChips[0].Rate.text = e.NetF < -0.01f && ps.Food > 1f
                ? $"{Rate(e.NetF)} <color=#FF7A5C>{Mathf.CeilToInt(ps.Food / -e.NetF / 60f)} dk</color>"
                : Rate(e.NetF);
            _resChips[1].Amount.text = $"{ps.Timber:F0}";
            _resChips[1].Rate.text = Rate(e.NetT);
            _resChips[2].Amount.text = $"{ps.GoldCoal:F0}";
            _resChips[2].Rate.text = Rate(e.NetG);
            bool full = ps.CurrentSupply + 1f > ps.SupplyCap;
            _resChips[3].Amount.text = full ? $"<color=#FF7A5C>{ps.CurrentSupply:F0}/{ps.SupplyCap}</color>" : $"{ps.CurrentSupply:F0}/{ps.SupplyCap}";
            _resChips[3].Rate.text = full ? "<color=#FF7A5C>NÜFUS DOLU</color>" : "<color=#A8A296>nüfus</color>";

            bool show = _hoverRes >= 0;
            if (_resTooltip.activeSelf != show) _resTooltip.SetActive(show);
            if (!show) return;
            ((RectTransform)_resTooltip.transform).anchoredPosition = new Vector2(10f + _hoverRes * 170f, -64f);
            _resTooltipText.text = BuildResourceTooltip(mgr, ps, e, _hoverRes, cur);
        }

        private void RefreshEventRibbon()
        {
            if (_eventTimer <= 0f) return;
            _eventTimer -= Time.unscaledDeltaTime;
            float a = _eventTimer > EventDuration - 0.35f ? (EventDuration - _eventTimer) / 0.35f
                    : _eventTimer < 0.8f ? _eventTimer / 0.8f : 1f;
            _eventGroup.alpha = Mathf.Clamp01(a);
            float drop = (1f - Mathf.Clamp01(a)) * 18f;
            ((RectTransform)_eventRoot.transform).anchoredPosition = new Vector2(0f, -68f + drop);
            if (_eventTimer <= 0f) _eventRoot.SetActive(false);
        }

        // ---------------------------------------------------------------- player list
        private void RefreshPlayerList(RTSMatchManager mgr, int myTeam)
        {
            _scoreRefresh -= Time.unscaledDeltaTime;
            if (_scoreRefresh > 0f) return;
            _scoreRefresh = 0.25f;

            bool spectator = myTeam < 0;
            float rowH = spectator ? 44f : 30f;
            int leader = mgr.EvaluateLeaderId();
            bool scoutPhase = mgr.CurrentPhase == ClimatePhase.ScoutSetup;

            int sideMask = 0, activeCount = 0;
            for (int t = 0; t < 4 && t < mgr.PlayersNet.Count; t++)
                if (mgr.IsSlotActive(t)) { sideMask |= 1 << TeamRelations.Side(t); activeCount++; }
            int sideCount = 0;
            for (int b2 = 0; b2 < 4; b2++) if ((sideMask & (1 << b2)) != 0) sideCount++;
            bool alliances = sideCount < activeCount;

            int shown = 0;
            for (int i = 0; i < 4; i++)
            {
                ScoreRow r = _scoreRows[i];
                bool active = i < mgr.PlayersNet.Count && mgr.IsSlotActive(i);
                if (r.Root.activeSelf != active) r.Root.SetActive(active);
                if (!active) continue;
                RectTransform rrt = (RectTransform)r.Root.transform;
                rrt.anchoredPosition = new Vector2(10f, -30f - shown * rowH);
                rrt.sizeDelta = new Vector2(340f, rowH - 2f);
                r.Stripe.rectTransform.sizeDelta = new Vector2(5f, rowH - 8f);
                shown++;

                NetPlayerEconomyState p = mgr.PlayersNet[i];
                string side = alliances ? $" <color=#A8A296>[{TeamRelations.Side(i) + 1}]</color>" : "";
                string me = i == myTeam ? " <color=#9BE38A>(sen)</color>" : "";
                string crown = !p.IsEliminated && i == leader && !scoutPhase ? " <color=#FFD36A>LİDER</color>" : "";
                Color nc = Color.Lerp(RTSTeamColors.GetColor(i), Color.white, 0.35f);
                r.Name.text = $"<color=#{ColorUtility.ToHtmlStringRGB(nc)}>{TeamDisplayName(mgr, i)}</color>{me}{side}{crown}";

                if (p.IsEliminated)
                {
                    r.Stats.text = "<color=#FF6A4C>ELENDİ</color>";
                    r.Intent.text = "";
                    continue;
                }
                int army = 0, zones = 0;
                for (int u = 0; u < NetworkUnit.AllUnits.Count; u++)
                {
                    NetworkUnit unit = NetworkUnit.AllUnits[u];
                    if (unit != null && unit.IsSpawned && unit.OwnerTeamId.Value == i && !unit.IsScout.Value) army++;
                }
                for (int n = 0; n < NetworkResourceNode.AllNodes.Count; n++)
                {
                    NetworkResourceNode node = NetworkResourceNode.AllNodes[n];
                    if (node != null && node.IsSpawned && node.OwnerPlayerId.Value == i) zones++;
                }
                string starving = p.IsStarving ? " <color=#FF5A3C>AÇ</color>" : "";
                r.Stats.text = $"<color=#A8A296>Ordu</color> <color=#E8D8B0>{army}</color>   <color=#A8A296>Bölge</color> <color=#9FD3FF>{zones}</color>{starving}";
                r.Intent.text = spectator ? (p.IsAI ? "" + IntentTr((AIActionIntent)p.IntentCode) : "Oyuncu") : "";
            }
            _scoreRect.sizeDelta = new Vector2(360f, 36f + shown * rowH);
        }

        // ---------------------------------------------------------------- command cluster
        private void RefreshCommandCluster(RTSMatchManager mgr, int myTeam, bool isPlayer)
        {
            if (_cmdRoot.activeSelf != isPlayer)
            {
                _cmdRoot.SetActive(isPlayer);
                if (!isPlayer) SetPage(CmdPage.None);
            }
            if (!isPlayer || RTSPlayerController.Instance == null)
            {
                if (_tooltipPanel.activeSelf) _tooltipPanel.SetActive(false);
                return;
            }

            RTSPlayerController pc = RTSPlayerController.Instance;
            NetPlayerEconomyState ps = mgr.PlayersNet[myTeam];

            if (_page != CmdPage.None)
            {
                for (int i = 0; i < _slots.Count; i++)
                {
                    CmdSlot s = _slots[i];
                    if (!s.Root.activeInHierarchy) continue;
                    EvaluateDeckActionDisplay(mgr, myTeam, ps, pc.CurrentMode, s.Action, out string sub, out Color state);
                    s.Cost.text = sub;
                    bool locked = Near(state, 0.20f, 0.14f, 0.15f);                                      // can't afford / missing requirement
                    bool active = Near(state, 0.24f, 0.54f, 0.36f) || Near(state, 0.14f, 0.38f, 0.24f); // placing now / upgrade owned
                    bool recommended = s.Action <= 2 && s.Action == _recommendedRole;
                    float glow = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 5f);
                    s.Frame.color = active ? new Color(0.62f, 1f, 0.66f)
                                  : recommended && !locked ? Color.Lerp(Color.white, new Color(0.55f, 1f, 0.55f), glow)
                                  : locked ? new Color(0.62f, 0.5f, 0.5f) : Color.white;
                    s.Icon.color = locked ? new Color(0.62f, 0.58f, 0.56f, 0.85f) : Color.white;
                    s.Badge.text = "";
                }
                if (_page == CmdPage.Units)
                {
                    RefreshCounterAdvice(myTeam);
                    RefreshProduction(mgr, myTeam);
                }
            }

            RefreshUpgradeHint(mgr, myTeam, ps);
            WatchQueueAdds(myTeam);

            RefreshHoverTooltip(mgr, myTeam, ps);
        }

        private static readonly string[] UnitIcons = { "unit_vanguard", "unit_ranger", "unit_raider" };

        private void RefreshProduction(RTSMatchManager mgr, int myTeam)
        {
            int row = 0;
            int[] queuedByRole = new int[3];
            for (int b = 0; b < NetworkBuilding.AllBuildings.Count; b++)
            {
                NetworkBuilding bld = NetworkBuilding.AllBuildings[b];
                if (bld == null || !bld.IsSpawned || bld.OwnerTeamId.Value != myTeam || bld.CraftQueueCount.Value <= 0) continue;
                int count = bld.CraftQueueCount.Value;
                // count every queued unit under its own type (not all under the one training now)
                for (int q = 0; q < count; q++)
                {
                    int qr = bld.QueuedRoleAt(q);
                    if (q == 0 && qr < 0) qr = bld.CraftingRole.Value;
                    if (qr >= 0 && qr < 3) queuedByRole[qr]++;
                }
                if (row >= 2) continue;
                ProdRow pr = _prodRows[row++];
                if (!pr.Root.activeSelf) pr.Root.SetActive(true);
                string where = bld.BType == BuildingType.WarCamp ? "Savaş Kampı" : "Ana Kamp";
                string what = bld.CraftingRole.Value >= 0 ? BattleFeedUI.UnitName(bld.CraftingRole.Value, false) : "...";
                pr.Label.text = $"<b>{where}</b> <color=#A8A296>yetişiyor:</color> {what}  <color=#FFD36A>{count}/4</color>";
                pr.Fill.sizeDelta = new Vector2(130f * Mathf.Clamp01(bld.CraftProgress.Value), 0f);
                for (int q = 0; q < pr.Icons.Length; q++)
                {
                    int qr = q < count ? bld.QueuedRoleAt(q) : -1;
                    if (q == 0 && q < count && qr < 0) qr = bld.CraftingRole.Value;
                    Image ic = pr.Icons[q];
                    if (qr >= 0 && qr < 3)
                    {
                        Sprite sp = UISkin.Get(UnitIcons[qr]);
                        if (ic.sprite != sp) ic.sprite = sp;
                        ic.color = q == 0 ? Color.white : new Color(1f, 1f, 1f, 0.75f);
                    }
                    else ic.color = new Color(1f, 1f, 1f, 0f);
                }
            }
            for (int i = row; i < 2; i++) if (_prodRows[i].Root.activeSelf) _prodRows[i].Root.SetActive(false);
            if (_prodEmpty.gameObject.activeSelf != (row == 0)) _prodEmpty.gameObject.SetActive(row == 0);
            for (int r = 0; r < 3; r++)
                if (_slotByAction.TryGetValue(r, out CmdSlot s) && queuedByRole[r] > 0) s.Badge.text = $"×{queuedByRole[r]}";
        }

        /// <summary>Toast whenever one of my buildings gets a new unit in its queue, so the click visibly "did something".</summary>
        private void WatchQueueAdds(int myTeam)
        {
            for (int b = 0; b < NetworkBuilding.AllBuildings.Count; b++)
            {
                NetworkBuilding bld = NetworkBuilding.AllBuildings[b];
                if (bld == null || !bld.IsSpawned || bld.OwnerTeamId.Value != myTeam) continue;
                if (bld.BType != BuildingType.TownHall && bld.BType != BuildingType.WarCamp) continue;
                int count = bld.CraftQueueCount.Value;
                if (_lastQueueCount.TryGetValue(bld, out int last) && count > last)
                {
                    int role = bld.QueuedRoleAt(count - 1);
                    if (role < 0) role = bld.CraftingRole.Value;
                    string where = bld.BType == BuildingType.WarCamp ? "Savaş Kampı" : "Ana Kamp";
                    string uname = role >= 0 ? BattleFeedUI.UnitName(role, false) : "Birlik";
                    ShowPlayerToast($"{uname} sıraya girdi, {where} ({count}/4)", false);
                }
                _lastQueueCount[bld] = count;
            }
        }

        /// <summary>Upgrades were easy to miss: red count badge + gold pulse on GELİŞTİR when one can be bought.</summary>
        private bool ProgressiveHud()
        {
            RTSMatchManager mgr = RTSMatchManager.Instance;
            if (mgr == null || MatchLaunchConfig.Mode == LaunchMode.WatchAI) return false;
            int me = mgr.GetLocalPlayerTeamId();
            return me >= 0 && _tutStep < 99;
        }

        private bool Unlocked(int stage) => !ProgressiveHud() || Mathf.Max(0, _tutStep) >= stage;

        /// <summary>Used by the keyboard shortcuts too, so a hidden button can't be used through its key.</summary>
        public static bool IsActionLocked(int action)
        {
            NorthgardHUD h = Instance;
            if (h == null) return false;
            if (action == 8)
            {
                RTSMatchManager m = RTSMatchManager.Instance;
                NetworkBuilding th = m != null ? RTSPlayerController.FindTeamTownHall(m.GetLocalPlayerTeamId()) : null;
                if (th != null && th.AwaitingFirstDeploy.Value) return false; // settling the first camp is always allowed
            }
            int need = action <= 2 ? StageUnits
                     : action <= 4 ? StageBuildBasic
                     : action <= 7 ? StageBuildAdvanced
                     : action <= 9 ? StageMigrate
                     : StageUpgrades;
            return !h.Unlocked(need);
        }

        public static bool IsPageLocked(bool units)
        {
            NorthgardHUD h = Instance;
            return h != null && !h.Unlocked(units ? StageUnits : StageBuildBasic);
        }

        private void ApplyUnlocks()
        {
            bool res = Unlocked(StageResources), build = Unlocked(StageBuildBasic), units = Unlocked(StageUnits);
            bool adv = Unlocked(StageBuildAdvanced), upg = Unlocked(StageUpgrades), mig = Unlocked(StageMigrate);
            for (int i = 0; i < _resChipRoots.Count; i++)
                if (_resChipRoots[i].activeSelf != res) _resChipRoots[i].SetActive(res);
            SetShown(_buildBtn.gameObject, build);
            SetShown(_unitBtn.gameObject, units);
            SetShown(_upgBtn.gameObject, upg);
            SetShown(_migrateBtn.gameObject, mig);
            SetShown(_salvageBtn.gameObject, mig);
            for (int a = 5; a <= 7; a++)
                if (_slotByAction.TryGetValue(a, out CmdSlot sl)) { SetShown(sl.Root, adv); SetShown(sl.Cost.gameObject, adv); }
            if ((_page == CmdPage.Units && !units) || (_page == CmdPage.Build && !build) || (_page == CmdPage.Upgrades && !upg))
                SetPage(CmdPage.None);

            // announce each newly unlocked piece once
            int stage = ProgressiveHud() ? Mathf.Max(0, _tutStep) : 99;
            if (_lastUnlockStage >= 0 && stage > _lastUnlockStage && stage < 99)
            {
                string what = stage == StageResources ? "Kaynak çubuğu açıldı"
                            : stage == StageBuildBasic ? "Yeni: İNŞA (H)"
                            : stage == StageUnits ? "Yeni: BİRLİK (U)"
                            : stage == StageBuildAdvanced ? "İNŞA'ya Savaş Kampı, Ocak ve Kule eklendi"
                            : stage == StageUpgrades ? "Yeni: GELİŞTİR"
                            : stage == StageMigrate ? "Yeni: GÖÇ (R) ve SÖK (V)"
                            : null;
                if (what != null) ShowPlayerToast(what, false);
            }
            _lastUnlockStage = stage;
        }

        private static void SetShown(GameObject go, bool on)
        {
            if (go != null && go.activeSelf != on) go.SetActive(on);
        }

        private void RefreshUpgradeHint(RTSMatchManager mgr, int myTeam, NetPlayerEconomyState ps)
        {
            if (_upgBadge == null) return;
            int ready = 0;
            LineUpgradeFlags[] flags = { LineUpgradeFlags.ShieldwallBrace, LineUpgradeFlags.HighGroundVolley, LineUpgradeFlags.TorchRaid };
            for (int i = 0; i < flags.Length; i++)
            {
                if (((LineUpgradeFlags)ps.UpgradesMask & flags[i]) != 0) continue;
                if (mgr.CanUnlockUpgradeDetailed(myTeam, flags[i], out _, out _)) ready++;
            }
            GameObject badge = _upgBadge.transform.parent.gameObject;
            if (badge.activeSelf != (ready > 0)) badge.SetActive(ready > 0);
            _upgBadge.text = ready.ToString();
            if (_page != CmdPage.Upgrades)
                _upgBtnImg.color = ready > 0 ? Color.Lerp(Color.white, new Color(1f, 0.85f, 0.45f), 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 4f)) : Color.white;
            else
                _upgBtnImg.color = Color.white;
        }

        private void RefreshHoverTooltip(RTSMatchManager mgr, int teamId, NetPlayerEconomyState ps)
        {
            int idx = _hoveredActionIdx;
            bool show = idx >= 0;
            if (_tooltipPanel.activeSelf != show) _tooltipPanel.SetActive(show);
            if (!show) return;

            if (idx == 100 || idx == 101 || idx == 102)
            {
                _tooltipTitleText.text = idx == 101 ? "BİRLİK ÜRET   [U]" : idx == 102 ? "İNŞA ET   [H]" : "GELİŞTİRMELER";
                _tooltipCostText.text = idx == 101 ? "Kalkanlı [Z], Okçu [X], Akıncı [C]"
                                      : idx == 102 ? "Çadır [Q], Kaynak Kampı [E], Savaş Kampı [T], Ocak [G], Gözcü Kulesi [Y]"
                                      : "Kalkan Duvarı+, Tepe Oku+, Meşale+";
                _tooltipDescText.text = idx == 101 ? "Ana Kamp'ta (ve Savaş Kampı varsa orada da) asker yetiştirir. Maliyet ve nüfus yeterliyse sıraya girer."
                                      : idx == 102 ? "Bina menüsünü açar. Bir binaya tıkla, sonra haritada yer seç (sağ tık / ESC iptal)."
                                      : "Savaş Kampı kurduktan sonra açılan kalıcı ordu geliştirmeleri.";
                _tooltipReqText.text = "<color=#A8A296>Tıkla: menüyü aç / kapat</color>";
                return;
            }
            FillActionTooltip(mgr, teamId, ps, idx);
        }

        private void FillActionTooltip(RTSMatchManager mgr, int teamId, NetPlayerEconomyState ps, int idx)
        {
            SimBalanceConfig cfg = mgr.Config;
            string title = "";
            string costLine = "";
            string desc = "";
            string reqLine = "";
            bool isOk = true;

            switch (idx)
            {
                case 0:
                {
                    isOk = mgr.CanQueueUnitDetailed(teamId, UnitType.Vanguard, out ResourceBundle c, out string fail);
                    title = "KALKANLI (Ön Hat Piyadesi)   [Z]";
                    costLine = $"Maliyet: 55 Erzak, 25 Odun, 15 Altın, Nüfus: 1.0, Can: 165 HP, Süre: {cfg.VanguardTrainTime:F1} sn";
                    desc = "Ağır kalkanlı ön hat savaşçısı. Kaynak bölgelerini 1.6x EN HIZLI ele geçirir, yan yana durduğunda Kalkan Duvarı açar (-%24 ön hasar) ve Akıncıları ezer (2.15x).";
                    reqLine = isOk ? "<color=#7EE88A>Üretime Hazır, Tıkla veya [Z]'ye bas</color>" : $"<color=#FF6858>! {fail}</color>";
                    break;
                }
                case 1:
                {
                    isOk = mgr.CanQueueUnitDetailed(teamId, UnitType.Ranger, out ResourceBundle c, out string fail);
                    title = "OKÇU (Menzilli Nişancı)   [X]";
                    costLine = $"Maliyet: 40 Erzak, 30 Odun, 20 Altın, Nüfus: 1.0, Can: 86 HP, Menzil: 17.5m (+4.5m Tepe)";
                    desc = "Arka hat okçusu. Yüksek platolardan vadi ve kuru nehir geçişlerine +%32 pusu hasarı ve +4.5m menzil kazanır. Kalkanlıları eritir (1.65x); korumasızsa Akıncılara yem olur.";
                    reqLine = isOk ? "<color=#7EE88A>Üretime Hazır, Tıkla veya [X]'e bas</color>" : $"<color=#FF6858>! {fail}</color>";
                    break;
                }
                case 2:
                {
                    isOk = mgr.CanQueueUnitDetailed(teamId, UnitType.Raider, out ResourceBundle c, out string fail);
                    title = "AKINCI (Hızlı Süvari & Kuşatmacı)   [C]";
                    costLine = $"Maliyet: 35 Erzak, 15 Odun, 42 Altın, Nüfus: 1.25, Can: 104 HP, Hız: Çok Yüksek";
                    desc = "Kanatlardan sızan hızlı atlı. Korumasız Okçuları biçer (2.25x) ve Binalara 2.15x (göç halindeki Kervanlara ekstra 1.55x!) yıkıcı hasar verir.";
                    reqLine = isOk ? "<color=#7EE88A>Üretime Hazır, Tıkla veya [C]'ye bas</color>" : $"<color=#FF6858>! {fail}</color>";
                    break;
                }
                case 3:
                {
                    isOk = mgr.CanConstructBuildingDetailed(teamId, BuildingType.NomadYurt, out _, out string fail);
                    title = "ÇADIR / EV (Göçebe Konut)   [Q]";
                    costLine = "Maliyet: 35 Odun, Dayanıklılık: 380 HP, Göçebe (Ana Kampla Birlikte Taşınır)";
                    desc = "Maksimum Nüfus Sınırını +5 artırır (en fazla 36) ve ordunun Erzak bakım tüketimini %2.5 azaltır. Ana Kamp göç ettiğinde kervan olup peşinden gelir!";
                    reqLine = isOk ? "<color=#7EE88A>Kurmaya Hazır, Tıkla ve haritada kuru bir zemin seç</color>" : $"<color=#FF6858>! {fail}</color>";
                    break;
                }
                case 4:
                {
                    isOk = mgr.CanConstructBuildingDetailed(teamId, BuildingType.ResourceOutpost, out _, out string fail);
                    title = "KAYNAK KAMPI (İşçisiz Otomatik Üretim)   [E]";
                    costLine = "Maliyet: 40 Odun, 10 Altın, Sabit Yapı (Sel Öncesi [V] ile %50 İadeli Sökülebilir)";
                    desc = "Askerlerinle ele geçirdiğin (senin rengine dönen) Erzak, Odun veya Altın/Kömür noktasının üzerine kurulur ve işçiye gerek kalmadan sürekli otomatik gelir üretir!";
                    reqLine = isOk ? "<color=#7EE88A>Kurmaya Hazır, Tıkla ve ele geçirdiğin kaynak noktasına yerleştir</color>" : $"<color=#FF6858>! {fail}</color>";
                    break;
                }
                case 5:
                {
                    isOk = mgr.CanConstructBuildingDetailed(teamId, BuildingType.WarCamp, out _, out string fail);
                    title = "SAVAŞ KAMPI (İkinci Kışla & Terfi Merkezi)   [T]";
                    costLine = "Maliyet: 20 Erzak, 65 Odun, 25 Altın, Can: 750 HP, En Fazla 2 Adet (Göçebe)";
                    desc = "İkinci paralel asker üretim kuyruğu açar (ordunu 2x hızlı büyütür) VE Kalkan Duvarı+, Tepe Oku+, Meşale+ kalıcı ordu geliştirmelerinin kilidini açar!";
                    reqLine = isOk ? "<color=#7EE88A>Kurmaya Hazır, Tıkla ve üssünün yakınına yerleştir</color>" : $"<color=#FF6858>! {fail}</color>";
                    break;
                }
                case 6:
                {
                    isOk = mgr.CanConstructBuildingDetailed(teamId, BuildingType.Hearth, out _, out string fail);
                    title = "OCAK (Kış Isısı & Asker Şifa Alanı)   [G]";
                    costLine = "Maliyet: 45 Odun, 20 Altın, Can: 460 HP, Etki Çapı: 22m (Sabit Yapı)";
                    desc = "22m çevresindeki dost askerleri saniyede +4.5 HP iyileştirir ve Kış & Don krizinde yakındaki Kaynak Kamplarının -%50 donma cezasını tamamen engeller!";
                    reqLine = isOk ? "<color=#7EE88A>Kurmaya Hazır, Kaynakların veya savunma hattının yanına kur</color>" : $"<color=#FF6858>! {fail}</color>";
                    break;
                }
                case 7:
                {
                    isOk = mgr.CanConstructBuildingDetailed(teamId, BuildingType.Watchtower, out _, out string fail);
                    title = "GÖZCÜ KULESİ (Ana Kamp Savunması)   [Y]";
                    costLine = $"Maliyet: 65 Odun, 55 Altın, Can: 360 HP, En Fazla {mgr.Config.MaxWatchtowers} Adet, İnşa: {mgr.Config.WatchtowerBuildTime:F0} sn";
                    desc = $"Sadece Ana Kamp yakınına ({mgr.Config.WatchtowerMaxDistFromTH:F0}m) kurulur ve taşınmaz. 10 sn inşa süresinden sonra 24m menzile otomatik ok atar. Kuleye sol tıklayıp [Del] ile %50 iadeli yıkabilirsin.";
                    reqLine = isOk ? "<color=#7EE88A>Kurmaya Hazır, Ana Kamp yakınına yerleştir</color>" : $"<color=#FF6858>! {fail}</color>";
                    break;
                }
                case 8:
                    title = "GÖÇEBE KAMP TAŞIMA (Kervan Göçü)   [R]";
                    costLine = "Maliyet: ÜCRETSİZ, Ana Kamp + Tüm Çadırlar + Savaş Kampları Birlikte Taşınır!";
                    desc = "Sel dalgası yaklaşırken kıyı ve vadilerden Yüksek Platolara veya Merkez Taç Kalesi'ne taşınmanı sağlar. Göç sırasında kervanlar Akıncı baskınlarına karşı savunmasızdır!";
                    reqLine = "<color=#7EE88A>Hazır, Tıkla ve taşınmak istediğin yüksek/güvenli bölgeyi seç</color>";
                    break;
                case 9:
                    title = "KIYI VE VADİ KAMPLARINI SÖK   [V]";
                    costLine = "İade: +%50 Odun ve Altın (20 Odun + 5 Altın / kamp)";
                    desc = "Sel yaklaşırken sular altında kalacak kıyı ve vadi Kaynak Kamplarını yıkılmadan önce sökerek maliyetlerinin yarısını kurtarır!";
                    reqLine = "<color=#FFE27A>Tıkla veya [V]'ye bas: Yüksek Plato altındaki tüm kaynak kamplarını anında söker</color>";
                    break;
                case 10:
                case 11:
                case 12:
                {
                    LineUpgradeFlags flag = idx == 10 ? LineUpgradeFlags.ShieldwallBrace
                                          : idx == 11 ? LineUpgradeFlags.HighGroundVolley
                                          : LineUpgradeFlags.TorchRaid;
                    bool unlocked = ((LineUpgradeFlags)ps.UpgradesMask & flag) != 0;
                    isOk = mgr.CanUnlockUpgradeDetailed(teamId, flag, out _, out string fail);

                    if (idx == 10)
                    {
                        title = "KALKAN DUVARI DESTEĞİ (Kalıcı Terfi)";
                        desc = "Kalkanlıların Kalkan Duvarı hasar azaltmasını %24'ten %38'e çıkarır ve yakın dövüş hasarlarını +%22 artırır.";
                    }
                    else if (idx == 11)
                    {
                        title = "TEPE YAYLIMI (Kalıcı Terfi)";
                        desc = "Tüm Okçuların yaylım ateşi hasarını kalıcı olarak +%18 artırır; yüksek plato ve köprü savunmalarını ölümcül yapar.";
                    }
                    else
                    {
                        title = "MEŞALE BASKINI (Kalıcı Terfi)";
                        desc = "Akıncıların hareket hızını +%15 ve düşman binalarına/kervanlarına verdikleri kuşatma hasarını +%30 artırır.";
                    }
                    costLine = "Maliyet: 35 Erzak, 35 Odun, 80 Altın, Gereksinim: Savaş Kampı";
                    reqLine = unlocked ? "<color=#7EE88A>Bu geliştirme zaten aktif!</color>"
                            : isOk ? "<color=#7EE88A>Araştırmaya Hazır, Anında açmak için tıkla</color>"
                            : $"<color=#FF6858>! {fail}</color>";
                    break;
                }
            }

            _tooltipTitleText.text = title;
            _tooltipCostText.text = costLine;
            _tooltipDescText.text = desc;
            _tooltipReqText.text = reqLine;
        }

        private static bool Near(Color c, float r, float g, float b)
        {
            return Mathf.Abs(c.r - r) < 0.005f && Mathf.Abs(c.g - g) < 0.005f && Mathf.Abs(c.b - b) < 0.005f;
        }

        // ---------------------------------------------------------------- selection bar
        private void RefreshSelectionBar(bool isPlayer)
        {
            RTSPlayerController pc = RTSPlayerController.Instance;
            bool anyGroup = false;
            if (isPlayer && pc != null)
                for (int g = 0; g < 6; g++) if (pc.GetControlGroupCount(g + 1) > 0) { anyGroup = true; break; }
            bool hasSelBld = isPlayer && pc != null && pc.SelectedBuilding != null && pc.SelectedBuilding.IsSpawned;
            bool show = isPlayer && pc != null && (pc.SelectedUnits.Count > 0 || hasSelBld || pc.CurrentMode != PlacementCommandMode.None || anyGroup);
            if (_selBar.activeSelf != show) _selBar.SetActive(show);
            if (!show) return;

            if (_demolishBtn != null && _demolishBtn.gameObject.activeSelf != hasSelBld)
                _demolishBtn.gameObject.SetActive(hasSelBld);

            for (int g = 0; g < 6; g++)
            {
                int cnt = pc.GetControlGroupCount(g + 1);
                _groupPillTexts[g].text = cnt > 0 ? $"{g + 1} ({cnt})" : $"{g + 1}";
                _groupPillBgs[g].color = cnt > 0 ? new Color(0.42f, 0.56f, 0.72f) : new Color(0.26f, 0.29f, 0.34f);
            }

            if (pc.CurrentMode != PlacementCommandMode.None)
            {
                _selText.text = $"<color=#FFE27A><b>YERLEŞTİR: {FormatPlacementModeTr(pc.CurrentMode)}</b></color>  <color=#A8A296>- haritaya sol tık, iptal: sağ tık / ESC</color>";
                return;
            }
            if (hasSelBld && pc.SelectedUnits.Count == 0)
            {
                var sb = pc.SelectedBuilding;
                string bName = sb.BType == BuildingType.Watchtower ? "GÖZCÜ KULESİ" : "OCAK";
                string buildInfo = sb.BType == BuildingType.Watchtower && sb.BuildProgress.Value < 1f
                    ? $" <color=#FFE27A>(İnşa %{sb.BuildProgress.Value * 100f:F0})</color>"
                    : "";
                _selText.text = $"<b>{bName}</b>{buildInfo}  <color=#9BE38A>{sb.Health.Value:F0}/{sb.MaxHealth.Value:F0} HP</color>";
                return;
            }
            if (pc.SelectedUnits.Count == 0)
            {
                _selText.text = "<color=#A8A296>Seçim yok, sol tık veya kutu çizerek asker seç.</color>";
                return;
            }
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
            _selText.text =
                $"<b>SEÇİLİ {pc.SelectedUnits.Count}</b>   <color=#FF9A5C>{sv} Kalkanlı</color>   <color=#9BE38A>{sr} Okçu</color>   <color=#FFD36A>{sa} Akıncı</color>" +
                (sc > 0 ? $"   <color=#8FD3FF>{sc} Keşifçi</color>" : "") +
                "   <color=#A8A296>- sağ tık: yürü / saldır</color>";
        }

        // ---------------------------------------------------------------- tutorial
        private int CountMyUnits(int team)
        {
            int n = 0;
            for (int u = 0; u < NetworkUnit.AllUnits.Count; u++)
            {
                NetworkUnit unit = NetworkUnit.AllUnits[u];
                if (unit != null && unit.IsSpawned && unit.OwnerTeamId.Value == team && !unit.IsScout.Value) n++;
            }
            return n;
        }

        private int MyQueuedUnits(int team)
        {
            int q = 0;
            for (int b = 0; b < NetworkBuilding.AllBuildings.Count; b++)
            {
                NetworkBuilding bld = NetworkBuilding.AllBuildings[b];
                if (bld != null && bld.IsSpawned && bld.OwnerTeamId.Value == team) q += bld.CraftQueueCount.Value;
            }
            return q;
        }

        private void SetTutorialStep(int step)
        {
            _tutStep = step;
            if (step >= 99) TutorialDone = true; // finished or closed: next matches start with the full HUD
            if (step == 8) _tutDoneTimer = 11f;
            if (step == 9) _tutDoneTimer = 6f;
        }

        private void CountMyNodes(int team, out int ownedTotal, out int outposts, out NetworkResourceNode freeOwned, out NetworkResourceNode nearestNeutral)
        {
            ownedTotal = 0;
            outposts = 0;
            freeOwned = null;
            nearestNeutral = null;

            NetworkBuilding th = RTSPlayerController.FindTeamTownHall(team);
            Vector3 refPos = th != null ? th.transform.position : Vector3.zero;
            float bestFreeD = float.MaxValue;
            float bestNeutD = float.MaxValue;

            for (int i = 0; i < NetworkResourceNode.AllNodes.Count; i++)
            {
                NetworkResourceNode n = NetworkResourceNode.AllNodes[i];
                if (n == null || !n.IsSpawned || n.IsSubmerged()) continue;
                float dSq = (n.transform.position - refPos).sqrMagnitude;
                if (n.OwnerPlayerId.Value == team)
                {
                    ownedTotal++;
                    if (n.HasOutpost.Value) outposts++;
                    else if (dSq < bestFreeD) { bestFreeD = dSq; freeOwned = n; }
                }
                else if (n.OwnerPlayerId.Value < 0 && dSq < bestNeutD)
                {
                    bestNeutD = dSq;
                    nearestNeutral = n;
                }
            }
        }

        private void RefreshTutorial(RTSMatchManager mgr, int myTeam, bool isPlayer)
        {
            bool eligible = isPlayer && MatchLaunchConfig.Mode != LaunchMode.WatchAI;
            if (!eligible || _tutStep >= 99)
            {
                if (_tutRoot.activeSelf) _tutRoot.SetActive(false);
                if (_tutArrow.gameObject.activeSelf) _tutArrow.gameObject.SetActive(false);
                if (_tutGlow.gameObject.activeSelf) _tutGlow.gameObject.SetActive(false);
                return;
            }

            int units = CountMyUnits(myTeam);
            CountMyNodes(myTeam, out int ownedNodes, out int outposts, out NetworkResourceNode freeOwned, out NetworkResourceNode nearestNeutral);

            if (_tutStep < 0)
            {
                _tutStep = 0;
                _tutMinUnits = units;
                _tutInitialOutposts = outposts;
                _tutInitialOwnedNodes = ownedNodes;
            }
            if (units < _tutMinUnits) _tutMinUnits = units;
            bool trained = units > _tutMinUnits;
            int queued = MyQueuedUnits(myTeam);
            bool builtNewOutpost = outposts > _tutInitialOutposts;
            bool capturedNewNode = ownedNodes > _tutInitialOwnedNodes || freeOwned != null;

            RTSPlayerController pc = RTSPlayerController.Instance;
            bool hasSelected = pc != null && (pc.HasSelectedUnitsOnce || pc.SelectedUnits.Count > 0);
            bool inScoutPhase = mgr.CurrentPhase == ClimatePhase.ScoutSetup;

            // Steps (short, one action each, the target always glows):
            // 0 select · 1 capture a zone · 2 build an outpost · 3 income · 4 open units · 5 training
            // 6 War Camp · 7 first upgrade · 8 seasons / migration info · 9 done
            bool hasWarCamp = false;
            for (int b = 0; b < NetworkBuilding.AllBuildings.Count; b++)
            {
                NetworkBuilding bld = NetworkBuilding.AllBuildings[b];
                if (bld != null && bld.IsSpawned && bld.OwnerTeamId.Value == myTeam && bld.BType == BuildingType.WarCamp) { hasWarCamp = true; break; }
            }
            NetPlayerEconomyState myPs = mgr.PlayersNet[myTeam];
            bool hasUpgrade = myPs.UpgradesMask != 0;

            NetworkBuilding myHall = RTSPlayerController.FindTeamTownHall(myTeam);
            bool campSettled = myHall != null && !myHall.AwaitingFirstDeploy.Value &&
                               (myHall.CurrentTHState == TownHallState.Deployed || myHall.CurrentTHState == TownHallState.Unpacking);
            if (_tutStep == 0 && campSettled) _tutStep = 1;
            if (_tutStep == 1 && (capturedNewNode || builtNewOutpost)) _tutStep = 2;
            if (_tutStep == 2 && builtNewOutpost) { _tutStep = 3; _tutIncomeTimer = 6.5f; }
            if (_tutStep == 3)
            {
                if (!inScoutPhase)
                {
                    _tutIncomeTimer -= Time.unscaledDeltaTime;
                    if (_tutIncomeTimer <= 0f || queued > 0 || trained) _tutStep = 4;
                }
            }
            if (_tutStep >= 4 && _tutStep < 6 && trained) SetTutorialStep(6);
            else if (_tutStep == 4 && queued > 0) _tutStep = 5;
            if (_tutStep == 6 && hasWarCamp) SetTutorialStep(7);
            if (_tutStep == 7 && hasUpgrade) SetTutorialStep(8);

            Vector2 target = Vector2.zero;
            bool hasTarget = false;
            bool arrowFromLeft = false;
            float glowSize = 0f;

            _tutPingTimer -= Time.unscaledDeltaTime;

            switch (_tutStep)
            {
                case 0:
                {
                    if (_tutPingTimer <= 0f && BattleVFX.Instance != null && myHall != null)
                    {
                        _tutPingTimer = 1.4f;
                        BattleVFX.Instance.SpawnRing(myHall.transform.position, 7f, 1.1f, new Color(1f, 0.86f, 0.35f, 0.95f));
                    }
                    bool placing = pc != null && pc.CurrentMode == PlacementCommandMode.RelocateNomadCamp;
                    bool moving = myHall != null && !myHall.AwaitingFirstDeploy.Value;
                    _tutText.text = moving
                        ? "<color=#E07B39><b>1/7  KAMP KURULUYOR</b></color>\nKervan yerine gidiyor. Varınca kamp açılır."
                        : placing
                            ? "<color=#E07B39><b>1/7  KAMPINI KUR</b></color>\nYerleşmek istediğin yere <b>sol tıkla</b>.\n<color=#A8A296>Kıyı zengin ama sel basar, yayla güvenlidir.</color>"
                            : "<color=#E07B39><b>1/7  KAMPINI KUR</b></color>\nKervanını yerleştir: aşağıdaki düğmeye ya da <b>Space</b> tuşuna bas.";
                    break;
                }
                case 1:
                {
                    if (_tutPingTimer <= 0f && nearestNeutral != null && BattleVFX.Instance != null)
                    {
                        _tutPingTimer = 1.4f;
                        BattleVFX.Instance.SpawnRing(nearestNeutral.transform.position, 9.5f, 1.15f, new Color(0.45f, 0.92f, 1f, 0.95f));
                    }
                    _tutText.text = "<color=#E07B39><b>2/7  İLK BÖLGEYİ AL</b></color>\n" +
                                    "Gözcünü seç (sol tık), sonra <b>mavi halkaya sağ tıkla</b>.\n<color=#A8A296>Gözcü orada durunca bölge senin olur.</color>";
                    break;
                }
                case 2:
                {
                    bool placingOutpost = pc != null && pc.CurrentMode == PlacementCommandMode.BuildResourceOutpost;
                    if (placingOutpost)
                    {
                        if (_tutPingTimer <= 0f && freeOwned != null && BattleVFX.Instance != null)
                        {
                            _tutPingTimer = 1.2f;
                            BattleVFX.Instance.SpawnRing(freeOwned.transform.position, 9.5f, 1.0f, new Color(0.45f, 1f, 0.55f, 0.95f));
                        }
                        _tutText.text = "<color=#FFD36A><b>3/7  KAMPI YERLEŞTİR</b></color>\n" +
                                        "<b>Yeşil halkaya sol tıkla.</b>\n<color=#A8A296>Kamp, işçisiz sürekli kaynak üretir.</color>";
                    }
                    else if (_page != CmdPage.Build)
                    {
                        _tutText.text = "<color=#FFD36A><b>3/7  KAYNAK KAMPI KUR</b></color>\n" +
                                        "Bölge senin! <b>İNŞA [H]</b> düğmesine tıkla.";
                        hasTarget = true;
                        target = new Vector2(14f + 166f, 14f + 62f);
                        glowSize = 104f;
                    }
                    else
                    {
                        _tutText.text = "<color=#FFD36A><b>3/7  KAYNAK KAMPI KUR</b></color>\n" +
                                        "<b>Kaynak Kampı [E]</b> simgesine tıkla.\n<color=#A8A296>40 Odun, 10 Altın</color>";
                        hasTarget = true;
                        target = new Vector2(248f + 18f + 100f + 45f, 14f + 176f - 38f - 45f);
                        glowSize = 104f;
                    }
                    break;
                }
                case 3:
                {
                    EcoBreakdown eco = ComputeBreakdown(mgr, myTeam);
                    _tutText.text = inScoutPhase
                        ? $"<color=#9BE38A><b>KAMP KURULDU!</b></color>\nGelir, keşif bitince (<b>{Mathf.Max(0f, mgr.ClimateNet.Value.PhaseTimeRemaining):F0} sn</b>) akmaya başlar.\n<color=#A8A296>Bu arada bir bölge daha al.</color>"
                        : $"<color=#9BE38A><b>GELİRİN ARTTI!</b></color>\nSol üstte: Erzak {Rate(eco.NetF)}  Odun {Rate(eco.NetT)}  Altın {Rate(eco.NetG)}\n<color=#A8A296>Kırmızı = azalıyor. Erzak eksiye düşerse Erzak bölgesi al.</color>";
                    break;
                }
                case 4:
                {
                    if (_page != CmdPage.Units)
                    {
                        _tutText.text = "<color=#FFD36A><b>4/7  ASKER ÜRET</b></color>\n" +
                                        "<b>BİRLİK [U]</b> düğmesine tıkla.";
                        hasTarget = true;
                        target = new Vector2(14f + 58f, 14f + 62f);
                        glowSize = 104f;
                    }
                    else
                    {
                        bool ok = mgr.CanQueueUnitDetailed(myTeam, UnitType.Vanguard, out ResourceBundle cost, out string fail);
                        _tutText.text = "<color=#FFD36A><b>4/7  ASKER ÜRET</b></color>\n" +
                                        "<b>Kalkanlı [Z]</b>'ye tıkla. Sağdaki panel kimin kimi yendiğini gösterir.\n" +
                                        (ok ? "<color=#9BE38A>Kaynağın yeterli.</color>" : $"<color=#FF8A6A>{fail}</color>");
                        hasTarget = true;
                        target = new Vector2(248f + 18f + 45f, 14f + 176f - 38f - 45f);
                        glowSize = 104f;
                        arrowFromLeft = true;
                    }
                    break;
                }
                case 5:
                {
                    float prog = 0f;
                    for (int b = 0; b < NetworkBuilding.AllBuildings.Count; b++)
                    {
                        NetworkBuilding bld = NetworkBuilding.AllBuildings[b];
                        if (bld != null && bld.IsSpawned && bld.OwnerTeamId.Value == myTeam && bld.CraftQueueCount.Value > 0)
                            prog = Mathf.Max(prog, bld.CraftProgress.Value);
                    }
                    _tutText.text = $"<color=#FFD36A><b>EĞİTİM SÜRÜYOR  %{prog * 100f:F0}</b></color>\n" +
                                    "Büyük simge yetişen asker, küçükler sıradakiler (en fazla 4).\n<color=#A8A296>Asker Ana Kamp'ın yanında çıkar.</color>";
                    hasTarget = _page == CmdPage.Units;
                    target = new Vector2(248f + 342f + 15f, 14f + 176f - 96f);
                    glowSize = 0f;
                    break;
                }
                case 6:
                {
                    if (_page != CmdPage.Build)
                    {
                        _tutText.text = "<color=#FFD36A><b>5/7  SAVAŞ KAMPI KUR</b></color>\n" +
                                        "<b>İNŞA [H]</b> içinden <b>Savaş Kampı [T]</b>.\n<color=#A8A296>2. üretim sırası + geliştirmeleri açar.</color>";
                        hasTarget = true;
                        target = new Vector2(14f + 166f, 14f + 62f);
                        glowSize = 104f;
                    }
                    else
                    {
                        _tutText.text = "<color=#FFD36A><b>5/7  SAVAŞ KAMPI KUR</b></color>\n" +
                                        "<b>Savaş Kampı [T]</b>'ye tıkla, kampının yanına yerleştir.\n<color=#A8A296>20 Erzak, 65 Odun, 25 Altın</color>";
                        hasTarget = true;
                        target = new Vector2(248f + 18f + 200f + 45f, 14f + 176f - 38f - 45f);
                        glowSize = 104f;
                    }
                    break;
                }
                case 7:
                {
                    if (_page != CmdPage.Upgrades)
                    {
                        _tutText.text = "<color=#FFD36A><b>6/7  GELİŞTİRME AÇ</b></color>\n" +
                                        "Sol alttaki <b>GELİŞTİR</b> düğmesine tıkla.\n<color=#A8A296>Kırmızı sayı = alınabilecek geliştirme.</color>";
                        hasTarget = true;
                        target = new Vector2(14f + 44f, 14f + 140f);
                        glowSize = 70f;
                    }
                    else
                    {
                        _tutText.text = "<color=#FFD36A><b>6/7  GELİŞTİRME AÇ</b></color>\n" +
                                        "En çok kullandığın askerin geliştirmesini seç.\n<color=#A8A296>Kalıcıdır, tüm o tür askerlere işler.</color>";
                        hasTarget = true;
                        target = new Vector2(248f + 18f + 45f, 14f + 176f - 38f - 45f);
                        glowSize = 104f;
                        arrowFromLeft = true;
                    }
                    break;
                }
                case 8:
                {
                    _tutText.text = "<color=#FFD36A><b>7/7  MEVSİMLERE DİKKAT</b></color>\n" +
                                    "Üstteki sayaç bir sonraki krizi gösterir. Kriz yaklaşınca\nekranın ortasında uyarı çıkar. <b>Sel gelince [R] ile yükseğe göç et!</b>";
                    hasTarget = true;
                    target = new Vector2(14f + 112f, 14f + 140f);
                    glowSize = 70f;
                    _tutDoneTimer -= Time.unscaledDeltaTime;
                    if (_tutDoneTimer <= 0f) SetTutorialStep(9);
                    break;
                }
                default:
                    _tutText.text = "<b><color=#9BE38A>REHBER TAMAMLANDI!</color></b>\n" +
                                    "Bölge al, Kaynak Kampı kur, ordunu büyüt, krizlerde göç et.\n<color=#A8A296>Son ayakta kalan kazanır.</color>";
                    _tutDoneTimer -= Time.unscaledDeltaTime;
                    if (_tutDoneTimer <= 0f) SetTutorialStep(99);
                    break;
            }

            bool showAction = _tutStep == 0 && myHall != null && myHall.AwaitingFirstDeploy.Value &&
                              (pc == null || pc.CurrentMode != PlacementCommandMode.RelocateNomadCamp);
            if (_tutActionBtn.gameObject.activeSelf != showAction) _tutActionBtn.gameObject.SetActive(showAction);

            bool tipOpen = _tooltipPanel.activeSelf;
            if (_tutRoot.activeSelf == tipOpen) _tutRoot.SetActive(!tipOpen);
            bool showArrow = hasTarget && !IsPauseMenuOpen;
            if (_tutArrow.gameObject.activeSelf != showArrow) _tutArrow.gameObject.SetActive(showArrow);
            bool showGlow = showArrow && glowSize > 0f;
            if (_tutGlow.gameObject.activeSelf != showGlow) _tutGlow.gameObject.SetActive(showGlow);
            if (showArrow)
            {
                float bob = Mathf.Sin(Time.unscaledTime * 5f) * 7f;
                float half = glowSize > 0f ? glowSize * 0.5f : 20f;
                // above the target, or (for slots inside the command card) from the left so the title stays readable
                _tutArrow.localEulerAngles = new Vector3(0f, 0f, arrowFromLeft ? 90f : 0f);
                _tutArrow.anchoredPosition = arrowFromLeft ? target + new Vector2(-(half + 22f + bob), 0f)
                                                           : target + new Vector2(0f, half + 22f + bob);
                _tutArrow.SetAsLastSibling();
            }
            if (showGlow)
            {
                float pulse = 1f + 0.08f * Mathf.Sin(Time.unscaledTime * 6f);
                _tutGlow.anchoredPosition = target;
                _tutGlow.sizeDelta = new Vector2(glowSize, glowSize) * pulse;
                Image gi = _tutGlow.GetComponent<Image>();
                gi.color = new Color(1f, 1f, 1f, 0.65f + 0.35f * Mathf.Sin(Time.unscaledTime * 6f));
            }
        }

        // ---------------------------------------------------------------- victory
        private void RefreshVictory(RTSMatchManager mgr)
        {
            NetClimateState c = mgr.ClimateNet.Value;
            if (c.WinnerPlayerId < 0)
            {
                if (_victoryBanner.activeSelf) _victoryBanner.SetActive(false);
                return;
            }
            if (!_victoryBanner.activeSelf) _victoryBanner.SetActive(true);
            int winSide = TeamRelations.Side(c.WinnerPlayerId);
            string members = "";
            int memberCount = 0;
            for (int t = 0; t < mgr.PlayersNet.Count; t++)
            {
                if (!mgr.IsSlotActive(t) || TeamRelations.Side(t) != winSide) continue;
                if (members.Length > 0) members += "  +  ";
                Color mc = Color.Lerp(RTSTeamColors.GetColor(t), Color.white, 0.2f);
                members += $"<color=#{ColorUtility.ToHtmlStringRGB(mc)}>{TeamDisplayName(mgr, t)}</color>";
                memberCount++;
            }
            int me = mgr.GetLocalPlayerTeamId();
            string verdict = me < 0 ? "" : (TeamRelations.AreAllies(me, c.WinnerPlayerId) ? "<color=#9BE38A>ZAFER</color>\n" : "<color=#FF6A4C>YENİLGİ</color>\n");
            _victoryText.font = UISkin.PickFont(StripTags(members) + "ZAFERYENİLGİ", true);
            _victoryText.text = memberCount > 1
                ? $"{verdict}<size=24>{TeamRelations.SideName(winSide).ToUpper()} ADAYI FETHETTİ</size>\n<size=18>{members}</size>"
                : $"{verdict}<size=24>{members} ADAYI FETHETTİ</size>";
        }

        // =====================================================================
        // SHARED HELPERS (economy, names, tooltips, actions)
        // =====================================================================

        private static string TeamDisplayName(RTSMatchManager mgr, int team)
        {
            if (mgr.LobbySlots != null && team >= 0 && team < mgr.LobbySlots.Count)
            {
                NetLobbySlot s = mgr.LobbySlots[team];
                if (s.Kind == (int)LobbySlotKind.Human) return $"T{team + 1} {s.Name}";
            }
            AIArchetype arch = team >= 0 && team < mgr.PlayersNet.Count ? (AIArchetype)mgr.PlayersNet[team].Archetype : AIArchetype.Warlord;
            return $"T{team + 1} Bot - {ArchetypeTr(arch)}";
        }

        private struct EcoBreakdown
        {
            public bool Active;
            public float ThF, ThT, ThG;
            public bool Underdog;
            public float OutF, OutT, OutG;
            public int NF, NT, NG;
            public float Upkeep, HearthBurn, LeaderTax;
            public float Supply;
            public int Cap, Yurts, Zones, Hearths;
            public float UpkeepMult, Bracket;
            public float NetF => ThF + OutF - Upkeep - LeaderTax * 0.6f;
            public float NetT => ThT + OutT;
            public float NetG => ThG + OutG - HearthBurn - LeaderTax * 0.6f;
        }

        private void CycleFollow(int dir)
        {
            RTSMatchManager mgr = RTSMatchManager.Instance;
            if (mgr == null) return;
            int start = _followTeam < 0 ? 0 : _followTeam;
            for (int step = 1; step <= 4; step++)
            {
                int t = ((start + dir * step) % 4 + 4) % 4;
                if (mgr.IsSlotActive(t)) { _followTeam = t; break; }
            }
            NetworkBuilding th = RTSPlayerController.FindTeamTownHall(_followTeam);
            if (th != null && RTSCameraController.Instance != null) RTSCameraController.Instance.FocusWorldPoint(th.transform.position);
            _topRefresh = 0f;
        }

        private EcoBreakdown ComputeBreakdown(RTSMatchManager mgr, int team)
        {
            EcoBreakdown e = new EcoBreakdown();
            if (team < 0 || team >= mgr.PlayersNet.Count) return e;
            NetPlayerEconomyState ps = mgr.PlayersNet[team];
            SimBalanceConfig cfg = mgr.Config;
            e.Active = !ps.IsEliminated;
            e.Cap = ps.SupplyCap;
            e.Supply = ps.CurrentSupply;
            e.UpkeepMult = ps.UpkeepMultiplier;
            if (!e.Active) return e;

            NetworkBuilding th = RTSPlayerController.FindTeamTownHall(team);
            for (int b = 0; b < NetworkBuilding.AllBuildings.Count; b++)
            {
                NetworkBuilding bld = NetworkBuilding.AllBuildings[b];
                if (bld == null || !bld.IsSpawned || bld.OwnerTeamId.Value != team) continue;
                if (bld.BType == BuildingType.NomadYurt && bld.CurrentTHState == TownHallState.Deployed) e.Yurts++;
                else if (bld.BType == BuildingType.Hearth) e.Hearths++;
            }
            bool scout = mgr.CurrentPhase == ClimatePhase.ScoutSetup;
            e.Underdog = mgr.IsTeamUnderdog(team);
            if (!scout && th != null && th.CurrentTHState == TownHallState.Deployed)
            {
                float scav = e.Underdog ? 1.35f : 1f;
                e.ThF = 2.1f * scav; e.ThT = 1.5f * scav; e.ThG = 1.35f * scav;
            }

            int centerNodes = 0;
            for (int n = 0; n < NetworkResourceNode.AllNodes.Count; n++)
            {
                NetworkResourceNode node = NetworkResourceNode.AllNodes[n];
                if (node == null || !node.IsSpawned || node.OwnerPlayerId.Value != team) continue;
                e.Zones++;
                if (!node.HasOutpost.Value || node.IsSubmerged()) continue;
                if (node.IsSpecialContestNode.Value) centerNodes++;
                float rate = scout ? 0f : mgr.ComputeNodeClimateMultiplier(team, node) * node.YieldMultiplier.Value;
                if (node.Type == ResourceType.Food) { e.NF++; e.OutF += cfg.BaseFoodYield * rate; }
                else if (node.Type == ResourceType.Timber) { e.NT++; e.OutT += cfg.BaseTimberYield * rate; }
                else { e.NG++; e.OutG += cfg.BaseGoldCoalYield * rate; }
            }

            if (!scout)
            {
                float yurtRelief = Mathf.Max(0.85f, 1.0f - e.Yurts * 0.025f);
                e.Upkeep = ps.CurrentSupply * cfg.BaseUpkeepPerSupply * ps.UpkeepMultiplier * yurtRelief;
                if (mgr.CurrentPhase == ClimatePhase.WinterFreeze) e.HearthBurn = e.Hearths * 0.45f;
                if (centerNodes >= 2 && team == mgr.EvaluateLeaderId()) e.LeaderTax = (centerNodes - 1) * cfg.CenterNodeMaintenancePerSec;
            }
            e.Bracket = ps.CurrentSupply <= cfg.Bracket1Supply ? 1f : ps.CurrentSupply <= cfg.Bracket2Supply ? cfg.Bracket2Multiplier : cfg.Bracket3Multiplier;
            return e;
        }

        private static string Rate(float perSec)
        {
            float perMin = perSec * 60f;
            if (Mathf.Abs(perMin) < 0.5f) return "<color=#B8B0A0>±0/dk</color>";
            return perMin >= 0f ? $"<color=#9BE38A>+{perMin:F0}/dk</color>" : $"<color=#FF7A5C>{perMin:F0}/dk</color>";
        }

        private static string Line(float perSec, string what)
        {
            if (Mathf.Abs(perSec) < 0.005f) return "";
            string v = perSec >= 0f ? $"<color=#9BE38A>+{perSec:F1}/sn</color>" : $"<color=#FF7A5C>−{-perSec:F1}/sn</color>";
            return $"{v}   {what}\n";
        }

        private static string ClimateNote(ClimatePhase p, ResourceType r)
        {
            switch (p)
            {
                case ClimatePhase.Drought:
                    return r == ResourceType.Food ? "Kuraklık: üs tarlaları ×0.25, VAHA ×2" : r == ResourceType.Timber ? "Kuraklık: odun ×0.65" : "";
                case ClimatePhase.WinterFreeze:
                    return r == ResourceType.GoldCoal ? "Kış: KÖMÜR noktaları ×2, diğerleri ×0.5" : "Kış: ×0.5 (Ocak yanındaysa ×0.95)";
                case ClimatePhase.Flood:
                    return "Sel: sadece yüksek platolar üretir (×1.45)";
                case ClimatePhase.FloodRetreat2x:
                    return "Sel çekildi: kıyı vadileri ×2";
                case ClimatePhase.ScoutSetup:
                    return "Keşif evresi: henüz üretim yok";
                default:
                    return "";
            }
        }

        private string BuildResourceTooltip(RTSMatchManager mgr, NetPlayerEconomyState ps, EcoBreakdown e, int res, ClimatePhase phase)
        {
            string under = e.Underdog ? " <color=#FFD36A>(geride olana ×1.35)</color>" : "";
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            switch (res)
            {
                case 0:
                    sb.Append($"<size=18><b><color=#FFDB6B>ERZAK</color>  {ps.Food:F0}</b></size>\n<color=#B8B0A0>Asker eğitmek ve orduyu doyurmak için.</color>\n\n");
                    sb.Append(Line(e.ThF, "Ana Kamp taban üretimi" + under));
                    sb.Append(Line(e.OutF, $"{e.NF} Erzak kampı  <color=#B8B0A0>{ClimateNote(phase, ResourceType.Food)}</color>"));
                    sb.Append(Line(-e.Upkeep, $"Ordu bakımı ({e.Supply:F0} nüfus, ×{e.UpkeepMult:F2})"));
                    sb.Append(Line(-e.LeaderTax * 0.6f, "Lider vergisi (2+ merkez bölge)"));
                    sb.Append($"\n<b>Net: {Rate(e.NetF)}</b>\n");
                    sb.Append(ps.IsStarving ? "<color=#FF5A3C><b>AÇLIK! Ordu %22 güç kaybediyor.</b></color>" : "<color=#B8B0A0><i>Erzak 0'a inerse ordu açlıktan zayıflar.</i></color>");
                    break;
                case 1:
                    sb.Append($"<size=18><b><color=#8CE36B>ODUN</color>  {ps.Timber:F0}</b></size>\n<color=#B8B0A0>Bina kurmak için (Çadır, Savaş Kampı, Kule...).</color>\n\n");
                    sb.Append(Line(e.ThT, "Ana Kamp taban üretimi" + under));
                    sb.Append(Line(e.OutT, $"{e.NT} Odun kampı  <color=#B8B0A0>{ClimateNote(phase, ResourceType.Timber)}</color>"));
                    sb.Append($"\n<b>Net: {Rate(e.NetT)}</b>");
                    break;
                case 2:
                    sb.Append($"<size=18><b><color=#FFB32E>ALTIN / KÖMÜR</color>  {ps.GoldCoal:F0}</b></size>\n<color=#B8B0A0>Okçu, Akıncı ve geliştirmeler; kışın ısınma.</color>\n\n");
                    sb.Append(Line(e.ThG, "Ana Kamp taban üretimi" + under));
                    sb.Append(Line(e.OutG, $"{e.NG} Altın kampı  <color=#B8B0A0>{ClimateNote(phase, ResourceType.GoldCoal)}</color>"));
                    sb.Append(Line(-e.HearthBurn, $"{e.Hearths} Ocak yakıtı (kış)"));
                    sb.Append(Line(-e.LeaderTax * 0.6f, "Lider vergisi (2+ merkez bölge)"));
                    sb.Append($"\n<b>Net: {Rate(e.NetG)}</b>");
                    break;
                default:
                    sb.Append($"<size=18><b><color=#8FD3FF>NÜFUS</color>  {ps.CurrentSupply:F0} / {ps.SupplyCap}</b></size>\n");
                    sb.Append("<color=#B8B0A0>Her asker nüfus kullanır (Akıncı daha fazla).</color>\n\n");
                    sb.Append($"Ana Kamp: {mgr.Config.BaseTownHallSupply}   +   {e.Yurts} Çadır × {mgr.Config.YurtSupplyBonus}\n");
                    sb.Append($"Bakım çarpanı: <b>×{e.UpkeepMult:F2}</b>  (ordu kademesi ×{e.Bracket:F2})\n");
                    sb.Append($"Sahip olunan bölge: {e.Zones}, Kaynak kampı: {e.NF + e.NT + e.NG}\n\n");
                    sb.Append(ps.CurrentSupply + 1f > ps.SupplyCap
                        ? "<color=#FF7A5C><b>Nüfus dolu, [Q] Çadır kur (+5)</b></color>"
                        : $"<color=#9BE38A>{ps.SupplyCap - ps.CurrentSupply:F0} birimlik yer var.</color>");
                    break;
            }
            return sb.ToString();
        }

        private static string ArchetypeTr(AIArchetype a)
        {
            switch (a)
            {
                case AIArchetype.Warlord: return "Warlord";
                case AIArchetype.Outrider: return "Outrider";
                case AIArchetype.Highlander: return "Highlander";
                case AIArchetype.NomadKing: return "Nomad King";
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
                    string beats = index == 0 ? "Akıncı" : index == 1 ? "Kalkanlı" : "Okçu";
                    string extra = ps.CurrentSupply + neededSup > ps.SupplyCap ? "\n<color=#FF6858>NÜFUS DOLU</color>" : $"\n<color=#9BE38A>Yener: {beats}</color>";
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
                        subText = "<color=#7EE88A><b>AÇILDI</b></color>\n<color=#9BE38A>Aktif Terfi</color>";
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

        private void TriggerHumanDeckAction(int index)
        {
            RTSMatchManager mgr = RTSMatchManager.Instance;
            RTSPlayerController pc = RTSPlayerController.Instance;
            if (mgr == null) return;
            int myTeam = mgr.GetLocalPlayerTeamId();
            if (myTeam < 0) return;
            if (IsActionLocked(index)) return;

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
