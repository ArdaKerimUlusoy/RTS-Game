using System.Collections.Generic;
using System.Threading.Tasks;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using RTS.Online;
using RTS.Simulation;

namespace RTS.Gameplay
{
    /// <summary>
    /// Main menu + pre-game lobby (Age of Empires style):
    ///   ANA MENÜ   → Tek Oyuncu (botlara karşı) · Çevrimiçi (Unity Relay/Lobby) · Yerel Ağ (IP) · Yapay Zekaları İzle
    ///   ÇEVRİMİÇİ  → Oyun kur (açık/özel) · Kodla katıl · Açık oyun listesi
    ///   LOBİ       → 4 slot: oyuncu / bot (kişilik seçimi) / açık / kapalı, Takım 1-4 seçimi, hazır, başlat
    /// The live island slowly orbits behind the menu. Lives on the HUD GameObject (added by NorthgardHUD).
    /// </summary>
    public class MainMenuUI : MonoBehaviour
    {
        public static MainMenuUI Instance { get; private set; }

        private enum MenuScreen { Main, Online, Lan, Settings }

        private static string s_noticeAfterReload;

        private Canvas _canvas;
        private GameObject _backdrop;
        private GameObject _mainRoot, _onlineRoot, _lanRoot, _settingsRoot, _lobbyRoot, _busyRoot, _confirmRoot;
        private MenuScreen _screen = MenuScreen.Main;

        // main
        private Text _servicesStatus;
        private Text _menuNotice;
        private float _menuNoticeTimer;

        // settings
        private Text _setMusicVal, _setSfxVal;
        private RectTransform _setMusicFill, _setSfxFill;
        private Button _setFullscreenBtn, _setQualityBtn, _setVectorsBtn, _setCrisisWarnBtn;

        // online
        private InputField _sessionNameInput, _codeInput;
        private Button _privacyBtn;
        private bool _createPrivate;
        private Text _onlineStatus;
        private readonly List<GameObject> _browserRows = new List<GameObject>();
        private Transform _browserList;

        // lan
        private InputField _ipInput, _portInput;

        // busy
        private Text _busyText;
        private bool _busy;
        private float _busySince;

        // lobby
        private Text _lobbyTitle, _lobbyCode, _lobbyStartReason, _lobbySummary, _lobbyToast;
        private Button _copyCodeBtn, _startBtn, _readyBtn, _seatBtn;
        private InputField _seedInput;
        private float _lobbyToastTimer;
        private float _lobbyRefresh;

        private class SlotRow
        {
            public GameObject Root;
            public Image Flag;
            public Image ColorBar;
            public Text Name;
            public Text Preview;
            public Text Status;
            public Button KindBtn;
            public Button ArchBtn;
            public Button TakeBtn;
            public Button[] SideBtns = new Button[4];
        }
        private readonly SlotRow[] _rows = new SlotRow[4];

        // confirm
        private Text _confirmText;

        // camera orbit
        private float _orbitAngle = 35f;
        private bool _wasListening;
        private bool _leaving;

        private static readonly string[] ArchetypeNames = { "Warlord", "Outrider", "Highlander", "Nomad King" };

        // =====================================================================
        // LIFECYCLE
        // =====================================================================

        private void Awake()
        {
            Instance = this;
            if (FindFirstObjectByType<EventSystem>() == null)
            {
                GameObject es = new GameObject("EventSystem");
                es.AddComponent<EventSystem>();
                es.AddComponent<InputSystemUIInputModule>();
            }
            MatchLaunchConfig.LocalPlayerName = PlayerPrefs.GetString("rts_player_name", "Oyuncu");
            NetworkPrefabIds.Apply();
            Build();
            RTSMatchManager.LobbyNotice += OnLobbyNotice;
            OnlineSessions.SessionEnded += OnOnlineSessionEnded;
        }

        private void OnDestroy()
        {
            RTSMatchManager.LobbyNotice -= OnLobbyNotice;
            OnlineSessions.SessionEnded -= OnOnlineSessionEnded;
            if (Instance == this) Instance = null;
        }

        private void Start()
        {
            if (!string.IsNullOrEmpty(s_noticeAfterReload))
            {
                ShowMenuNotice(s_noticeAfterReload);
                s_noticeAfterReload = null;
            }
            Time.timeScale = 1f;
        }

        private void OnOnlineSessionEnded()
        {
            if (!_leaving) ReturnToMainMenu("Oturum kapandı (kurucu oyundan çıktı).");
        }

        private void OnLobbyNotice(string msg, bool isError)
        {
            if (_lobbyToast == null) return;
            _lobbyToast.text = (isError ? "<color=#FF8A6A>! " : "<color=#B8F0A0>") + msg + "</color>";
            _lobbyToastTimer = 4.5f;
            if (NorthgardHUD.Instance != null && RTSMatchManager.Instance != null && RTSMatchManager.Instance.MatchStarted.Value)
                NorthgardHUD.Instance.ShowPlayerToast(msg, isError);
        }

        // =====================================================================
        // BUILD
        // =====================================================================

        private void Build()
        {
            GameObject cgo = new GameObject("RTS_MainMenuCanvas");
            cgo.transform.SetParent(transform, false);
            _canvas = cgo.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 40;
            CanvasScaler sc = cgo.AddComponent<CanvasScaler>();
            sc.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            sc.referenceResolution = new Vector2(1920f, 1080f);
            sc.matchWidthOrHeight = 0.5f;
            cgo.AddComponent<GraphicRaycaster>();

            // Full-screen vignette over the orbiting island
            _backdrop = UISkin.Node("Backdrop", cgo.transform);
            Stretch(_backdrop);
            Image vig = _backdrop.AddComponent<Image>();
            vig.sprite = UISkin.Get("vignette");
            vig.color = vig.sprite != null ? Color.white : new Color(0f, 0f, 0f, 0.55f);
            vig.raycastTarget = true; // blocks clicks to the 3D world while in menus

            BuildMain(cgo.transform);
            BuildOnline(cgo.transform);
            BuildLan(cgo.transform);
            BuildSettings(cgo.transform);
            BuildLobby(cgo.transform);
            BuildBusy(cgo.transform);
            BuildConfirm(cgo.transform);
            ShowScreen(MenuScreen.Main);
        }

        private static void Stretch(GameObject go)
        {
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        private Image CenterPanel(string name, Transform parent, string sprite, Vector2 pos, Vector2 size, Vector2? anchor = null)
        {
            Image p = UISkin.Panel(name, parent, sprite, Color.white, raycast: true);
            Vector2 a = anchor ?? new Vector2(0.5f, 0.5f);
            UISkin.Rect(p.gameObject, a, a, new Vector2(0.5f, 0.5f), pos, size);
            return p;
        }

        private void Title(Transform parent, string text, int size, float y, float width)
        {
            Text t = UISkin.LabelAt(parent, text, size, FontStyle.Normal, TextAnchor.MiddleCenter, UISkin.Gold,
                new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, y), new Vector2(width, size * 1.6f));
            UISkin.AsTitle(t);
            Shadow s = t.gameObject.AddComponent<Shadow>();
            s.effectColor = new Color(0f, 0f, 0f, 0.85f);
            s.effectDistance = new Vector2(2f, -3f);
        }

        // ---------------------------------------------------------------- MAIN
        private Text _menuDesc;

        private void BuildMain(Transform root)
        {
            _mainRoot = UISkin.Node("MainMenu", root);
            Stretch(_mainRoot);
            Transform c = _mainRoot.transform;

            GameObject shade = UISkin.Node("LeftShade", c);
            Stretch(shade);
            Image sh = shade.AddComponent<Image>();
            sh.sprite = UISkin.Get("menu_shade");
            sh.color = sh.sprite != null ? Color.white : new Color(0f, 0f, 0f, 0.45f);
            sh.raycastTarget = false;

            Text title = UISkin.LabelAt(c, "NOMARA", 78, FontStyle.Bold, TextAnchor.MiddleLeft, UISkin.TextLight,
                new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(106f, -86f), new Vector2(800f, 92f));
            UISkin.AsTitle(title);
            title.horizontalOverflow = HorizontalWrapMode.Overflow;
            Shadow ts = title.gameObject.AddComponent<Shadow>();
            ts.effectColor = new Color(0f, 0f, 0f, 0.9f);
            ts.effectDistance = new Vector2(3f, -4f);

            Text subtitle = UISkin.LabelAt(c, "İKLİMİN ŞEKİLLENDİRDİĞİ DÜNYA", 20, FontStyle.Normal, TextAnchor.MiddleLeft, UISkin.GoldDim,
                new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(110f, -176f), new Vector2(700f, 32f));
            UISkin.AsTitle(subtitle);
            subtitle.horizontalOverflow = HorizontalWrapMode.Overflow;

            _menuDesc = UISkin.LabelAt(c, "", 16, FontStyle.Normal, TextAnchor.UpperLeft, new Color(0.78f, 0.76f, 0.70f),
                new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(112f, -680f), new Vector2(540f, 44f));

            float y = -275f;
            const float step = 58f;
            UISkin.MenuItem(c, "OYNA", "Yapay zekaya karşı maç başlat.",
                new Vector2(110f, y), () => StartLocal(LaunchMode.LocalVsBots), _menuDesc, 32);
            UISkin.MenuItem(c, "ÇEVRİMİÇİ", "Oyun kur veya kodla katıl.",
                new Vector2(110f, y - step), () => ShowScreen(MenuScreen.Online), _menuDesc, 32);
            UISkin.MenuItem(c, "YEREL AĞ", "IP adresi ile yerel ağda oyna.",
                new Vector2(110f, y - step * 2f), () => ShowScreen(MenuScreen.Lan), _menuDesc, 32);
            UISkin.MenuItem(c, "İZLEYİCİ MODU", "Dört yapay zekanın savaşını izle.",
                new Vector2(110f, y - step * 3f), () => StartLocal(LaunchMode.WatchAI), _menuDesc, 30);
            UISkin.MenuItem(c, "AYARLAR", "Ses, ekran ve oyun ayarları.",
                new Vector2(110f, y - step * 4f), () => ShowScreen(MenuScreen.Settings), _menuDesc, 28);
            UISkin.MenuItem(c, "ÇIKIŞ", "Oyunu kapat.", new Vector2(110f, y - step * 5f - 6f), QuitGame, _menuDesc, 26);

            // Commander name (bottom-left) — sent to the lobby when you host or join
            Text nameLbl = UISkin.LabelAt(c, "KOMUTAN ADI", 14, FontStyle.Normal, TextAnchor.MiddleLeft, UISkin.GoldDim,
                new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(112f, 132f), new Vector2(300f, 22f));
            UISkin.AsTitle(nameLbl);
            _nameInput = UISkin.Input(c, MatchLaunchConfig.LocalPlayerName, "Adını yaz...", new Vector2(110f, 90f), new Vector2(360f, 46f), 20,
                new Vector2(0f, 0f));
            ((RectTransform)_nameInput.transform).pivot = new Vector2(0f, 0.5f);
            _nameInput.textComponent.color = Color.white;
            _nameInput.textComponent.fontSize = 18;
            _nameInput.onValueChanged.AddListener(v => SaveName(v, false));
            _nameInput.onEndEdit.AddListener(v => SaveName(v, true));
            _nameSavedLbl = UISkin.LabelAt(c, "", 13, FontStyle.Normal, TextAnchor.MiddleLeft, new Color(0.6f, 0.9f, 0.55f),
                new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(484f, 90f), new Vector2(260f, 22f));

            // Minimal online status dot only (bottom-left)
            _servicesStatus = UISkin.LabelAt(c, "", 16, FontStyle.Normal, TextAnchor.MiddleLeft, UISkin.TextMuted,
                new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(24f, 22f), new Vector2(30f, 24f));

            // Compact "How to play" card (bottom-right)
            Image info = UISkin.Panel("HowToPlay", c, "frame_wood", Color.white, raycast: true);
            UISkin.Rect(info.gameObject, new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-48f, 44f), new Vector2(460f, 220f));
            Text ht = UISkin.LabelAt(info.transform, "NASIL OYNANIR", 19, FontStyle.Normal, TextAnchor.MiddleLeft, UISkin.Gold,
                new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(24f, -18f), new Vector2(410f, 28f));
            UISkin.AsTitle(ht);
            Text it = UISkin.LabelAt(info.transform,
                "<color=#E9CB8B>1</color>  Askerlerinle kaynak noktalarında durup <b>bölge ele geçir</b>.\n" +
                "<color=#E9CB8B>2</color>  Bölgeye <b>Kaynak Kampı</b> kur; Erzak, Odun ve Altın akmaya başlar.\n" +
                "<color=#E9CB8B>3</color>  Gelirle <b>Kalkanlı, Okçu, Akıncı</b> yetiştir.\n" +
                "<color=#E9CB8B>4</color>  Kuraklık, Kış ve Sel haritayı değiştirir, kampını taşı!\n\n" +
                "<color=#A8A296><i>Rakibin tüm Ana Kamplarını yıkan kazanır.</i></color>",
                15, FontStyle.Normal, TextAnchor.UpperLeft, UISkin.TextLight, new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(24f, -54f), new Vector2(412f, 160f));
            it.lineSpacing = 1.12f;

            _menuNotice = UISkin.LabelAt(c, "", 18, FontStyle.Bold, TextAnchor.MiddleCenter, new Color(1f, 0.6f, 0.45f),
                new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(160f, -40f), new Vector2(900f, 40f));
        }

        // ---------------------------------------------------------------- ONLINE
        private void BuildOnline(Transform root)
        {
            _onlineRoot = UISkin.Node("OnlineMenu", root);
            Stretch(_onlineRoot);
            Image p = CenterPanel("OnlinePanel", _onlineRoot.transform, "frame_wood", Vector2.zero, new Vector2(1240f, 760f));
            Transform c = p.transform;
            Title(c, "ÇEVRİMİÇİ SAVAŞ", 36, -28f, 700f);
            UISkin.LabelAt(c, "Unity sunucuları üzerinden (Relay + Lobby), port açmana gerek yok, kodla arkadaşını çağır.", 15, FontStyle.Italic,
                TextAnchor.MiddleCenter, UISkin.TextMuted, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -124f), new Vector2(1100f, 24f));

            // Left: create
            Image create = UISkin.Panel("CreateCard", c, "panel_dark", Color.white);
            UISkin.Rect(create.gameObject, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(40f, -170f), new Vector2(560f, 250f));
            UISkin.AsTitle(UISkin.LabelAt(create.transform, "OYUN KUR", 22, FontStyle.Bold, TextAnchor.MiddleLeft, UISkin.Gold,
                new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(24f, -18f), new Vector2(300f, 30f)));
            _sessionNameInput = UISkin.Input(create.transform, "", "Oyun adı (ör. Arda'nın Adası)", new Vector2(24f, -92f), new Vector2(512f, 48f), 28,
                new Vector2(0f, 1f));
            ((RectTransform)_sessionNameInput.transform).pivot = new Vector2(0f, 0.5f);
            _privacyBtn = UISkin.Button(create.transform, "Herkese Açık", new Vector2(24f, -162f), new Vector2(220f, 46f), () =>
            {
                _createPrivate = !_createPrivate;
                UISkin.SetButtonLabel(_privacyBtn, _createPrivate ? "Özel (sadece kodla)" : "Herkese Açık");
            }, fontSize: 15, anchor: new Vector2(0f, 1f));
            ((RectTransform)_privacyBtn.transform).pivot = new Vector2(0f, 0.5f);
            Button createBtn = UISkin.Button(create.transform, "OYUN KUR", new Vector2(-24f, -162f), new Vector2(260f, 56f), OnCreateOnline,
                primary: true, fontSize: 19, anchor: new Vector2(1f, 1f));
            ((RectTransform)createBtn.transform).pivot = new Vector2(1f, 0.5f);
            UISkin.LabelAt(create.transform, "Lobide bot ekleyip takımları sen ayarlarsın.", 13, FontStyle.Italic, TextAnchor.MiddleLeft,
                UISkin.TextMuted, new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(24f, 20f), new Vector2(500f, 22f));

            // Left bottom: join by code
            Image join = UISkin.Panel("JoinCard", c, "panel_dark", Color.white);
            UISkin.Rect(join.gameObject, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(40f, -440f), new Vector2(560f, 190f));
            UISkin.AsTitle(UISkin.LabelAt(join.transform, "KODLA KATIL", 22, FontStyle.Bold, TextAnchor.MiddleLeft, UISkin.Gold,
                new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(24f, -18f), new Vector2(300f, 30f)));
            _codeInput = UISkin.Input(join.transform, "", "Katılma kodu (ör. K7Q2XD)", new Vector2(24f, -96f), new Vector2(300f, 52f), 12,
                new Vector2(0f, 1f));
            ((RectTransform)_codeInput.transform).pivot = new Vector2(0f, 0.5f);
            Button jb = UISkin.Button(join.transform, "KATIL", new Vector2(-24f, -96f), new Vector2(190f, 56f), OnJoinByCode,
                primary: true, fontSize: 19, anchor: new Vector2(1f, 1f));
            ((RectTransform)jb.transform).pivot = new Vector2(1f, 0.5f);

            // Right: browser
            Image br = UISkin.Panel("BrowserCard", c, "frame_parchment", Color.white);
            UISkin.Rect(br.gameObject, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-40f, -170f), new Vector2(580f, 460f));
            UISkin.AsTitle(UISkin.LabelAt(br.transform, "AÇIK OYUNLAR", 22, FontStyle.Bold, TextAnchor.MiddleLeft, UISkin.Gold,
                new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(24f, -20f), new Vector2(300f, 30f), outline: false));
            Button rb = UISkin.Button(br.transform, "Yenile", new Vector2(-20f, -36f), new Vector2(130f, 40f), RefreshBrowser, fontSize: 15,
                anchor: new Vector2(1f, 1f));
            ((RectTransform)rb.transform).pivot = new Vector2(1f, 0.5f);
            GameObject list = UISkin.Node("List", br.transform);
            UISkin.Rect(list, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(20f, -70f), new Vector2(540f, 370f));
            _browserList = list.transform;

            _onlineStatus = UISkin.LabelAt(c, "", 16, FontStyle.Bold, TextAnchor.MiddleCenter, UISkin.TextLight,
                new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 96f), new Vector2(1100f, 30f));
            UISkin.Button(c, "GERİ", new Vector2(0f, 44f), new Vector2(220f, 50f), () => ShowScreen(MenuScreen.Main), fontSize: 17,
                anchor: new Vector2(0.5f, 0f));
        }

        // ---------------------------------------------------------------- LAN
        private void BuildLan(Transform root)
        {
            _lanRoot = UISkin.Node("LanMenu", root);
            Stretch(_lanRoot);
            Image p = CenterPanel("LanPanel", _lanRoot.transform, "frame_wood", Vector2.zero, new Vector2(720f, 520f));
            Transform c = p.transform;
            Title(c, "YEREL AĞ", 34, -28f, 500f);
            UISkin.LabelAt(c, "Aynı ağdaki arkadaşınla IP adresi üzerinden oyna (Unity hesabı gerekmez).", 15, FontStyle.Italic, TextAnchor.MiddleCenter,
                UISkin.TextMuted, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -120f), new Vector2(640f, 24f));
            UISkin.LabelAt(c, "IP adresi", 16, FontStyle.Bold, TextAnchor.MiddleLeft, UISkin.GoldDim, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(-80f, -170f), new Vector2(380f, 26f));
            _ipInput = UISkin.Input(c, PlayerPrefs.GetString("rts_lan_ip", "127.0.0.1"), "192.168.1.20", new Vector2(-80f, -210f), new Vector2(380f, 48f), 40,
                new Vector2(0.5f, 1f));
            UISkin.LabelAt(c, "Port", 16, FontStyle.Bold, TextAnchor.MiddleLeft, UISkin.GoldDim, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(200f, -170f), new Vector2(140f, 26f));
            _portInput = UISkin.Input(c, "7777", "7777", new Vector2(200f, -210f), new Vector2(140f, 48f), 6, new Vector2(0.5f, 1f));

            UISkin.Button(c, "OYUN KUR (Host)", new Vector2(-150f, -300f), new Vector2(270f, 58f), OnLanHost, primary: true, fontSize: 18,
                anchor: new Vector2(0.5f, 1f));
            UISkin.Button(c, "KATIL", new Vector2(150f, -300f), new Vector2(270f, 58f), OnLanJoin, primary: true, fontSize: 18,
                anchor: new Vector2(0.5f, 1f));
            UISkin.LabelAt(c, "Kuran oyuncu IP'sini arkadaşına söyler (Windows: komut satırında 'ipconfig').", 13, FontStyle.Italic,
                TextAnchor.MiddleCenter, UISkin.TextMuted, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -360f), new Vector2(640f, 22f));
            UISkin.Button(c, "GERİ", new Vector2(0f, 40f), new Vector2(220f, 50f), () => ShowScreen(MenuScreen.Main), fontSize: 17,
                anchor: new Vector2(0.5f, 0f));
        }

        // ---------------------------------------------------------------- SETTINGS
        private void BuildSettings(Transform root)
        {
            _settingsRoot = UISkin.Node("SettingsMenu", root);
            Stretch(_settingsRoot);
            Image p = CenterPanel("SettingsPanel", _settingsRoot.transform, "frame_wood", Vector2.zero, new Vector2(680f, 580f));
            Transform c = p.transform;
            Title(c, "AYARLAR", 34, -26f, 500f);

            // Row 1: Music volume
            BuildVolumeRow(c, "Müzik Sesi", -122f,
                () => RTSAudioManager.Instance != null ? RTSAudioManager.Instance.MusicVolume : 0.28f,
                v => { if (RTSAudioManager.Instance != null) RTSAudioManager.Instance.SetMusicVolume(v); RefreshSettingsUI(); },
                out _setMusicVal, out _setMusicFill);

            // Row 2: SFX volume
            BuildVolumeRow(c, "Efekt Sesi", -192f,
                () => RTSAudioManager.Instance != null ? RTSAudioManager.Instance.SfxVolume : 0.50f,
                v => { if (RTSAudioManager.Instance != null) RTSAudioManager.Instance.SetSfxVolume(v); RefreshSettingsUI(); },
                out _setSfxVal, out _setSfxFill);

            // Row 3: Fullscreen
            UISkin.LabelAt(c, "Tam Ekran", 17, FontStyle.Bold, TextAnchor.MiddleLeft, UISkin.TextLight,
                new Vector2(0f, 1f), new Vector2(0f, 0.5f), new Vector2(54f, -268f), new Vector2(240f, 32f));
            _setFullscreenBtn = UISkin.Button(c, "AÇIK", new Vector2(-54f, -268f), new Vector2(210f, 40f), () =>
            {
                Screen.fullScreen = !Screen.fullScreen;
                RefreshSettingsUI();
            }, fontSize: 15, anchor: new Vector2(1f, 1f));
            ((RectTransform)_setFullscreenBtn.transform).pivot = new Vector2(1f, 0.5f);

            // Row 4: Quality
            UISkin.LabelAt(c, "Grafik Kalitesi", 17, FontStyle.Bold, TextAnchor.MiddleLeft, UISkin.TextLight,
                new Vector2(0f, 1f), new Vector2(0f, 0.5f), new Vector2(54f, -330f), new Vector2(240f, 32f));
            _setQualityBtn = UISkin.Button(c, "Yüksek", new Vector2(-54f, -330f), new Vector2(210f, 40f), () =>
            {
                int count = Mathf.Max(1, QualitySettings.names.Length);
                QualitySettings.SetQualityLevel((QualitySettings.GetQualityLevel() + 1) % count, true);
                RefreshSettingsUI();
            }, fontSize: 15, anchor: new Vector2(1f, 1f));
            ((RectTransform)_setQualityBtn.transform).pivot = new Vector2(1f, 0.5f);

            // Row 5: Tactical vectors
            UISkin.LabelAt(c, "Taktik Okları", 17, FontStyle.Bold, TextAnchor.MiddleLeft, UISkin.TextLight,
                new Vector2(0f, 1f), new Vector2(0f, 0.5f), new Vector2(54f, -392f), new Vector2(240f, 32f));
            _setVectorsBtn = UISkin.Button(c, "AÇIK", new Vector2(-54f, -392f), new Vector2(210f, 40f), () =>
            {
                if (TacticalVisualDirector.Instance != null)
                    TacticalVisualDirector.Instance.ShowTacticalVectors = !TacticalVisualDirector.Instance.ShowTacticalVectors;
                RefreshSettingsUI();
            }, fontSize: 15, anchor: new Vector2(1f, 1f));
            ((RectTransform)_setVectorsBtn.transform).pivot = new Vector2(1f, 0.5f);

            // Row 6: Crisis warning overlay
            UISkin.LabelAt(c, "Kriz Uyarı Metni", 17, FontStyle.Bold, TextAnchor.MiddleLeft, UISkin.TextLight,
                new Vector2(0f, 1f), new Vector2(0f, 0.5f), new Vector2(54f, -454f), new Vector2(240f, 32f));
            _setCrisisWarnBtn = UISkin.Button(c, "AÇIK", new Vector2(-54f, -454f), new Vector2(210f, 40f), () =>
            {
                GameplayAlertsUI.HideCrisisWarning = !GameplayAlertsUI.HideCrisisWarning;
                RefreshSettingsUI();
            }, fontSize: 15, anchor: new Vector2(1f, 1f));
            ((RectTransform)_setCrisisWarnBtn.transform).pivot = new Vector2(1f, 0.5f);

            UISkin.Button(c, "GERİ", new Vector2(0f, 44f), new Vector2(220f, 48f), () => ShowScreen(MenuScreen.Main), fontSize: 16,
                anchor: new Vector2(0.5f, 0f));
        }

        private void BuildVolumeRow(Transform parent, string label, float y, System.Func<float> getter, System.Action<float> setter,
                                    out Text valLabel, out RectTransform fillRect)
        {
            UISkin.LabelAt(parent, label, 17, FontStyle.Bold, TextAnchor.MiddleLeft, UISkin.TextLight,
                new Vector2(0f, 1f), new Vector2(0f, 0.5f), new Vector2(54f, y), new Vector2(200f, 32f));

            Button minus = UISkin.Button(parent, "−", new Vector2(-318f, y), new Vector2(40f, 36f),
                () => setter(Mathf.Round((getter() - 0.1f) * 10f) / 10f), fontSize: 18, anchor: new Vector2(1f, 1f));
            ((RectTransform)minus.transform).pivot = new Vector2(1f, 0.5f);

            GameObject track = UISkin.Node("Track_" + label, parent);
            UISkin.Rect(track, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0.5f), new Vector2(-156f, y), new Vector2(150f, 12f));
            Image ti = track.AddComponent<Image>();
            ti.color = new Color(0.06f, 0.08f, 0.11f, 1f);

            GameObject fill = UISkin.Node("Fill", track.transform);
            RectTransform frt = UISkin.Rect(fill, new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(0f, 0.5f), Vector2.zero, new Vector2(75f, 0f));
            Image fi = fill.AddComponent<Image>();
            fi.color = UISkin.Gold;
            fillRect = frt;

            Button plus = UISkin.Button(parent, "+", new Vector2(-106f, y), new Vector2(40f, 36f),
                () => setter(Mathf.Round((getter() + 0.1f) * 10f) / 10f), fontSize: 18, anchor: new Vector2(1f, 1f));
            ((RectTransform)plus.transform).pivot = new Vector2(1f, 0.5f);

            valLabel = UISkin.LabelAt(parent, "50%", 15, FontStyle.Bold, TextAnchor.MiddleRight, UISkin.Gold,
                new Vector2(1f, 1f), new Vector2(1f, 0.5f), new Vector2(-54f, y), new Vector2(48f, 30f));
        }

        private void RefreshSettingsUI()
        {
            float mv = RTSAudioManager.Instance != null ? RTSAudioManager.Instance.MusicVolume : PlayerPrefs.GetFloat("rts_music_vol", 0.28f);
            float sv = RTSAudioManager.Instance != null ? RTSAudioManager.Instance.SfxVolume : PlayerPrefs.GetFloat("rts_sfx_vol", 0.50f);
            if (_setMusicVal != null) _setMusicVal.text = $"{Mathf.RoundToInt(mv * 100f)}%";
            if (_setMusicFill != null) _setMusicFill.sizeDelta = new Vector2(150f * Mathf.Clamp01(mv), 0f);
            if (_setSfxVal != null) _setSfxVal.text = $"{Mathf.RoundToInt(sv * 100f)}%";
            if (_setSfxFill != null) _setSfxFill.sizeDelta = new Vector2(150f * Mathf.Clamp01(sv), 0f);
            if (_setFullscreenBtn != null) UISkin.SetButtonLabel(_setFullscreenBtn, Screen.fullScreen ? "AÇIK" : "KAPALI");
            if (_setQualityBtn != null)
            {
                string[] names = QualitySettings.names;
                int ql = QualitySettings.GetQualityLevel();
                string qName = (names != null && ql >= 0 && ql < names.Length) ? names[ql] : ql.ToString();
                UISkin.SetButtonLabel(_setQualityBtn, qName);
            }
            if (_setVectorsBtn != null)
            {
                bool vec = TacticalVisualDirector.Instance == null || TacticalVisualDirector.Instance.ShowTacticalVectors;
                UISkin.SetButtonLabel(_setVectorsBtn, vec ? "AÇIK" : "KAPALI");
            }
            if (_setCrisisWarnBtn != null)
            {
                UISkin.SetButtonLabel(_setCrisisWarnBtn, GameplayAlertsUI.HideCrisisWarning ? "KAPALI" : "AÇIK");
            }
        }

        // ---------------------------------------------------------------- LOBBY
        private void BuildLobby(Transform root)
        {
            _lobbyRoot = UISkin.Node("Lobby", root);
            Stretch(_lobbyRoot);
            Image p = CenterPanel("LobbyPanel", _lobbyRoot.transform, "frame_wood", Vector2.zero, new Vector2(1500f, 860f));
            Transform c = p.transform;

            _lobbyTitle = UISkin.LabelAt(c, "SAVAŞ LOBİSİ", 34, FontStyle.Normal, TextAnchor.MiddleLeft, UISkin.Gold,
                new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(44f, -28f), new Vector2(800f, 50f));
            UISkin.AsTitle(_lobbyTitle);
            _lobbyCode = UISkin.LabelAt(c, "", 20, FontStyle.Bold, TextAnchor.MiddleRight, UISkin.TextLight,
                new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-200f, -32f), new Vector2(560f, 40f));
            _copyCodeBtn = UISkin.Button(c, "Kopyala", new Vector2(-44f, -52f), new Vector2(140f, 42f), () =>
            {
                RTSMatchManager m = RTSMatchManager.Instance;
                if (m != null) GUIUtility.systemCopyBuffer = m.SessionCodeNet.Value.ToString();
                OnLobbyNotice("Katılma kodu panoya kopyalandı.", false);
            }, fontSize: 15, anchor: new Vector2(1f, 1f));
            ((RectTransform)_copyCodeBtn.transform).pivot = new Vector2(1f, 0.5f);
            GameObject lobRule = UISkin.Node("LobbyDivider", c);
            UISkin.Rect(lobRule, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 0.5f), new Vector2(0f, -92f), new Vector2(1420f, 1f));
            Image lri = lobRule.AddComponent<Image>();
            lri.color = new Color(UISkin.Gold.r, UISkin.Gold.g, UISkin.Gold.b, 0.35f);
            lri.raycastTarget = false;

            // Column headers
            Image table = UISkin.Panel("SlotTable", c, "panel_dark", Color.white);
            UISkin.Rect(table.gameObject, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(40f, -120f), new Vector2(980f, 560f));
            string[] headers = { "OYUNCU", "TAKIM", "RENK, BAŞLANGIÇ", "DURUM" };
            float[] hx = { 96f, 470f, 690f, 880f };
            for (int i = 0; i < headers.Length; i++)
                UISkin.LabelAt(table.transform, headers[i], 14, FontStyle.Bold, TextAnchor.MiddleLeft, UISkin.GoldDim,
                    new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(hx[i], -20f), new Vector2(220f, 24f));

            for (int i = 0; i < 4; i++)
                _rows[i] = BuildSlotRow(table.transform, i);

            // Right: settings / summary
            Image side = UISkin.Panel("SettingsCard", c, "frame_parchment", Color.white);
            UISkin.Rect(side.gameObject, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-40f, -120f), new Vector2(420f, 560f));
            UISkin.AsTitle(UISkin.LabelAt(side.transform, "MAÇ AYARLARI", 22, FontStyle.Bold, TextAnchor.MiddleLeft, UISkin.Gold, new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(26f, -22f), new Vector2(360f, 30f), outline: false));
            UISkin.LabelAt(side.transform, "Harita tohumu", 15, FontStyle.Bold, TextAnchor.MiddleLeft, UISkin.TextLight, new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(26f, -66f), new Vector2(200f, 24f), outline: false);
            _seedInput = UISkin.Input(side.transform, "2026", "2026", new Vector2(-26f, -66f), new Vector2(150f, 40f), 8, new Vector2(1f, 1f));
            ((RectTransform)_seedInput.transform).pivot = new Vector2(1f, 0.5f);
            _seedInput.contentType = InputField.ContentType.IntegerNumber;
            _seedInput.onEndEdit.AddListener(v =>
            {
                if (RTSMatchManager.Instance != null && int.TryParse(v, out int seed))
                    RTSMatchManager.Instance.LobbyHostSetSeedRpc(seed);
            });
            _lobbySummary = UISkin.LabelAt(side.transform, "", 15, FontStyle.Normal, TextAnchor.UpperLeft, UISkin.TextLight, new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(26f, -106f), new Vector2(370f, 430f), outline: false);
            _lobbySummary.lineSpacing = 1.08f;

            // Bottom bar
            _lobbyStartReason = UISkin.LabelAt(c, "", 16, FontStyle.Bold, TextAnchor.MiddleCenter, new Color(1f, 0.72f, 0.5f),
                new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 128f), new Vector2(1200f, 28f));
            _lobbyToast = UISkin.LabelAt(c, "", 16, FontStyle.Bold, TextAnchor.MiddleCenter, Color.white,
                new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 158f), new Vector2(1200f, 28f));

            Button leave = UISkin.Button(c, "LOBİDEN ÇIK", new Vector2(44f, 60f), new Vector2(240f, 56f), () => ReturnToMainMenu(null),
                tint: new Color(0.5f, 0.24f, 0.2f), fontSize: 17, anchor: new Vector2(0f, 0f));
            ((RectTransform)leave.transform).pivot = new Vector2(0f, 0.5f);
            _seatBtn = UISkin.Button(c, "İzleyici Ol", new Vector2(300f, 60f), new Vector2(220f, 56f), OnSeatToggle, fontSize: 16,
                anchor: new Vector2(0f, 0f));
            ((RectTransform)_seatBtn.transform).pivot = new Vector2(0f, 0.5f);
            _readyBtn = UISkin.Button(c, "HAZIR DEĞİLİM", new Vector2(-330f, 60f), new Vector2(260f, 60f), OnReadyToggle, fontSize: 18,
                anchor: new Vector2(1f, 0f));
            ((RectTransform)_readyBtn.transform).pivot = new Vector2(1f, 0.5f);
            _startBtn = UISkin.Button(c, "OYUNU BAŞLAT", new Vector2(-44f, 60f), new Vector2(280f, 64f), () =>
            {
                if (RTSMatchManager.Instance != null) RTSMatchManager.Instance.LobbyHostStartRpc();
            }, primary: true, fontSize: 21, anchor: new Vector2(1f, 0f));
            ((RectTransform)_startBtn.transform).pivot = new Vector2(1f, 0.5f);
        }

        private SlotRow BuildSlotRow(Transform table, int idx)
        {
            SlotRow r = new SlotRow();
            float y = -60f - idx * 122f;
            Image bg = UISkin.Panel($"Row{idx}", table, "btn_stone", new Color(0.30f, 0.34f, 0.42f, 0.9f));
            UISkin.Rect(bg.gameObject, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(18f, y), new Vector2(944f, 108f));
            r.Root = bg.gameObject;
            Transform t = bg.transform;

            r.ColorBar = UISkin.Panel("Color", t, "btn_stone", Color.white);
            UISkin.Rect(r.ColorBar.gameObject, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(8f, 0f), new Vector2(14f, 92f));

            Image frame = UISkin.Icon("FlagFrame", t, "slot_frame", new Vector2(64f, 0f), new Vector2(70f, 70f), new Vector2(0f, 0.5f));
            r.Flag = UISkin.Icon("Flag", frame.transform, "team_flag", Vector2.zero, new Vector2(50f, 50f));

            r.Name = UISkin.LabelAt(t, "", 20, FontStyle.Bold, TextAnchor.MiddleLeft, UISkin.TextLight, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(110f, 18f), new Vector2(330f, 30f));

            int captured = idx;
            r.KindBtn = UISkin.Button(t, "Açık", new Vector2(110f, -22f), new Vector2(110f, 36f), () => OnKindCycle(captured), fontSize: 14,
                anchor: new Vector2(0f, 0.5f));
            ((RectTransform)r.KindBtn.transform).pivot = new Vector2(0f, 0.5f);
            r.ArchBtn = UISkin.Button(t, "< Savaş Lordu >", new Vector2(228f, -22f), new Vector2(210f, 36f), () => OnArchCycle(captured), fontSize: 14,
                anchor: new Vector2(0f, 0.5f));
            ((RectTransform)r.ArchBtn.transform).pivot = new Vector2(0f, 0.5f);
            r.TakeBtn = UISkin.Button(t, "Buraya Otur", new Vector2(228f, -22f), new Vector2(210f, 36f), () =>
            {
                if (RTSMatchManager.Instance != null) RTSMatchManager.Instance.LobbyTakeSlotRpc(captured);
            }, primary: true, fontSize: 14, anchor: new Vector2(0f, 0.5f));
            ((RectTransform)r.TakeBtn.transform).pivot = new Vector2(0f, 0.5f);

            for (int s = 0; s < 4; s++)
            {
                int side = s;
                Button sb = UISkin.Button(t, (s + 1).ToString(), new Vector2(452f + s * 48f, 0f), new Vector2(44f, 50f), () =>
                {
                    if (RTSMatchManager.Instance != null) RTSMatchManager.Instance.LobbySetSideRpc(captured, side);
                }, fontSize: 20, anchor: new Vector2(0f, 0.5f));
                ((RectTransform)sb.transform).pivot = new Vector2(0f, 0.5f);
                r.SideBtns[s] = sb;
            }

            r.Preview = UISkin.LabelAt(t, "", 16, FontStyle.Bold, TextAnchor.MiddleLeft, UISkin.TextLight, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(672f, 0f), new Vector2(200f, 60f));
            r.Status = UISkin.LabelAt(t, "", 16, FontStyle.Bold, TextAnchor.MiddleLeft, UISkin.TextLight, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(862f, 0f), new Vector2(80f, 60f));
            return r;
        }

        // ---------------------------------------------------------------- BUSY + CONFIRM
        private void BuildBusy(Transform root)
        {
            _busyRoot = UISkin.Node("Busy", root);
            Stretch(_busyRoot);
            Image dim = _busyRoot.AddComponent<Image>();
            dim.color = new Color(0f, 0f, 0f, 0.55f);
            Image p = CenterPanel("BusyCard", _busyRoot.transform, "frame_parchment", Vector2.zero, new Vector2(620f, 220f));
            _busyText = UISkin.LabelAt(p.transform, "", 22, FontStyle.Bold, TextAnchor.MiddleCenter, UISkin.TextLight,
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, 30f), new Vector2(560f, 80f), outline: false);
            UISkin.Button(p.transform, "İptal", new Vector2(0f, -60f), new Vector2(180f, 46f), () => ReturnToMainMenu(null), fontSize: 16);
            _busyRoot.SetActive(false);
        }

        private void BuildConfirm(Transform root)
        {
            _confirmRoot = UISkin.Node("ConfirmMenu", root);
            Stretch(_confirmRoot);
            Image dim = _confirmRoot.AddComponent<Image>();
            dim.color = new Color(0f, 0f, 0f, 0.6f);
            Image p = CenterPanel("ConfirmCard", _confirmRoot.transform, "frame_wood", Vector2.zero, new Vector2(640f, 280f));
            _confirmText = UISkin.LabelAt(p.transform, "", 22, FontStyle.Bold, TextAnchor.MiddleCenter, UISkin.TextLight,
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, 46f), new Vector2(560f, 90f));
            UISkin.Button(p.transform, "Ana Menüye Dön", new Vector2(-140f, -64f), new Vector2(250f, 56f), () =>
            {
                _confirmRoot.SetActive(false);
                ReturnToMainMenu(null);
            }, tint: new Color(0.55f, 0.26f, 0.2f), fontSize: 17);
            UISkin.Button(p.transform, "Oyuna Devam", new Vector2(140f, -64f), new Vector2(250f, 56f), () => _confirmRoot.SetActive(false),
                primary: true, fontSize: 17);
            _confirmRoot.SetActive(false);
        }

        public void AskReturnToMenu()
        {
            bool online = RTSMatchManager.Instance != null && RTSMatchManager.Instance.SessionIsOnline.Value;
            bool host = NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer;
            _confirmText.text = host && online
                ? "Ana menüye dönülsün mü?\n<size=16><color=#FFB08A>Kurucu sensin: oyun herkes için kapanır.</color></size>"
                : "Ana menüye dönülsün mü?\n<size=16>Maçtan ayrılırsın.</size>";
            _confirmRoot.SetActive(true);
        }

        // =====================================================================
        // ACTIONS
        // =====================================================================

        private void ShowScreen(MenuScreen s)
        {
            _screen = s;
            if (s == MenuScreen.Online) RefreshBrowser();
            if (s == MenuScreen.Settings) RefreshSettingsUI();
        }

        private void ShowMenuNotice(string msg)
        {
            _menuNotice.text = msg;
            _menuNoticeTimer = 7f;
        }

        private void SetBusy(bool busy, string text = "")
        {
            _busy = busy;
            _busySince = Time.unscaledTime;
            _busyText.text = text;
        }

        private static void ConfigureTransport(string ip, ushort port, bool host)
        {
            UnityTransport utp = NetworkManager.Singleton != null ? NetworkManager.Singleton.GetComponent<UnityTransport>() : null;
            if (utp == null) return;
            if (host) utp.SetConnectionData(ip, port, "0.0.0.0");
            else utp.SetConnectionData(ip, port);
        }

        private InputField _nameInput;
        private Text _nameSavedLbl;

        private void SaveName(string v, bool final)
        {
            string n = string.IsNullOrWhiteSpace(v) ? "" : v.Trim();
            if (n.Length == 0)
            {
                if (final)
                {
                    MatchLaunchConfig.LocalPlayerName = "Oyuncu";
                    if (_nameInput != null) _nameInput.SetTextWithoutNotify("Oyuncu");
                }
                return;
            }
            MatchLaunchConfig.LocalPlayerName = n;
            PlayerPrefs.SetString("rts_player_name", n);
            if (final)
            {
                PlayerPrefs.Save();
                if (_nameSavedLbl != null) _nameSavedLbl.text = "Kaydedildi";
            }
        }

        private void CommitName()
        {
            if (_nameInput != null) SaveName(_nameInput.text, true);
            if (string.IsNullOrWhiteSpace(MatchLaunchConfig.LocalPlayerName))
                MatchLaunchConfig.LocalPlayerName = "Oyuncu";
            NetworkPrefabIds.Apply();
        }

        private void StartLocal(LaunchMode mode)
        {
            CommitName();
            if (NetworkManager.Singleton == null || NetworkManager.Singleton.IsListening) return;
            MatchLaunchConfig.Mode = mode;
            MatchLaunchConfig.IsOnline = false;
            MatchLaunchConfig.JoinCode = "";
            MatchLaunchConfig.SessionDisplayName = mode == LaunchMode.WatchAI ? "Yapay Zeka Gösterisi" : "Tek Oyunculu Maç";
            ConfigureTransport("127.0.0.1", 7777, true);
            if (!NetworkManager.Singleton.StartHost())
                ShowMenuNotice("Oyun başlatılamadı (port 7777 kullanımda olabilir).");
        }

        private async void OnCreateOnline()
        {
            if (_busy) return;
            CommitName();
            string name = string.IsNullOrWhiteSpace(_sessionNameInput.text) ? $"{MatchLaunchConfig.LocalPlayerName} - Ada Savaşı" : _sessionNameInput.text.Trim();
            MatchLaunchConfig.Mode = LaunchMode.OnlineHost;
            MatchLaunchConfig.IsOnline = true;
            MatchLaunchConfig.SessionDisplayName = name;
            MatchLaunchConfig.JoinCode = "";
            SetBusy(true, "Unity sunucusunda oyun kuruluyor...");
            bool ok = await OnlineSessions.CreateAsync(name, _createPrivate, 4);
            SetBusy(false);
            if (!ok)
            {
                _onlineStatus.text = "<color=#FF8A6A>" + OnlineSessions.LastError + "</color>";
                return;
            }
            MatchLaunchConfig.JoinCode = OnlineSessions.CurrentCode;
            // The lobby may already exist (network started inside CreateAsync) → publish the code to everyone
            RTSMatchManager m = RTSMatchManager.Instance;
            if (m != null && m.IsSpawned && m.IsServer)
            {
                m.SessionCodeNet.Value = new Unity.Collections.FixedString32Bytes(OnlineSessions.CurrentCode ?? "");
                m.SessionNameNet.Value = new Unity.Collections.FixedString64Bytes(name);
                m.SessionIsOnline.Value = true;
            }
        }

        private async void OnJoinByCode()
        {
            if (_busy) return;
            await JoinOnline(() => OnlineSessions.JoinByCodeAsync(_codeInput.text));
        }

        private async Task JoinOnline(System.Func<Task<bool>> joinCall)
        {
            CommitName();
            MatchLaunchConfig.Mode = LaunchMode.Client;
            MatchLaunchConfig.IsOnline = true;
            SetBusy(true, "Oyuna katılınıyor...");
            bool ok = await joinCall();
            if (!ok)
            {
                SetBusy(false);
                _onlineStatus.text = "<color=#FF8A6A>" + OnlineSessions.LastError + "</color>";
            }
            else
            {
                SetBusy(true, "Kurucuya bağlanılıyor...");
            }
        }

        private async void RefreshBrowser()
        {
            if (_onlineStatus == null) return;
            if (!OnlineSessions.PackageInstalled)
            {
                _onlineStatus.text = "<color=#FF8A6A>Multiplayer Services paketi yüklenmemiş. Unity açılınca otomatik kurulur (manifest güncellendi).</color>";
                return;
            }
            _onlineStatus.text = "Oyunlar aranıyor...";
            List<SessionListing> sessions = await OnlineSessions.QueryAsync();
            for (int i = 0; i < _browserRows.Count; i++) Destroy(_browserRows[i]);
            _browserRows.Clear();
            if (sessions.Count == 0)
            {
                _onlineStatus.text = string.IsNullOrEmpty(OnlineSessions.LastError) || OnlineSessions.IsSignedIn
                    ? "Şu an açık oyun yok, sen bir tane kur!"
                    : "<color=#FF8A6A>" + OnlineSessions.LastError + "</color>";
                return;
            }
            _onlineStatus.text = $"{sessions.Count} açık oyun bulundu.";
            for (int i = 0; i < sessions.Count && i < 7; i++)
            {
                SessionListing s = sessions[i];
                Image row = UISkin.Panel("Session", _browserList, "panel_dark", Color.white, raycast: true);
                UISkin.Rect(row.gameObject, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, -i * 52f), new Vector2(540f, 48f));
                UISkin.LabelAt(row.transform, s.Name, 16, FontStyle.Bold, TextAnchor.MiddleLeft, UISkin.TextLight, new Vector2(0f, 0.5f),
                    new Vector2(0f, 0.5f), new Vector2(14f, 0f), new Vector2(300f, 40f));
                UISkin.LabelAt(row.transform, $"{s.Players}/{s.MaxPlayers}", 16, FontStyle.Bold, TextAnchor.MiddleCenter, UISkin.GoldDim,
                    new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(320f, 0f), new Vector2(70f, 40f));
                string id = s.Id;
                Button jb = UISkin.Button(row.transform, "Katıl", new Vector2(-8f, 0f), new Vector2(110f, 38f),
                    async () => await JoinOnline(() => OnlineSessions.JoinByIdAsync(id)), primary: true, fontSize: 15, anchor: new Vector2(1f, 0.5f));
                ((RectTransform)jb.transform).pivot = new Vector2(1f, 0.5f);
                _browserRows.Add(row.gameObject);
            }
        }

        private void OnLanHost()
        {
            CommitName();
            if (NetworkManager.Singleton == null || NetworkManager.Singleton.IsListening) return;
            ushort port = ushort.TryParse(_portInput.text, out ushort p) ? p : (ushort)7777;
            MatchLaunchConfig.Mode = LaunchMode.OnlineHost;
            MatchLaunchConfig.IsOnline = false;
            MatchLaunchConfig.JoinCode = "";
            MatchLaunchConfig.SessionDisplayName = $"Yerel Ağ - Port {port}";
            ConfigureTransport(_ipInput.text.Trim(), port, true);
            PlayerPrefs.SetString("rts_lan_ip", _ipInput.text.Trim());
            if (!NetworkManager.Singleton.StartHost())
                ShowMenuNotice("Sunucu başlatılamadı (port kullanımda olabilir).");
        }

        private void OnLanJoin()
        {
            CommitName();
            if (NetworkManager.Singleton == null || NetworkManager.Singleton.IsListening) return;
            ushort port = ushort.TryParse(_portInput.text, out ushort p) ? p : (ushort)7777;
            MatchLaunchConfig.Mode = LaunchMode.Client;
            MatchLaunchConfig.IsOnline = false;
            ConfigureTransport(_ipInput.text.Trim(), port, false);
            PlayerPrefs.SetString("rts_lan_ip", _ipInput.text.Trim());
            SetBusy(true, $"{_ipInput.text.Trim()}:{port} adresine bağlanılıyor...");
            if (!NetworkManager.Singleton.StartClient())
            {
                SetBusy(false);
                ShowMenuNotice("Bağlantı başlatılamadı.");
            }
        }

        private void OnKindCycle(int slot)
        {
            RTSMatchManager m = RTSMatchManager.Instance;
            if (m == null || !m.IsServer || slot >= m.LobbySlots.Count) return;
            NetLobbySlot s = m.LobbySlots[slot];
            int next;
            switch ((LobbySlotKind)s.Kind)
            {
                case LobbySlotKind.Open: next = (int)LobbySlotKind.AI; break;
                case LobbySlotKind.AI: next = (int)LobbySlotKind.Closed; break;
                case LobbySlotKind.Closed: next = (int)LobbySlotKind.Open; break;
                default: next = (int)LobbySlotKind.Open; break; // kick a player to spectators
            }
            m.LobbyHostSetKindRpc(slot, next);
        }

        private void OnArchCycle(int slot)
        {
            RTSMatchManager m = RTSMatchManager.Instance;
            if (m == null || !m.IsServer || slot >= m.LobbySlots.Count) return;
            m.LobbyHostSetArchetypeRpc(slot, (m.LobbySlots[slot].Archetype + 1) % 4);
        }

        private void OnReadyToggle()
        {
            RTSMatchManager m = RTSMatchManager.Instance;
            if (m == null) return;
            int my = m.GetLocalLobbySlot();
            if (my < 0) return;
            m.LobbySetReadyRpc(!m.LobbySlots[my].Ready);
        }

        private void OnSeatToggle()
        {
            RTSMatchManager m = RTSMatchManager.Instance;
            if (m == null) return;
            int my = m.GetLocalLobbySlot();
            if (my >= 0)
            {
                m.LobbySpectateRpc();
                return;
            }
            for (int i = 0; i < m.LobbySlots.Count; i++)
            {
                if (m.LobbySlots[i].Kind == (int)LobbySlotKind.Open)
                {
                    m.LobbyTakeSlotRpc(i);
                    return;
                }
            }
            OnLobbyNotice("Boş slot yok. Kurucudan bir slotu 'Açık' yapmasını iste.", true);
        }

        private static void QuitGame()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        /// <summary>Leaves the session / stops the network and reloads the scene for a clean slate.</summary>
        public async void ReturnToMainMenu(string notice)
        {
            if (_leaving) return;
            _leaving = true;
            s_noticeAfterReload = notice;
            Time.timeScale = 1f;
            if (OnlineSessions.InSession) await OnlineSessions.LeaveAsync();
            if (NetworkManager.Singleton != null)
            {
                if (NetworkManager.Singleton.IsListening) NetworkManager.Singleton.Shutdown();
                // A DontDestroyOnLoad NetworkManager would survive the reload and duplicate the scene's copy
                if (NetworkManager.Singleton.gameObject.scene.name == "DontDestroyOnLoad")
                    Destroy(NetworkManager.Singleton.gameObject);
            }
            await Task.Yield();
            SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
        }

        // =====================================================================
        // UPDATE
        // =====================================================================

        private void Update()
        {
            NetworkManager nm = NetworkManager.Singleton;
            bool listening = nm != null && nm.IsListening;
            RTSMatchManager m = RTSMatchManager.Instance;
            bool inLobby = listening && m != null && m.IsSpawned && !m.MatchStarted.Value;
            bool inMatch = listening && m != null && m.IsSpawned && m.MatchStarted.Value;

            // Lost connection (host left / timed out) → back to menu
            if (_wasListening && !listening && !_leaving)
                ReturnToMainMenu("Bağlantı kesildi.");
            _wasListening = listening;

            bool connecting = listening && !inLobby && !inMatch;
            if (_busy && (inLobby || inMatch)) SetBusy(false);
            bool showBusy = _busy || connecting;
            if (connecting && !_busy) _busyText.text = "Bağlanılıyor...";
            if (_busyRoot.activeSelf != showBusy) _busyRoot.SetActive(showBusy);
            if (showBusy && _busyText != null)
            {
                int dots = (int)(Time.unscaledTime * 2.5f) % 4;
                string baseText = _busyText.text.TrimEnd('.');
                _busyText.text = baseText + new string('.', dots);
                if (connecting && Time.unscaledTime - _busySince > 25f && !_leaving)
                    ReturnToMainMenu("Bağlantı zaman aşımına uğradı.");
            }

            bool showMenu = !listening;
            SetActive(_mainRoot, showMenu && _screen == MenuScreen.Main);
            SetActive(_onlineRoot, showMenu && _screen == MenuScreen.Online);
            SetActive(_lanRoot, showMenu && _screen == MenuScreen.Lan);
            SetActive(_settingsRoot, showMenu && _screen == MenuScreen.Settings);
            SetActive(_lobbyRoot, inLobby);
            SetActive(_backdrop, !inMatch);

            if (showMenu && _servicesStatus != null)
            {
                _servicesStatus.text = OnlineSessions.PackageInstalled
                    ? "<color=#4ADE80>●</color>"
                    : "<color=#FF6B5A>●</color>";
            }
            if (_menuNoticeTimer > 0f)
            {
                _menuNoticeTimer -= Time.unscaledDeltaTime;
                if (_menuNoticeTimer <= 0f) _menuNotice.text = "";
            }

            if (inLobby) UpdateLobby(m);
            UpdateCamera(!inMatch);
        }

        private static void SetActive(GameObject go, bool on)
        {
            if (go != null && go.activeSelf != on) go.SetActive(on);
        }

        private bool _cameraWasMenu = true;

        private void UpdateCamera(bool menuCamera)
        {
            RTSCameraController ctrl = RTSCameraController.Instance;
            if (menuCamera)
            {
                if (ctrl != null && ctrl.enabled) ctrl.enabled = false;
                Camera cam = Camera.main;
                if (cam != null)
                {
                    _orbitAngle += Time.unscaledDeltaTime * 3.5f;
                    float a = _orbitAngle * Mathf.Deg2Rad;
                    Vector3 pos = new Vector3(Mathf.Sin(a) * 250f, 135f, Mathf.Cos(a) * 250f);
                    cam.transform.position = pos;
                    cam.transform.rotation = Quaternion.LookRotation(new Vector3(0f, 10f, 0f) - pos, Vector3.up);
                }
                _cameraWasMenu = true;
            }
            else if (_cameraWasMenu)
            {
                _cameraWasMenu = false;
                if (ctrl != null)
                {
                    ctrl.enabled = true;
                    Camera cam = Camera.main;
                    if (cam != null)
                    {
                        cam.transform.position = new Vector3(0f, 95f, -70f);
                        cam.transform.rotation = Quaternion.Euler(54f, 0f, 0f);
                    }
                    RTSMatchManager m = RTSMatchManager.Instance;
                    int my = m != null ? m.GetLocalPlayerTeamId() : -1;
                    NetworkBuilding th = my >= 0 ? RTSPlayerController.FindTeamTownHall(my) : null;
                    ctrl.FocusWorldPoint(th != null ? th.transform.position : Vector3.zero);
                }
            }
        }

        // =====================================================================
        // LOBBY REFRESH
        // =====================================================================

        private void UpdateLobby(RTSMatchManager m)
        {
            if (_lobbyToastTimer > 0f)
            {
                _lobbyToastTimer -= Time.unscaledDeltaTime;
                if (_lobbyToastTimer <= 0f) _lobbyToast.text = "";
            }

            _lobbyRefresh -= Time.unscaledDeltaTime;
            if (_lobbyRefresh > 0f) return;
            _lobbyRefresh = 0.15f;

            bool isHost = m.IsServer;
            int mySlot = m.GetLocalLobbySlot();
            string code = m.SessionCodeNet.Value.ToString();
            bool online = m.SessionIsOnline.Value;

            _lobbyTitle.text = $"SAVAŞ LOBİSİ  <size=20><color=#C9B48A>- {m.SessionNameNet.Value}</color></size>";
            _lobbyCode.text = online && code.Length > 0
                ? $"KATILMA KODU:  <color=#FFE08A><size=28>{code}</size></color>"
                : (online ? "Kod alınıyor..." : "<color=#C9B48A>Yerel oyun</color>");
            SetActive(_copyCodeBtn.gameObject, online && code.Length > 0);

            // Gather + preview final layout
            int count = Mathf.Min(4, m.LobbySlots.Count);
            bool[] occ = new bool[4];
            int[] sides = new int[4];
            for (int i = 0; i < count; i++)
            {
                occ[i] = m.LobbySlots[i].IsOccupied;
                sides[i] = m.LobbySlots[i].Side;
            }
            int[] finalSlot = LobbyLayout.ComputeStartSlots(occ, sides);

            for (int i = 0; i < 4; i++)
            {
                SlotRow row = _rows[i];
                if (i >= count) { SetActive(row.Root, false); continue; }
                SetActive(row.Root, true);
                NetLobbySlot s = m.LobbySlots[i];
                LobbySlotKind kind = (LobbySlotKind)s.Kind;
                bool mine = i == mySlot;
                int fs = finalSlot[i];
                Color col = fs >= 0 ? RTSTeamColors.GetColor(fs) : new Color(0.4f, 0.38f, 0.34f);

                row.ColorBar.color = col;
                row.Flag.color = s.IsOccupied ? col : new Color(1f, 1f, 1f, 0.15f);

                switch (kind)
                {
                    case LobbySlotKind.Human:
                        bool hostSeat = s.ClientId == NetworkManager.ServerClientId;
                        row.Name.text = $"{s.Name}" + (mine ? "  <color=#9BE38A>(Sen)</color>" : "") + (hostSeat ? "  <color=#FFD36A>(Kurucu)</color>" : "");
                        break;
                    case LobbySlotKind.AI:
                        row.Name.text = $"<color=#C9D8FF>Bot</color> - {ArchetypeNames[Mathf.Clamp(s.Archetype, 0, 3)]}";
                        break;
                    case LobbySlotKind.Open:
                        row.Name.text = "<color=#B0A890>Açık slot</color>";
                        break;
                    default:
                        row.Name.text = "<color=#706858>Kapalı</color>";
                        break;
                }

                // Host controls: kind cycle on every seat except his own
                bool showKind = isHost && !(kind == LobbySlotKind.Human && s.ClientId == NetworkManager.ServerClientId);
                SetActive(row.KindBtn.gameObject, showKind);
                if (showKind)
                {
                    UISkin.SetButtonLabel(row.KindBtn, kind == LobbySlotKind.AI ? "Bot ▸" : kind == LobbySlotKind.Open ? "Açık ▸"
                        : kind == LobbySlotKind.Closed ? "Kapalı ▸" : "At ✕");
                }
                bool showArch = isHost && kind == LobbySlotKind.AI;
                SetActive(row.ArchBtn.gameObject, showArch);
                if (showArch) UISkin.SetButtonLabel(row.ArchBtn, $"< {ArchetypeNames[Mathf.Clamp(s.Archetype, 0, 3)]} >");
                bool showTake = kind == LobbySlotKind.Open && !showArch;
                SetActive(row.TakeBtn.gameObject, showTake);
                if (showTake)
                {
                    RectTransform trt = (RectTransform)row.TakeBtn.transform;
                    trt.anchoredPosition = new Vector2(showKind ? 228f : 110f, -22f);
                }

                bool canEditSide = s.IsOccupied && (mine || (isHost && kind == LobbySlotKind.AI));
                for (int sd = 0; sd < 4; sd++)
                {
                    Button b = row.SideBtns[sd];
                    SetActive(b.gameObject, s.IsOccupied);
                    b.interactable = canEditSide;
                    Image bi = b.GetComponent<Image>();
                    bool on = s.Side == sd;
                    bi.color = on ? new Color(0.98f, 0.82f, 0.4f) : new Color(0.4f, 0.32f, 0.24f);
                    Text bt = b.GetComponentInChildren<Text>();
                    if (bt != null) bt.color = on ? new Color(0.25f, 0.13f, 0.03f) : UISkin.TextLight;
                }

                row.Preview.text = s.IsOccupied && fs >= 0
                    ? $"<color=#{UISkin.Hex(Color.Lerp(col, Color.white, 0.25f))}>{TeamRelations.ColorName(fs)}</color>\n<size=13>{TeamRelations.CornerName(fs)}</size>"
                    : "";
                row.Status.text = kind == LobbySlotKind.Human
                    ? (s.ClientId == NetworkManager.ServerClientId ? "<color=#FFD36A>Kurucu</color>"
                       : s.Ready ? "<color=#9BE38A>HAZIR</color>" : "<color=#FFB08A>Bekliyor</color>")
                    : kind == LobbySlotKind.AI ? "<color=#C9D8FF>Hazır</color>" : "";
            }

            // Bottom buttons
            bool seated = mySlot >= 0;
            UISkin.SetButtonLabel(_seatBtn, seated ? "İzleyici Ol" : "Oyuna Otur");
            bool showReady = !isHost && seated;
            SetActive(_readyBtn.gameObject, showReady);
            if (showReady)
            {
                bool ready = m.LobbySlots[mySlot].Ready;
                UISkin.SetButtonLabel(_readyBtn, ready ? "HAZIRIM" : "HAZIR DEĞİLİM");
                _readyBtn.GetComponent<Image>().color = ready ? new Color(0.45f, 0.72f, 0.4f) : new Color(0.62f, 0.38f, 0.26f);
            }
            SetActive(_startBtn.gameObject, isHost);
            bool valid = m.ValidateLobby(out string reason);
            _startBtn.interactable = valid;
            _lobbyStartReason.text = isHost
                ? (valid ? "" : reason)
                : "<color=#C9B48A>Kurucunun oyunu başlatması bekleniyor...</color>";
            _seedInput.interactable = isHost;
            if (!_seedInput.isFocused) _seedInput.text = m.LobbySeed.Value.ToString();

            _lobbySummary.text = BuildSummary(m, occ, sides, finalSlot);
        }

        private string BuildSummary(RTSMatchManager m, bool[] occ, int[] sides, int[] finalSlot)
        {
            // Group by alliance: "Takım 1: Arda (Mavi), Bot, Dağlı (Kırmızı)"
            var sb = new System.Text.StringBuilder();
            int sideMask = 0;
            for (int i = 0; i < 4; i++) if (occ[i]) sideMask |= 1 << sides[i];
            int sideCount = 0;
            for (int b = 0; b < 4; b++) if ((sideMask & (1 << b)) != 0) sideCount++;

            string mode;
            int occCount = 0;
            for (int i = 0; i < 4; i++) if (occ[i]) occCount++;
            if (sideCount == 2)
            {
                int a = 0, bcount = 0, first = -1;
                for (int i = 0; i < 4; i++)
                {
                    if (!occ[i]) continue;
                    if (first < 0) first = sides[i];
                    if (sides[i] == first) a++; else bcount++;
                }
                mode = $"{a} vs {bcount}";
            }
            else if (sideCount == occCount && occCount > 2) mode = "Herkes Kendine (FFA)";
            else if (sideCount <= 1) mode = "<color=#B03020>Tek takım, oynanamaz</color>";
            else mode = $"{sideCount} takım";

            sb.Append($"<b>Mod:</b> {mode}\n");
            sb.Append("<b>Harita:</b> 4 köşeli iklim adası\n\n");
            for (int side = 0; side < 4; side++)
            {
                if ((sideMask & (1 << side)) == 0) continue;
                sb.Append($"<b>{TeamRelations.SideName(side)}</b>\n");
                for (int i = 0; i < 4; i++)
                {
                    if (!occ[i] || sides[i] != side) continue;
                    NetLobbySlot s = m.LobbySlots[i];
                    string who = s.Kind == (int)LobbySlotKind.Human ? s.Name.ToString() : $"Bot ({ArchetypeNames[Mathf.Clamp(s.Archetype, 0, 3)]})";
                    int fs = finalSlot[i];
                    sb.Append($"   - {who}  <size=13>({TeamRelations.ColorName(fs)}, {TeamRelations.CornerName(fs)})</size>\n");
                }
            }
            sb.Append("\n<size=13><i>Takım arkadaşları haritada yan yana başlar; 1v1'de karşılıklı köşeler. ");
            sb.Append("Müttefikler birbirine saldırmaz, bölgelerini çalmaz ve birlikte kazanır.</i></size>");
            if (m.GetLocalLobbySlot() < 0)
                sb.Append("\n\n<color=#8A4A10><b>Şu an izleyicisin.</b> 'Oyuna Otur' ile boş bir slota geç.</color>");
            return sb.ToString();
        }
    }
}
