using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;
using RTS.Simulation;

namespace RTS.Gameplay
{
    /// <summary>
    /// "What needs my attention?" layer for the local player (client-side, visuals only):
    /// - Screen-edge arrows toward off-screen battles, attacked zones / camps and the bonus event (click = jump there).
    /// - Alert list on the left ("Erzak bölgen alınıyor!", "Ana Kampın saldırı altında!", "Erzak bitiyor!"), click = jump.
    /// - Left slide-in alert card when the season changes or a bonus event starts (slides in, holds, slides out).
    /// - Compact, dismissible crisis countdown bar with a Hide toggle (also in Settings / Pause Menu).
    /// - Capture bars above resource zones that are being taken or are contested.
    /// </summary>
    public class GameplayAlertsUI : MonoBehaviour
    {
        public static GameplayAlertsUI Instance { get; private set; }

        private const string HideCrisisWarningKey = "NOMARA_DisableCrisisBanner";
        public static bool HideCrisisWarning
        {
            get => PlayerPrefs.GetInt(HideCrisisWarningKey, 0) == 1;
            set { PlayerPrefs.SetInt(HideCrisisWarningKey, value ? 1 : 0); PlayerPrefs.Save(); }
        }

        private Canvas _canvas;
        private RectTransform _root;

        // ---- stacked season / event alerts (each appears center -> lerps to top-left stack, stays 30s, dismissible)
        private class EventCard
        {
            public GameObject Go;
            public RectTransform Rect;
            public CanvasGroup Group;
            public float Timer;
            public Vector2 CurrentPos;
            public bool HasDockedPos;
        }
        private readonly List<EventCard> _eventCards = new List<EventCard>();
        private const int MaxEventCards = 4;
        private const float BannerDuration = 30f;
        private const float BannerWidth = 460f;
        private const float BannerHeight = 116f;
        private const float BannerGap = 10f;
        private const float BannerRestLeftX = 14f;
        private const float BannerRestTopY = -70f;
        private Image _flash;
        private float _flashTimer;
        private Color _flashColor;
        private GameObject _countdownRoot;
        private RectTransform _countdownRect;
        private CanvasGroup _countdownGroup;
        private Text _countdown;
        private Text _countdownTip;
        private Button _countdownShowBtn;
        private bool _crisisDismissedThisWave;
        private float _countdownAnimElapsed;
        private const float CountdownWidth = 620f;
        private const float CountdownHeight = 76f;
        private const float CountdownRestTopY = -64f;
        private const float IntroFadeTime = 0.28f;
        private const float CenterHoldTime = 1.85f;
        private const float LerpTravelTime = 0.75f;
        private int _lastPhase = -1;
        private bool _lastWarning;
        private int _lastSubEvent;

        // ---- alerts
        private class AlertRow { public GameObject Go; public Text Txt; public Image Bar; public float Time; public Vector3 Pos; public bool HasPos; }
        private readonly List<AlertRow> _alerts = new List<AlertRow>();
        private const int MaxAlerts = 4;
        private const float AlertLife = 9f;
        private readonly Dictionary<string, float> _cooldowns = new Dictionary<string, float>();

        // ---- edge indicators
        private enum Kind { Battle, Attack, Zone, Event }
        private class Indicator { public string Key; public Kind Kind; public Vector3 Pos; public float Expire; public string Label; }
        private readonly Dictionary<string, Indicator> _indicators = new Dictionary<string, Indicator>();
        private class Arrow { public GameObject Go; public RectTransform Rt; public RectTransform ArrowRt; public Image ArrowImg; public Image Icon; public Text Txt; public Vector3 Target; }
        private readonly List<Arrow> _arrows = new List<Arrow>();
        private const int MaxArrows = 8;

        // ---- capture widgets
        private class CapWidget { public GameObject Go; public RectTransform Rt; public RectTransform Fill; public Image FillImg; public Text Txt; }
        private readonly List<CapWidget> _caps = new List<CapWidget>();
        private const int MaxCaps = 12;

        // ---- detection state
        private struct Hit { public Vector3 Pos; public float Time; public int Team; }
        private readonly List<Hit> _hits = new List<Hit>();
        private readonly Dictionary<NetworkUnit, float> _unitHp = new Dictionary<NetworkUnit, float>();
        private readonly Dictionary<NetworkBuilding, float> _bldHp = new Dictionary<NetworkBuilding, float>();
        private readonly Dictionary<NetworkResourceNode, float> _nodeProg = new Dictionary<NetworkResourceNode, float>();
        private readonly Dictionary<NetworkResourceNode, float> _nodeProgChanged = new Dictionary<NetworkResourceNode, float>();
        private readonly Dictionary<NetworkResourceNode, int> _nodeOwner = new Dictionary<NetworkResourceNode, int>();
        private float _scanTimer;
        private float _foodSampleTimer;
        private float _lastFood = -1f;
        private float _foodSlope;
        private bool _wasInMatch;
        private readonly List<string> _tmpKeys = new List<string>();

        private void Awake()
        {
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        private void Start()
        {
            Build();
        }

        // =====================================================================
        // BUILD
        // =====================================================================

        private void Build()
        {
            GameObject cgo = new GameObject("RTS_AlertsCanvas");
            cgo.transform.SetParent(transform, false);
            _canvas = cgo.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 30;
            CanvasScaler scaler = cgo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;
            cgo.AddComponent<GraphicRaycaster>();
            _root = (RectTransform)cgo.transform;

            // colour flash (full screen, never blocks clicks)
            GameObject fgo = UISkin.Node("SeasonFlash", cgo.transform);
            UISkin.Rect(fgo, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            _flash = fgo.AddComponent<Image>();
            _flash.raycastTarget = false;
            _flash.color = new Color(0f, 0f, 0f, 0f);
            fgo.SetActive(false);

            // capture widgets (under everything else)
            for (int i = 0; i < MaxCaps; i++) _caps.Add(MakeCapWidget(cgo.transform, i));

            // crisis countdown (flat NOMARA style, no accent line; appears prominently at center -> lerps to top-center)
            Image cdPanel = UISkin.Panel("CrisisCountdownBar", cgo.transform, "panel_dark", Color.white, raycast: false);
            _countdownRect = UISkin.Rect(cdPanel.gameObject, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 0.5f),
                new Vector2(0f, CountdownRestTopY - CountdownHeight * 0.5f), new Vector2(CountdownWidth, CountdownHeight));
            _countdownRoot = cdPanel.gameObject;
            _countdownGroup = _countdownRoot.AddComponent<CanvasGroup>();

            _countdown = UISkin.LabelAt(_countdownRoot.transform, "", 22, FontStyle.Normal, TextAnchor.MiddleLeft, new Color(1f, 0.82f, 0.45f),
                new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(22f, -10f), new Vector2(490f, 30f));
            UISkin.AsTitle(_countdown);
            _countdown.fontSize = 22;
            _countdownTip = UISkin.LabelAt(_countdownRoot.transform, "", 15, FontStyle.Normal, TextAnchor.MiddleLeft, new Color(0.96f, 0.94f, 0.88f),
                new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(22f, -42f), new Vector2(490f, 24f));

            Button hideCountdownBtn = UISkin.Button(_countdownRoot.transform, "Gizle ✕", new Vector2(-14f, 0f), new Vector2(82f, 30f), () =>
            {
                _crisisDismissedThisWave = true;
            }, fontSize: 13, anchor: new Vector2(1f, 0.5f));
            ((RectTransform)hideCountdownBtn.transform).pivot = new Vector2(1f, 0.5f);
            _countdownRoot.SetActive(false);

            // readable restore pill shown when the player dismisses the current crisis bar
            _countdownShowBtn = UISkin.Button(cgo.transform, "Kriz Uyarısı · Göster", new Vector2(0f, -64f), new Vector2(270f, 30f), () =>
            {
                _crisisDismissedThisWave = false;
                HideCrisisWarning = false;
                _countdownAnimElapsed = IntroFadeTime + CenterHoldTime + LerpTravelTime;
            }, fontSize: 13, anchor: new Vector2(0.5f, 1f));
            ((RectTransform)_countdownShowBtn.transform).pivot = new Vector2(0.5f, 1f);
            _countdownShowBtn.gameObject.SetActive(false);

            for (int i = 0; i < MaxArrows; i++) _arrows.Add(MakeArrow(cgo.transform, i));
        }

        private CapWidget MakeCapWidget(Transform parent, int i)
        {
            GameObject go = UISkin.Node("CaptureBar_" + i, parent);
            RectTransform rt = UISkin.Rect(go, Vector2.zero, Vector2.zero, new Vector2(0.5f, 0f), Vector2.zero, new Vector2(150f, 34f));
            Image bg = go.AddComponent<Image>();
            bg.color = new Color(0.03f, 0.04f, 0.06f, 0.82f);
            bg.raycastTarget = false;
            Text t = UISkin.LabelAt(go.transform, "", 13, FontStyle.Bold, TextAnchor.MiddleCenter, Color.white,
                new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -1f), new Vector2(150f, 18f));
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            GameObject track = UISkin.Node("Track", go.transform);
            UISkin.Rect(track, new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(6f, 5f), new Vector2(138f, 9f));
            Image ti = track.AddComponent<Image>();
            ti.color = new Color(0.16f, 0.17f, 0.2f, 1f);
            ti.raycastTarget = false;
            GameObject fill = UISkin.Node("Fill", track.transform);
            RectTransform frt = UISkin.Rect(fill, new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(0f, 0.5f), Vector2.zero, new Vector2(0f, 0f));
            Image fi = fill.AddComponent<Image>();
            fi.raycastTarget = false;
            go.SetActive(false);
            return new CapWidget { Go = go, Rt = rt, Fill = frt, FillImg = fi, Txt = t };
        }

        private Arrow MakeArrow(Transform parent, int i)
        {
            GameObject go = UISkin.Node("EdgeIndicator_" + i, parent);
            RectTransform rt = UISkin.Rect(go, Vector2.zero, Vector2.zero, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(64f, 64f));
            Image hit = go.AddComponent<Image>();
            hit.color = new Color(0f, 0f, 0f, 0.001f);
            Button btn = go.AddComponent<Button>();
            btn.targetGraphic = hit;
            Arrow a = new Arrow { Go = go, Rt = rt };
            btn.onClick.AddListener(() => Focus(a.Target));

            GameObject disc = UISkin.Node("Disc", go.transform);
            UISkin.Rect(disc, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(46f, 46f));
            Image di = disc.AddComponent<Image>();
            di.sprite = UISkin.Get("btn_round");
            di.type = Image.Type.Sliced;
            di.raycastTarget = false;
            a.Icon = UISkin.Icon("Icon", go.transform, "ico_units", Vector2.zero, new Vector2(28f, 28f));

            GameObject arrowGo = UISkin.Node("Arrow", go.transform);
            a.ArrowRt = UISkin.Rect(arrowGo, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(26f, 32f));
            a.ArrowImg = arrowGo.AddComponent<Image>();
            a.ArrowImg.sprite = UISkin.Get("tut_arrow");
            a.ArrowImg.preserveAspect = true;
            a.ArrowImg.raycastTarget = false;

            a.Txt = UISkin.LabelAt(go.transform, "", 13, FontStyle.Bold, TextAnchor.UpperCenter, Color.white,
                new Vector2(0.5f, 0f), new Vector2(0.5f, 1f), new Vector2(0f, -2f), new Vector2(200f, 20f));
            a.Txt.horizontalOverflow = HorizontalWrapMode.Overflow;
            go.SetActive(false);
            return a;
        }

        private AlertRow MakeAlertRow()
        {
            GameObject go = UISkin.Node("Alert", _root);
            UISkin.Rect(go, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(-440f, -70f), new Vector2(420f, 44f));
            Image bg = UISkin.Panel("Bg", go.transform, "panel_dark", Color.white, raycast: true);
            UISkin.Rect(bg.gameObject, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            Button btn = bg.gameObject.AddComponent<Button>();
            btn.targetGraphic = bg;
            AlertRow row = new AlertRow { Go = go };
            btn.onClick.AddListener(() => { if (row.HasPos) Focus(row.Pos); });
            GameObject bar = UISkin.Node("Stripe", go.transform);
            UISkin.Rect(bar, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(10f, 0f), new Vector2(10f, 10f)); // colour dot, not a stripe
            row.Bar = bar.AddComponent<Image>();
            row.Bar.raycastTarget = false;
            row.Txt = UISkin.LabelAt(go.transform, "", 15, FontStyle.Bold, TextAnchor.MiddleLeft, Color.white,
                new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(18f, 0f), new Vector2(392f, 40f));
            return row;
        }

        // =====================================================================
        // PUBLIC
        // =====================================================================

        /// <summary>Adds a clickable alert to the left list (deduplicated by key with a cooldown).</summary>
        public void PushAlert(string key, string text, Color color, Vector3? worldPos, float cooldown = 15f, bool sound = true)
        {
            float now = Time.unscaledTime;
            if (_cooldowns.TryGetValue(key, out float until) && now < until) return;
            _cooldowns[key] = now + cooldown;
            if (_root == null) return;

            AlertRow row = _alerts.Count >= MaxAlerts ? _alerts[_alerts.Count - 1] : MakeAlertRow();
            if (_alerts.Count >= MaxAlerts) _alerts.RemoveAt(_alerts.Count - 1);
            _alerts.Insert(0, row);
            row.Txt.text = text;
            row.Bar.color = color;
            row.Time = now;
            row.HasPos = worldPos.HasValue;
            row.Pos = worldPos ?? Vector3.zero;
            row.Go.SetActive(true);
            if (sound && RTSAudioManager.Instance != null) RTSAudioManager.Instance.PlayError();
        }

        private static void Focus(Vector3 p)
        {
            if (RTSCameraController.Instance != null) RTSCameraController.Instance.FocusWorldPoint(p);
        }

        // =====================================================================
        // UPDATE
        // =====================================================================

        private void Update()
        {
            if (_canvas == null) return;
            RTSMatchManager mgr = RTSMatchManager.Instance;
            bool inMatch = mgr != null && mgr.IsSpawned && mgr.MatchStarted.Value &&
                           NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;
            if (inMatch != _wasInMatch)
            {
                _wasInMatch = inMatch;
                ResetState();
                _canvas.gameObject.SetActive(inMatch);
            }
            if (!inMatch) return;

            bool paused = NorthgardHUD.IsPauseMenuOpen;
            int me = mgr.GetLocalPlayerTeamId();
            bool player = me >= 0 && me < mgr.PlayersNet.Count && !mgr.PlayersNet[me].IsEliminated &&
                          MatchLaunchConfig.Mode != LaunchMode.WatchAI;

            UpdateSeason(mgr, player);
            UpdateBanner();

            _scanTimer -= Time.unscaledDeltaTime;
            if (_scanTimer <= 0f)
            {
                _scanTimer = 0.25f;
                ScanDamage(mgr, me, player);
                ScanZones(mgr, me, player);
                ScanSubEvent(mgr);
            }
            if (player) ScanFood(mgr, me);

            UpdateAlerts();
            UpdateArrows(paused);
            UpdateCaptureWidgets(mgr, me, paused);
        }

        private void ResetState()
        {
            _lastPhase = -1;
            _lastWarning = false;
            _lastSubEvent = 0;
            _hits.Clear();
            _unitHp.Clear();
            _bldHp.Clear();
            _nodeProg.Clear();
            _nodeProgChanged.Clear();
            _nodeOwner.Clear();
            _indicators.Clear();
            _cooldowns.Clear();
            _lastFood = -1f;
            _foodSlope = 0f;
            _crisisDismissedThisWave = false;
            _countdownAnimElapsed = 0f;
            for (int i = 0; i < _eventCards.Count; i++) if (_eventCards[i].Go != null) Destroy(_eventCards[i].Go);
            _eventCards.Clear();
            for (int i = 0; i < _alerts.Count; i++) if (_alerts[i].Go != null) Destroy(_alerts[i].Go);
            _alerts.Clear();
            if (_countdownRoot != null) _countdownRoot.SetActive(false);
            if (_countdownShowBtn != null) _countdownShowBtn.gameObject.SetActive(false);
        }

        // ---------------------------------------------------------------- seasons
        private static string PhaseName(ClimatePhase p)
        {
            switch (p)
            {
                case ClimatePhase.ScoutSetup: return "KEŞİF";
                case ClimatePhase.Drought: return "KURAKLIK";
                case ClimatePhase.WinterFreeze: return "KIŞ VE DON";
                case ClimatePhase.Flood: return "SEL";
                case ClimatePhase.FloodRetreat2x: return "SULAR ÇEKİLDİ";
                default: return "ILIMAN DÖNEM";
            }
        }

        private static string PhaseTodo(ClimatePhase p, int tier)
        {
            switch (p)
            {
                case ClimatePhase.ScoutSetup: return "Kampını iyi bir yere kur ve yakındaki kaynak bölgelerini al.";
                case ClimatePhase.Drought: return "Tarlalar az verir, ortadaki VAHA'ları al (2x Erzak).";
                case ClimatePhase.WinterFreeze: return "Üretim yarıya düştü, OCAK kur, KÖMÜR noktalarını al (2x).";
                case ClimatePhase.Flood:
                    return tier >= 3 ? "Sadece TAÇ KALESİ kuru kaldı, oraya göç et [R]!"
                                     : "Deniz yükseliyor, ordunu ve kampını yüksek yere taşı [R]!";
                case ClimatePhase.FloodRetreat2x: return "Vadiler kısa süre 2x verimli, hemen geri al!";
                default: return "Bölge al, Kaynak Kampı kur, ordunu büyüt.";
            }
        }

        private static Color PhaseColor(ClimatePhase p)
        {
            switch (p)
            {
                case ClimatePhase.Drought: return new Color(1f, 0.62f, 0.25f);
                case ClimatePhase.WinterFreeze: return new Color(0.55f, 0.85f, 1f);
                case ClimatePhase.Flood: return new Color(0.3f, 0.55f, 1f);
                case ClimatePhase.FloodRetreat2x: return new Color(0.5f, 1f, 0.55f);
                case ClimatePhase.ScoutSetup: return new Color(0.6f, 0.85f, 1f);
                default: return new Color(0.65f, 0.95f, 0.6f);
            }
        }

        private void UpdateSeason(RTSMatchManager mgr, bool player)
        {
            NetClimateState c = mgr.ClimateNet.Value;
            ClimatePhase cur = (ClimatePhase)c.CurrentPhase;
            ClimatePhase next = (ClimatePhase)c.NextPhase;

            if ((int)cur != _lastPhase)
            {
                bool first = _lastPhase < 0;
                _lastPhase = (int)cur;
                Color pc = PhaseColor(cur);
                bool crisis = cur == ClimatePhase.Drought || cur == ClimatePhase.WinterFreeze || cur == ClimatePhase.Flood;
                ShowLeftAlert(crisis ? "KRİZ" : "YENİ MEVSİM", PhaseName(cur), PhaseTodo(cur, c.PermanentWaterTier), pc);
                if (!first) Flash(pc);
            }

            // countdown before a crisis (appears prominently at center -> lerps up under top bar; per-crisis dismissible)
            bool warn = c.EarlyWarningActive;
            bool hasCount = warn && c.PhaseTimeRemaining > 0.2f;
            if (warn && !_lastWarning)
            {
                _crisisDismissedThisWave = false;
                _countdownAnimElapsed = 0f;
                if (RTSAudioManager.Instance != null) RTSAudioManager.Instance.PlayEventHorn();
            }
            if (!warn) _crisisDismissedThisWave = false;
            _lastWarning = warn;

            bool hiddenNow = HideCrisisWarning || _crisisDismissedThisWave;
            bool showBar = hasCount && !hiddenNow;
            bool showRestore = hasCount && hiddenNow;
            if (_countdownRoot != null && _countdownRoot.activeSelf != showBar) _countdownRoot.SetActive(showBar);
            if (_countdownShowBtn != null && _countdownShowBtn.gameObject.activeSelf != showRestore) _countdownShowBtn.gameObject.SetActive(showRestore);

            if (hasCount)
            {
                bool finalFlood = next == ClimatePhase.Flood && c.PermanentWaterTier >= 2;
                string what = finalFlood ? "BÜYÜK SON SEL" : PhaseName(next);
                int secs = Mathf.CeilToInt(c.PhaseTimeRemaining);
                Color col = Color.Lerp(PhaseColor(next), Color.white, 0.28f);
                col.a = 1f;

                if (showBar)
                {
                    string todo = finalFlood ? "Taç Kalesi'ne göç et [R]" : PhaseTodo(next, c.PermanentWaterTier + 1);
                    _countdown.color = col;
                    _countdown.text = $"{what} — {secs} sn içinde!";
                    if (_countdownTip != null) _countdownTip.text = todo;

                    _countdownAnimElapsed += Time.unscaledDeltaTime;
                    UpdateCountdownMotion();
                }
                else if (showRestore && _countdownShowBtn != null)
                {
                    UISkin.SetButtonLabel(_countdownShowBtn, $"{what} ({secs} sn)  ·  Göster");
                }
            }
        }

        private void UpdateCountdownMotion()
        {
            if (_countdownRect == null || _root == null) return;
            float h = _root.rect.height > 10f ? _root.rect.height : 1080f;
            Vector2 centerPos = new Vector2(0f, -h * 0.42f);
            Vector2 restPos = new Vector2(0f, CountdownRestTopY - CountdownHeight * 0.5f);

            float t = _countdownAnimElapsed;
            if (t < IntroFadeTime)
            {
                float u = Mathf.Clamp01(t / IntroFadeTime);
                float ease = 1f - (1f - u) * (1f - u) * (1f - u);
                _countdownRect.anchoredPosition = centerPos;
                _countdownRect.localScale = Vector3.one * Mathf.Lerp(1.24f, 1.14f, ease);
                if (_countdownGroup != null) _countdownGroup.alpha = u;
            }
            else if (t < IntroFadeTime + CenterHoldTime)
            {
                _countdownRect.anchoredPosition = centerPos;
                _countdownRect.localScale = Vector3.one * 1.14f;
                if (_countdownGroup != null) _countdownGroup.alpha = 1f;
            }
            else if (t < IntroFadeTime + CenterHoldTime + LerpTravelTime)
            {
                float u = Mathf.Clamp01((t - IntroFadeTime - CenterHoldTime) / LerpTravelTime);
                float ease = u < 0.5f ? 4f * u * u * u : 1f - Mathf.Pow(-2f * u + 2f, 3f) * 0.5f;
                _countdownRect.anchoredPosition = Vector2.Lerp(centerPos, restPos, ease);
                _countdownRect.localScale = Vector3.one * Mathf.Lerp(1.14f, 1f, ease);
                if (_countdownGroup != null) _countdownGroup.alpha = 1f;
            }
            else
            {
                _countdownRect.anchoredPosition = restPos;
                _countdownRect.localScale = Vector3.one;
                if (_countdownGroup != null) _countdownGroup.alpha = 1f;
            }
        }

        /// <summary>Spawns a stacked alert card: appears at center so it can't be missed, lerps smoothly to top-left stack, stays 30s.</summary>
        public void ShowLeftAlert(string sub, string title, string todo, Color color)
        {
            if (_root == null) return;

            while (_eventCards.Count >= MaxEventCards)
            {
                EventCard oldest = _eventCards[_eventCards.Count - 1];
                if (oldest.Go != null) Destroy(oldest.Go);
                _eventCards.RemoveAt(_eventCards.Count - 1);
            }

            Color accent = new Color(color.r, color.g, color.b, 1f);
            GameObject b = UISkin.Node("SeasonAlertCard", _root);
            float w = _root.rect.width > 10f ? _root.rect.width : 1920f;
            float h = _root.rect.height > 10f ? _root.rect.height : 1080f;
            Vector2 startCenter = new Vector2(w * 0.5f, -h * 0.42f);

            RectTransform rt = UISkin.Rect(b, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0.5f, 0.5f),
                startCenter, new Vector2(BannerWidth, BannerHeight));
            rt.localScale = Vector3.one * 1.18f;
            CanvasGroup cg = b.AddComponent<CanvasGroup>();
            cg.blocksRaycasts = true;
            cg.interactable = true;
            cg.alpha = 0f;

            Image band = UISkin.Panel("Bg", b.transform, "panel_dark", Color.white, raycast: false);
            UISkin.Rect(band.gameObject, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);

            Text subTxt = UISkin.LabelAt(b.transform, sub, 13, FontStyle.Bold, TextAnchor.MiddleLeft, Color.Lerp(accent, Color.white, 0.35f),
                new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(20f, -12f), new Vector2(340f, 20f));
            Text titleTxt = UISkin.LabelAt(b.transform, title, 28, FontStyle.Normal, TextAnchor.MiddleLeft, Color.Lerp(accent, Color.white, 0.55f),
                new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(20f, -32f), new Vector2(360f, 34f));
            titleTxt.font = UISkin.PickFont(System.Text.RegularExpressions.Regex.Replace(title ?? "", "<[^>]*>", ""), true);
            titleTxt.fontSize = 28;
            Text todoTxt = UISkin.LabelAt(b.transform, todo, 15, FontStyle.Normal, TextAnchor.UpperLeft, new Color(0.94f, 0.91f, 0.85f),
                new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(20f, -68f), new Vector2(420f, 42f));
            todoTxt.lineSpacing = 1.12f;

            EventCard card = new EventCard
            {
                Go = b,
                Rect = rt,
                Group = cg,
                Timer = BannerDuration,
                CurrentPos = startCenter
            };

            Button dismissBtn = UISkin.Button(b.transform, "Gizle ✕", new Vector2(-12f, -12f), new Vector2(74f, 26f), () =>
            {
                if (card.Go != null) Destroy(card.Go);
                _eventCards.Remove(card);
            }, fontSize: 12, anchor: new Vector2(1f, 1f));
            ((RectTransform)dismissBtn.transform).pivot = new Vector2(1f, 1f);

            _eventCards.Insert(0, card);
        }

        private void Flash(Color c)
        {
            _flashColor = c;
            _flashTimer = 1.1f;
            _flash.gameObject.SetActive(true);
        }

        private void UpdateBanner()
        {
            float dt = Time.unscaledDeltaTime;
            float w = _root != null && _root.rect.width > 10f ? _root.rect.width : 1920f;
            float h = _root != null && _root.rect.height > 10f ? _root.rect.height : 1080f;
            const float fadeOut = 0.55f;

            // Count center-phase cards so simultaneous events don't overlap at center either
            int centerSlot = 0;
            int dockedSlot = 0;
            for (int i = 0; i < _eventCards.Count; i++)
            {
                EventCard card = _eventCards[i];
                if (card.Go == null) continue;
                card.Timer -= dt;
                if (card.Timer <= 0f)
                {
                    Destroy(card.Go);
                    _eventCards.RemoveAt(i);
                    i--;
                    continue;
                }

                float elapsed = BannerDuration - card.Timer;
                bool inCenter = elapsed < IntroFadeTime + CenterHoldTime;
                int myCenterIdx = inCenter ? centerSlot++ : 0;
                int myDockIdx = dockedSlot++;

                Vector2 centerPos = new Vector2(w * 0.5f, -h * 0.42f - myCenterIdx * (BannerHeight + 14f));
                Vector2 restPos = new Vector2(BannerRestLeftX + BannerWidth * 0.5f,
                    BannerRestTopY - BannerHeight * 0.5f - myDockIdx * (BannerHeight + BannerGap));
                Vector2 exitPos = new Vector2(-BannerWidth * 0.6f, restPos.y);

                Vector2 pos;
                float scale = 1f;
                float a = 1f;

                if (elapsed < IntroFadeTime)
                {
                    float u = Mathf.Clamp01(elapsed / IntroFadeTime);
                    float ease = 1f - (1f - u) * (1f - u) * (1f - u);
                    pos = centerPos;
                    scale = Mathf.Lerp(1.18f, 1.08f, ease);
                    a = u;
                    card.CurrentPos = pos;
                }
                else if (elapsed < IntroFadeTime + CenterHoldTime)
                {
                    pos = Vector2.Lerp(card.CurrentPos, centerPos, Mathf.Clamp01(dt * 14f));
                    scale = 1.08f;
                    card.CurrentPos = pos;
                }
                else if (elapsed < IntroFadeTime + CenterHoldTime + LerpTravelTime)
                {
                    float u = Mathf.Clamp01((elapsed - IntroFadeTime - CenterHoldTime) / LerpTravelTime);
                    float ease = u < 0.5f ? 4f * u * u * u : 1f - Mathf.Pow(-2f * u + 2f, 3f) * 0.5f;
                    pos = Vector2.Lerp(centerPos, restPos, ease);
                    scale = Mathf.Lerp(1.08f, 1f, ease);
                    card.CurrentPos = pos;
                    card.HasDockedPos = true;
                }
                else if (card.Timer < fadeOut)
                {
                    float u = 1f - Mathf.Clamp01(card.Timer / fadeOut);
                    float ease = u * u * u;
                    pos = Vector2.Lerp(card.CurrentPos, exitPos, ease);
                    a = 1f - u;
                }
                else
                {
                    pos = card.HasDockedPos ? Vector2.Lerp(card.CurrentPos, restPos, Mathf.Clamp01(dt * 12f)) : restPos;
                    card.CurrentPos = pos;
                    card.HasDockedPos = true;
                }

                card.Group.alpha = Mathf.Clamp01(a);
                card.Rect.anchoredPosition = pos;
                card.Rect.localScale = Vector3.one * scale;
            }

            if (_flashTimer > 0f)
            {
                _flashTimer -= dt;
                Color c = _flashColor;
                c.a = 0.16f * Mathf.Clamp01(_flashTimer / 1.1f);
                _flash.color = c;
                if (_flashTimer <= 0f) _flash.gameObject.SetActive(false);
            }
        }

        // ---------------------------------------------------------------- bonus event
        private void ScanSubEvent(RTSMatchManager mgr)
        {
            NetClimateState c = mgr.ClimateNet.Value;
            int sub = c.ActiveSubEvent;
            if (sub != _lastSubEvent)
            {
                _lastSubEvent = sub;
                if (sub != (int)SubEventType.None)
                {
                    string name = sub == (int)SubEventType.MuffaloMigration ? "MUFFALO SÜRÜSÜ"
                                : sub == (int)SubEventType.FrozenCaravan ? "DONMUŞ KERVAN"
                                : "SÜRÜKLENEN KÜTÜKLER";
                    string reward = sub == (int)SubEventType.MuffaloMigration ? "Erzak + Altın"
                                  : sub == (int)SubEventType.FrozenCaravan ? "Altın + Odun"
                                  : "Odun + Altın";
                    ShowLeftAlert("BONUS OLAY", name, $"Askerlerini işaretli halkaya gönder, bedava {reward}! (ok işaretine tıkla)",
                               new Color(1f, 0.85f, 0.35f));
                    if (RTSAudioManager.Instance != null) RTSAudioManager.Instance.PlayEventHorn();
                }
            }
            if (sub != (int)SubEventType.None)
            {
                Vector3 p = NetworkSubEventActor.ActiveInstance != null ? NetworkSubEventActor.ActiveInstance.transform.position : c.SubEventWorldPos;
                string lbl = sub == (int)SubEventType.MuffaloMigration ? "Muffalo" : sub == (int)SubEventType.FrozenCaravan ? "Kervan" : "Kütükler";
                SetIndicator("subevent", Kind.Event, p, 1f, lbl);
            }
        }

        // ---------------------------------------------------------------- battles & attacks
        private bool IsMine(int team, int me) => me >= 0 && (team == me || TeamRelations.AreAllies(team, me));

        private void ScanDamage(RTSMatchManager mgr, int me, bool player)
        {
            float now = Time.unscaledTime;

            for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
            {
                NetworkUnit u = NetworkUnit.AllUnits[i];
                if (u == null || !u.IsSpawned) continue;
                float hp = u.Health.Value;
                if (_unitHp.TryGetValue(u, out float last) && hp < last - 0.5f)
                    _hits.Add(new Hit { Pos = u.transform.position, Time = now, Team = u.OwnerTeamId.Value });
                _unitHp[u] = hp;
            }

            for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
            {
                NetworkBuilding b = NetworkBuilding.AllBuildings[i];
                if (b == null || !b.IsSpawned) continue;
                float hp = b.Health.Value;
                bool hurt = _bldHp.TryGetValue(b, out float last) && hp < last - 0.5f;
                _bldHp[b] = hp;
                if (!hurt || !player || b.OwnerTeamId.Value != me) continue;
                if (b.IsWaterlogged.Value) continue; // flood damage has its own season warning

                Vector3 p = b.transform.position;
                bool th = b.BType == BuildingType.TownHall;
                SetIndicator("bld_" + b.NetworkObjectId, Kind.Attack, p, 5f, th ? "Ana Kamp!" : "Binan");
                if (th)
                    PushAlert("th_attack", "<color=#FF6A50>ANA KAMPIN SALDIRI ALTINDA!</color>  <color=#C9BFA8>(tıkla: git)</color>",
                              new Color(1f, 0.3f, 0.25f), p, 14f);
                else
                    PushAlert("bld_attack_" + b.NetworkObjectId, $"<color=#FF8A6A>{BattleFeedUI.BuildingName((int)b.BType)} saldırı altında!</color>",
                              new Color(1f, 0.45f, 0.3f), p, 18f);
            }

            // forget stale entries
            _hits.RemoveAll(h => now - h.Time > 4f);
            if (_unitHp.Count > NetworkUnit.AllUnits.Count + 32) _unitHp.Clear();
            if (_bldHp.Count > NetworkBuilding.AllBuildings.Count + 16) _bldHp.Clear();

            // cluster recent hits into battles
            bool[] used = new bool[_hits.Count];
            for (int i = 0; i < _hits.Count; i++)
            {
                if (used[i]) continue;
                Vector3 sum = _hits[i].Pos;
                int n = 1;
                bool mineHurt = IsMine(_hits[i].Team, me);
                used[i] = true;
                for (int j = i + 1; j < _hits.Count; j++)
                {
                    if (used[j] || (_hits[j].Pos - _hits[i].Pos).sqrMagnitude > 24f * 24f) continue;
                    used[j] = true;
                    sum += _hits[j].Pos;
                    n++;
                    if (IsMine(_hits[j].Team, me)) mineHurt = true;
                }
                if (n < 2) continue;
                Vector3 c = sum / n;
                bool involved = !player || mineHurt || AnyFriendlyNear(c, me, 28f);
                if (!involved) continue;

                string key = "battle_" + Mathf.RoundToInt(c.x / 40f) + "_" + Mathf.RoundToInt(c.z / 40f);
                SetIndicator(key, Kind.Battle, c, 3.5f, "Savaş");
                if (player && mineHurt && !OnScreen(c))
                    PushAlert(key, "<color=#FF8A6A>Askerlerin savaşıyor!</color>  <color=#C9BFA8>(tıkla: git)</color>",
                              new Color(1f, 0.4f, 0.3f), c, 20f);
            }
        }

        private static bool AnyFriendlyNear(Vector3 p, int me, float r)
        {
            float rSq = r * r;
            for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
            {
                NetworkUnit u = NetworkUnit.AllUnits[i];
                if (u == null || !u.IsSpawned) continue;
                int t = u.OwnerTeamId.Value;
                if (t != me && !TeamRelations.AreAllies(t, me)) continue;
                if ((u.transform.position - p).sqrMagnitude <= rSq) return true;
            }
            return false;
        }

        // ---------------------------------------------------------------- zones
        private void ScanZones(RTSMatchManager mgr, int me, bool player)
        {
            float now = Time.unscaledTime;
            for (int i = 0; i < NetworkResourceNode.AllNodes.Count; i++)
            {
                NetworkResourceNode n = NetworkResourceNode.AllNodes[i];
                if (n == null || !n.IsSpawned) continue;
                float prog = n.CaptureProgress.Value;
                if (!_nodeProg.TryGetValue(n, out float last) || Mathf.Abs(prog - last) > 0.01f)
                {
                    if (_nodeProg.ContainsKey(n) && prog > last) _nodeProgChanged[n] = now;
                    _nodeProg[n] = prog;
                }

                int owner = n.OwnerPlayerId.Value;
                bool hadOwner = _nodeOwner.TryGetValue(n, out int prevOwner);
                _nodeOwner[n] = owner;
                if (!player) continue;

                string res = MatchNarrator.ResName(n.Type);
                Vector3 p = n.transform.position;

                // lost a zone
                if (hadOwner && prevOwner == me && owner != me && owner >= 0)
                    PushAlert("lost_" + n.NetworkObjectId, $"<color=#FF7A5C>{res} bölgeni kaybettin!</color>  <color=#C9BFA8>T{owner + 1} aldı</color>",
                              new Color(1f, 0.4f, 0.25f), p, 10f);

                // my zone being taken right now
                int taker = n.CapturingPlayerId.Value;
                bool takingMine = owner == me && taker >= 0 && taker != me && !TeamRelations.AreAllies(taker, me) &&
                                  _nodeProgChanged.TryGetValue(n, out float ch) && now - ch < 1.5f;
                if (takingMine)
                {
                    SetIndicator("zone_" + n.NetworkObjectId, Kind.Zone, p, 2f, $"{res} %{prog:F0}");
                    PushAlert("zone_" + n.NetworkObjectId,
                              $"<color=#FFB35C>{res} bölgen ele geçiriliyor!</color>  <color=#C9BFA8>(tıkla: savun)</color>",
                              new Color(1f, 0.65f, 0.2f), p, 25f);
                }
            }
        }

        // ---------------------------------------------------------------- food
        private void ScanFood(RTSMatchManager mgr, int me)
        {
            _foodSampleTimer -= Time.unscaledDeltaTime;
            if (_foodSampleTimer > 0f) return;
            _foodSampleTimer = 1f;
            NetPlayerEconomyState ps = mgr.PlayersNet[me];
            float food = ps.Food;
            if (_lastFood >= 0f)
            {
                float d = food - _lastFood;
                // spending (unit / building purchase) is a sudden drop; only the steady drain counts
                if (d > -20f) _foodSlope = Mathf.Lerp(_foodSlope, d, 0.2f);
            }
            _lastFood = food;
            if (mgr.CurrentPhase == ClimatePhase.ScoutSetup) return;

            NetworkBuilding th = RTSPlayerController.FindTeamTownHall(me);
            Vector3? home = th != null ? th.transform.position : (Vector3?)null;
            if (ps.IsStarving)
                PushAlert("starving", "<color=#FF5A3C>ORDUN AÇ!</color> <color=#E8D8B0>Savaş gücü düştü, Erzak bölgesi al, Kaynak Kampı kur.</color>",
                          new Color(1f, 0.3f, 0.2f), home, 30f);
            else if (_foodSlope < -0.05f && food / -_foodSlope < 60f)
                PushAlert("food_low", $"<color=#FFB35C>Erzak {Mathf.CeilToInt(food / -_foodSlope)} sn içinde bitecek!</color> <color=#E8D8B0>Erzak Kaynak Kampı kur.</color>",
                          new Color(1f, 0.7f, 0.25f), home, 40f);
        }

        // ---------------------------------------------------------------- indicators
        private void SetIndicator(string key, Kind kind, Vector3 pos, float life, string label)
        {
            if (!_indicators.TryGetValue(key, out Indicator ind))
            {
                ind = new Indicator { Key = key };
                _indicators[key] = ind;
            }
            ind.Kind = kind;
            ind.Pos = pos;
            ind.Label = label;
            ind.Expire = Time.unscaledTime + life;
        }

        private static bool OnScreen(Vector3 p)
        {
            Camera cam = Camera.main;
            if (cam == null) return true;
            Vector3 v = cam.WorldToViewportPoint(p);
            return v.z > 0f && v.x > 0.03f && v.x < 0.97f && v.y > 0.05f && v.y < 0.93f;
        }

        private void UpdateArrows(bool paused)
        {
            float now = Time.unscaledTime;
            _tmpKeys.Clear();
            foreach (KeyValuePair<string, Indicator> kv in _indicators)
                if (now > kv.Value.Expire) _tmpKeys.Add(kv.Key);
            for (int i = 0; i < _tmpKeys.Count; i++) _indicators.Remove(_tmpKeys[i]);

            Camera cam = Camera.main;
            int used = 0;
            if (cam != null && !paused)
            {
                float scale = _canvas.scaleFactor > 0.01f ? _canvas.scaleFactor : 1f;
                float w = Screen.width / scale, h = Screen.height / scale;
                Vector2 centre = new Vector2(w * 0.5f, h * 0.5f);
                foreach (KeyValuePair<string, Indicator> kv in _indicators)
                {
                    if (used >= _arrows.Count) break;
                    Indicator ind = kv.Value;
                    if (OnScreen(ind.Pos)) continue;

                    Vector3 sp = cam.WorldToScreenPoint(ind.Pos);
                    Vector2 s = new Vector2(sp.x / scale, sp.y / scale);
                    if (sp.z < 0f) s = centre - (s - centre); // behind the camera: mirror
                    Vector2 dir = s - centre;
                    if (dir.sqrMagnitude < 1f) dir = Vector2.down;
                    dir.Normalize();

                    // clamp to a safe frame (keeps clear of the top bar and the bottom docks)
                    float left = 60f, right = w - 60f, bottom = 230f, top = h - 130f;
                    float tx = dir.x > 0f ? (right - centre.x) / dir.x : dir.x < 0f ? (left - centre.x) / dir.x : float.MaxValue;
                    float ty = dir.y > 0f ? (top - centre.y) / dir.y : dir.y < 0f ? (bottom - centre.y) / dir.y : float.MaxValue;
                    Vector2 pos = centre + dir * Mathf.Min(tx, ty);

                    Arrow a = _arrows[used++];
                    a.Target = ind.Pos;
                    if (!a.Go.activeSelf) a.Go.SetActive(true);
                    a.Rt.anchoredPosition = pos;
                    float ang = Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg;
                    a.ArrowRt.localEulerAngles = new Vector3(0f, 0f, ang + 90f);
                    a.ArrowRt.anchoredPosition = dir * 36f;

                    Color col; string icon;
                    switch (ind.Kind)
                    {
                        case Kind.Battle: col = new Color(1f, 0.35f, 0.28f); icon = "ico_units"; break;
                        case Kind.Attack: col = new Color(1f, 0.25f, 0.2f); icon = "ico_build"; break;
                        case Kind.Zone: col = new Color(1f, 0.68f, 0.25f); icon = "res_food"; break;
                        default: col = new Color(1f, 0.86f, 0.35f); icon = "ico_event"; break;
                    }
                    float pulse = 0.75f + 0.25f * Mathf.Sin(now * 7f + used);
                    a.ArrowImg.color = new Color(col.r, col.g, col.b, pulse);
                    Sprite isp = UISkin.Get(icon);
                    if (a.Icon.sprite != isp) a.Icon.sprite = isp;
                    a.Icon.color = isp != null ? Color.white : new Color(1f, 1f, 1f, 0f);
                    a.Txt.text = ind.Label;
                    a.Txt.color = Color.Lerp(col, Color.white, 0.35f);
                    a.Rt.localScale = Vector3.one * (ind.Kind == Kind.Battle || ind.Kind == Kind.Attack ? 1f + 0.06f * Mathf.Sin(now * 9f) : 1f);
                }
            }
            for (int i = used; i < _arrows.Count; i++)
                if (_arrows[i].Go.activeSelf) _arrows[i].Go.SetActive(false);
        }

        // ---------------------------------------------------------------- alerts list
        private void UpdateAlerts()
        {
            float now = Time.unscaledTime;
            int dockedCount = 0;
            for (int c = 0; c < _eventCards.Count; c++)
                if (_eventCards[c].Go != null && (BannerDuration - _eventCards[c].Timer) > IntroFadeTime + CenterHoldTime)
                    dockedCount++;
            float baseTopY = BannerRestTopY - dockedCount * (BannerHeight + BannerGap);
            for (int i = _alerts.Count - 1; i >= 0; i--)
            {
                AlertRow r = _alerts[i];
                float age = now - r.Time;
                if (age > AlertLife)
                {
                    Destroy(r.Go);
                    _alerts.RemoveAt(i);
                    continue;
                }
                RectTransform rt = (RectTransform)r.Go.transform;
                Vector2 want = new Vector2(14f, baseTopY - i * 50f);
                Vector2 cur = rt.anchoredPosition;
                if (cur.x < -300f) cur = new Vector2(-40f, want.y);
                rt.anchoredPosition = Vector2.Lerp(cur, want, 0.25f);
                CanvasGroup g = r.Go.GetComponent<CanvasGroup>();
                if (g == null) g = r.Go.AddComponent<CanvasGroup>();
                g.alpha = age > AlertLife - 1f ? AlertLife - age : Mathf.Clamp01(age / 0.2f);
            }
        }

        // ---------------------------------------------------------------- capture widgets
        private void UpdateCaptureWidgets(RTSMatchManager mgr, int me, bool paused)
        {
            Camera cam = Camera.main;
            int used = 0;
            if (cam != null && !paused)
            {
                float scale = _canvas.scaleFactor > 0.01f ? _canvas.scaleFactor : 1f;
                float now = Time.unscaledTime;
                for (int i = 0; i < NetworkResourceNode.AllNodes.Count && used < _caps.Count; i++)
                {
                    NetworkResourceNode n = NetworkResourceNode.AllNodes[i];
                    if (n == null || !n.IsSpawned || n.IsSubmerged()) continue;
                    if (FogOfWar.IsPositionHidden(n.transform.position)) continue;
                    Vector3 vp = cam.WorldToViewportPoint(n.transform.position);
                    if (vp.z <= 0f || vp.x < 0f || vp.x > 1f || vp.y < 0f || vp.y > 1f) continue;

                    int taker = n.CapturingPlayerId.Value;
                    float prog = n.CaptureProgress.Value;
                    bool capturing = taker >= 0 && prog > 0.5f && _nodeProgChanged.TryGetValue(n, out float ch) && now - ch < 1.5f;
                    int sides = SidesInside(n);
                    bool contested = !capturing && sides >= 2;
                    if (!capturing && !contested) continue;

                    CapWidget w = _caps[used++];
                    if (!w.Go.activeSelf) w.Go.SetActive(true);
                    Vector3 sp = cam.WorldToScreenPoint(n.transform.position + Vector3.up * 6.5f);
                    w.Rt.anchoredPosition = new Vector2(sp.x / scale, sp.y / scale);
                    string res = MatchNarrator.ResName(n.Type).ToUpper();
                    if (contested)
                    {
                        w.Txt.text = $"<color=#FF7A5C>{res}  ÇEKİŞMELİ</color>";
                        w.FillImg.color = new Color(1f, 0.45f, 0.3f);
                        w.Fill.sizeDelta = new Vector2(138f * Mathf.Clamp01(prog / 100f), 0f);
                    }
                    else
                    {
                        Color tc = RTSTeamColors.GetColor(taker);
                        string who = taker == me ? "SEN ALIYORSUN" : $"T{taker + 1} ALIYOR";
                        string col = ColorUtility.ToHtmlStringRGB(Color.Lerp(tc, Color.white, 0.35f));
                        w.Txt.text = $"<color=#{col}>{res}  {who} %{prog:F0}</color>";
                        w.FillImg.color = tc;
                        w.Fill.sizeDelta = new Vector2(138f * Mathf.Clamp01(prog / 100f), 0f);
                    }
                }
            }
            for (int i = used; i < _caps.Count; i++)
                if (_caps[i].Go.activeSelf) _caps[i].Go.SetActive(false);
        }

        private static int SidesInside(NetworkResourceNode n)
        {
            int mask = 0;
            float rSq = n.CaptureRadius * n.CaptureRadius;
            for (int i = 0; i < NetworkUnit.AllUnits.Count; i++)
            {
                NetworkUnit u = NetworkUnit.AllUnits[i];
                if (u == null || !u.IsSpawned || u.IsFloodMired.Value) continue;
                int t = u.OwnerTeamId.Value;
                if (t < 0 || t > 3) continue;
                if ((u.transform.position - n.transform.position).sqrMagnitude <= rSq) mask |= 1 << TeamRelations.Side(t);
            }
            int c = 0;
            for (int b = 0; b < 4; b++) if ((mask & (1 << b)) != 0) c++;
            return c;
        }
    }
}
