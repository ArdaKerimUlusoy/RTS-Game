using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using RTS.Simulation;

namespace RTS.Gameplay
{
    /// <summary>Server -> client narration events (sent through RTSMatchManager.AnnounceRpc).</summary>
    public enum MatchEventKind
    {
        UnitQueued = 0,       // arg = UnitType, pos = producer
        UnitTrained = 1,      // arg = UnitType, pos = new unit
        BuildingBuilt = 2,    // arg = BuildingType
        OutpostBuilt = 3,     // arg = ResourceType, pos = node
        NodeCaptured = 4,     // arg = ResourceType | ((prevOwner + 1) << 4)
        UpgradeUnlocked = 5,  // arg = LineUpgradeFlags
        CampRelocating = 6,   // pos = destination
        OutpostsSalvaged = 7, // arg = count
        TeamEliminated = 8,
        SubEventHarvest = 9,  // arg = SubEventType
        ArmyObjective = 10    // arg = AIActionIntent, pos = where the army is heading
    }

    /// <summary>
    /// "What is going on?" layer for spectators / the class presentation (client-side, visuals only):
    /// - OYUNUN AMACI card (bottom-left, [H] toggles) explaining goal + economy loop + unit triangle
    /// - Big season banner on every climate change explaining what the crisis changes
    /// - EKONOMI & URETIM feed (training, construction, captures, outposts, upgrades, migrations)
    /// - World popups: "+ OKCU", "CADIR KURULDU", "BOLGE ELE GECIRILDI" with rings / dust
    /// - Training progress bar above every Town Hall / War Camp, capture progress above contested nodes
    /// - Income popups ("+6 Odun") and glowing resource dots flowing from outposts to the team's camp
    /// </summary>
    public class MatchNarrator : MonoBehaviour
    {
        public static MatchNarrator Instance { get; private set; }

        public bool ShowIncomeFlows = true;
        public float IncomeTickSeconds = 3f;

        private Font _font;
        private GameObject _canvasGo;

        // Economy feed
        private Text _feedHeader;
        private Text _feedBody;
        private class Entry { public string Key; public string Text; public int Count; public float Time; }
        private readonly List<Entry> _entries = new List<Entry>();
        private const int MaxEntries = 8;
        private const float EntryLifetime = 18f;
        private bool _feedDirty = true;


        // Season banner
        private int _lastPhase = -1;

        // World status labels
        private class StatusLabel { public Transform Tf; public TextMesh Tm; public bool Used; }
        private readonly Dictionary<Object, StatusLabel> _labels = new Dictionary<Object, StatusLabel>();
        private readonly List<StatusLabel> _labelPool = new List<StatusLabel>();
        private readonly Dictionary<NetworkResourceNode, float> _lastCaptureValue = new Dictionary<NetworkResourceNode, float>();
        private readonly Dictionary<NetworkResourceNode, float> _lastCaptureChange = new Dictionary<NetworkResourceNode, float>();
        private readonly List<Object> _staleKeys = new List<Object>();

        // Per-team "where is this army going and why" ground markers
        private readonly TextMesh[] _objLabels = new TextMesh[4];
        private readonly Vector3[] _objPos = new Vector3[4];
        private readonly float[] _objTime = { -99f, -99f, -99f, -99f };
        private const float ObjectiveMarkerSeconds = 14f;

        private float _incomeTimer = 1.5f;
        private Camera _cam;

        // =====================================================================
        // SETUP
        // =====================================================================

        private void Awake()
        {
            Instance = this;
            _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            BuildUI();
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        private void BuildUI()
        {
            _canvasGo = new GameObject("RTS_NarratorCanvas");
            _canvasGo.transform.SetParent(transform, false);
            Canvas canvas = _canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 18;
            CanvasScaler scaler = _canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            // The old left-side economy feed, objective card and centre season banner were removed for the
            // AoE IV-style HUD: season / elimination announcements now drop down from the top bar
            // (NorthgardHUD.ShowEvent) and "how to play" lives in the ESC menu.
            _canvasGo.SetActive(false);
        }

        private GameObject Panel(string panelName, Transform parent, Color col, Vector2 aMin, Vector2 aMax, Vector2 pivot, Vector2 pos, Vector2 size)
        {
            GameObject go = new GameObject(panelName);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = aMin;
            rt.anchorMax = aMax;
            rt.pivot = pivot;
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            Image img = go.AddComponent<Image>();
            img.color = col;
            img.raycastTarget = false;
            // AoE skin for the big cards (stripes stay flat colour)
            string sprite = panelName == "SeasonBanner" ? "btn_stone"
                          : (panelName == "EconomyFeed" || panelName == "ObjectiveCard") ? "panel_dark" : null;
            Sprite sp = sprite != null ? UISkin.Get(sprite) : null;
            if (sp != null)
            {
                img.sprite = sp;
                img.type = Image.Type.Sliced;
                if (sprite == "panel_dark") img.color = new Color(1f, 1f, 1f, 0.95f);
            }
            return go;
        }

        private Text Label(Transform parent, string content, int size, FontStyle style, TextAnchor anchor, Vector2 pos, Vector2 dims)
        {
            GameObject go = new GameObject("Text");
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = pos;
            rt.sizeDelta = dims;
            Text t = go.AddComponent<Text>();
            t.font = _font;
            t.text = content;
            t.fontSize = size;
            t.fontStyle = style;
            t.alignment = anchor;
            t.supportRichText = true;
            t.raycastTarget = false;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Truncate;
            t.color = new Color(0.9f, 0.92f, 0.95f);
            return t;
        }

        // =====================================================================
        // NAMES & COLOURS
        // =====================================================================

        public static string ResName(ResourceType r)
        {
            return r == ResourceType.Food ? "Erzak" : r == ResourceType.Timber ? "Odun" : "Altın";
        }

        public static Color ResColor(ResourceType r)
        {
            return r == ResourceType.Food ? new Color(1f, 0.86f, 0.42f)
                 : r == ResourceType.Timber ? new Color(0.55f, 0.9f, 0.42f)
                 : new Color(1f, 0.7f, 0.18f);
        }

        private static string Hex(Color c) => ColorUtility.ToHtmlStringRGB(c);

        private static string TeamTag(int team)
        {
            if (team < 0 || team > 3) return "<color=#B0B4BA>?</color>";
            Color c = Color.Lerp(RTSTeamColors.GetColor(team), Color.white, 0.18f);
            return $"<color=#{Hex(c)}><b>T{team + 1}</b></color>";
        }

        private static string UpgradeName(int flag)
        {
            switch ((LineUpgradeFlags)flag)
            {
                case LineUpgradeFlags.ShieldwallBrace: return "Kalkan Duvarı Desteği (Kalkanlı +dayanıklılık)";
                case LineUpgradeFlags.HighGroundVolley: return "Tepe Yaylımı (Okçu +hasar)";
                case LineUpgradeFlags.TorchRaid: return "Meşale Baskını (Akıncı +bina hasarı)";
                default: return "Geliştirme";
            }
        }

        private static string SubEventName(int s)
        {
            switch ((SubEventType)s)
            {
                case SubEventType.MuffaloMigration: return "Muffalo sürüsünü";
                case SubEventType.FrozenCaravan: return "Donmuş Kervanı";
                case SubEventType.HighTideDriftwood: return "Sürüklenen Kütükleri";
                default: return "olayı";
            }
        }

        // =====================================================================
        // EVENTS FROM SERVER
        // =====================================================================

        public void OnMatchEvent(MatchEventKind kind, int team, int arg, Vector3 pos)
        {
            BattleVFX vfx = BattleVFX.Instance;
            Color teamCol = RTSTeamColors.GetColor(team);
            Color teamLight = Color.Lerp(teamCol, Color.white, 0.3f);

            switch (kind)
            {
                case MatchEventKind.UnitQueued:
                    if (vfx != null)
                        vfx.SpawnFloatingText(pos + Vector3.up * 7f, "Eğitim: " + BattleFeedUI.UnitName(arg, false), teamLight, 0.9f, 1.4f, false);
                    break;

                case MatchEventKind.UnitTrained:
                {
                    string uName = BattleFeedUI.UnitName(arg, false);
                    if (vfx != null)
                    {
                        vfx.SpawnFloatingText(pos + Vector3.up * 3.6f, "+ " + uName.ToUpper(), teamLight, 1.3f, 1.6f, true);
                        vfx.SpawnRing(pos, 4f, 0.6f, new Color(teamCol.r, teamCol.g, teamCol.b, 0.9f));
                        vfx.SpawnSparkle(pos + Vector3.up, teamLight, 6);
                    }
                    Push($"tr_{team}_{arg}", $"{TeamTag(team)} <color=#9BE38A>+</color> {uName} yetiştirdi");
                    break;
                }

                case MatchEventKind.BuildingBuilt:
                {
                    string bName = BattleFeedUI.BuildingName(arg);
                    string why = arg == (int)BuildingType.NomadYurt ? " <color=#7A8590>(+5 nüfus)</color>"
                               : arg == (int)BuildingType.WarCamp ? " <color=#7A8590>(+üretim, geliştirme)</color>"
                               : arg == (int)BuildingType.Hearth ? " <color=#7A8590>(kış ısısı, şifa)</color>"
                               : arg == (int)BuildingType.Watchtower ? " <color=#7A8590>(savunma okları)</color>"
                               : "";
                    if (vfx != null)
                    {
                        vfx.SpawnFloatingText(pos + Vector3.up * 7.5f, bName.ToUpper() + " KURULDU", teamLight, 1.6f, 2.4f, true);
                        vfx.SpawnRing(pos, 10f, 0.8f, new Color(1f, 0.9f, 0.6f, 0.9f));
                        vfx.SpawnDustBurst(pos, 3f, 10);
                    }
                    Push($"bb_{team}_{arg}", $"{TeamTag(team)} <color=#FFC850>■</color> {bName} kurdu{why}");
                    break;
                }

                case MatchEventKind.OutpostBuilt:
                {
                    ResourceType r = (ResourceType)arg;
                    if (vfx != null)
                    {
                        vfx.SpawnFloatingText(pos + Vector3.up * 6f, "KAYNAK KAMPI: " + ResName(r).ToUpper(), ResColor(r), 1.4f, 2.2f, true);
                        vfx.SpawnRing(pos, 9f, 0.7f, ResColor(r));
                        vfx.SpawnDustBurst(pos, 2.5f, 7);
                    }
                    Push($"ob_{team}_{arg}", $"{TeamTag(team)} <color=#{Hex(ResColor(r))}>■ Kaynak Kampı</color> kurdu → {ResName(r)} geliri");
                    break;
                }

                case MatchEventKind.NodeCaptured:
                {
                    ResourceType r = (ResourceType)(arg & 0xF);
                    int prevOwner = (arg >> 4) - 1;
                    if (vfx != null)
                    {
                        vfx.SpawnFloatingText(pos + Vector3.up * 5.5f, prevOwner >= 0 ? "BÖLGE ALINDI!" : "BÖLGE ELE GEÇİRİLDİ", teamLight, 1.3f, 2f, true);
                        vfx.SpawnRing(pos, 14f, 0.9f, new Color(teamCol.r, teamCol.g, teamCol.b, 0.95f));
                    }
                    string line = prevOwner >= 0
                        ? $"{TeamTag(team)} <color=#FF8A5C>▲</color> {TeamTag(prevOwner)}'in {ResName(r)} bölgesini aldı!"
                        : $"{TeamTag(team)} <color=#8FD3FF>▲</color> {ResName(r)} bölgesini ele geçirdi";
                    Push($"nc_{team}_{arg}", line);
                    break;
                }

                case MatchEventKind.UpgradeUnlocked:
                    if (vfx != null && pos != Vector3.zero)
                    {
                        vfx.SpawnFloatingText(pos + Vector3.up * 9f, "GELİŞTİRME!", new Color(0.75f, 0.6f, 1f), 1.6f, 2.4f, true);
                        vfx.SpawnSparkle(pos + Vector3.up * 3f, new Color(0.75f, 0.6f, 1f), 16);
                    }
                    Push($"up_{team}_{arg}", $"{TeamTag(team)} <color=#C3A6FF>• {UpgradeName(arg)}</color>");
                    break;

                case MatchEventKind.CampRelocating:
                    if (vfx != null)
                    {
                        vfx.SpawnRing(pos, 12f, 1.2f, new Color(1f, 0.9f, 0.45f, 0.9f));
                        vfx.SpawnFloatingText(pos + Vector3.up * 5f, "YENİ KAMP YERİ", new Color(1f, 0.9f, 0.45f), 1.2f, 2.2f, true);
                    }
                    Push($"rl_{team}", $"{TeamTag(team)} <color=#FFE27A>►</color> Ana Kamp kervanla göç ediyor");
                    break;

                case MatchEventKind.OutpostsSalvaged:
                    Push($"sv_{team}", $"{TeamTag(team)} sel öncesi {arg} kaynak kampını söktü <color=#7A8590>(%50 iade)</color>");
                    break;

                case MatchEventKind.TeamEliminated:
                    Push($"el_{team}", $"{TeamTag(team)} <color=#FF5A3C><b>ELENDİ — Ana Kampı yıkıldı</b></color>");
                    ShowBanner($"<color=#{Hex(Color.Lerp(teamCol, Color.white, 0.2f))}>T{team + 1}</color> ELENDİ!",
                               "Ana Kampı yıkıldı; kalan birimleri ve binaları dağıldı. Son ayakta kalan takım adayı kazanır.",
                               new Color(0.35f, 0.08f, 0.06f, 0.95f));
                    break;

                case MatchEventKind.ArmyObjective:
                    OnArmyObjective(team, (AIActionIntent)arg, pos);
                    break;

                case MatchEventKind.SubEventHarvest:
                    Push($"se_{team}_{arg}", $"{TeamTag(team)} <color=#FFD36A>•</color> {SubEventName(arg)} topluyor (bonus kaynak)");
                    break;
            }
        }

        public static string ObjectiveTr(AIActionIntent intent, out bool show)
        {
            show = true;
            switch (intent)
            {
                case AIActionIntent.ExpandingNodes: return "yeni kaynak bölgesi almaya";
                case AIActionIntent.ContestingOasis: return "2x VAHA'yı almaya";
                case AIActionIntent.ContestingWinterCoal: return "2x KÖMÜR bölgesini almaya";
                case AIActionIntent.HoldingBridgeChoke: return "köprüyü tutmaya";
                case AIActionIntent.FertileValleyRush: return "2x verimli vadiye";
                case AIActionIntent.ChasingSubEvent: return "bonus sürüyü/kervanı toplamaya";
                case AIActionIntent.EvacuatingFlood: return "selden kaçıp yükseğe";
                case AIActionIntent.RaidingEnemyCamp: return "göç eden düşman kervanına BASKINA";
                case AIActionIntent.PressuringLeader: return "lidere SALDIRMAYA";
                case AIActionIntent.DefendingHome: return "Ana Kampı SAVUNMAYA";
                case AIActionIntent.RegroupingLine: show = false; return "toplanmaya";
                default: show = false; return "";
            }
        }

        private void OnArmyObjective(int team, AIActionIntent intent, Vector3 pos)
        {
            if (team < 0 || team > 3) return;
            string why = ObjectiveTr(intent, out bool show);
            if (!show) { _objTime[team] = -99f; return; }

            Push($"obj_{team}", $"{TeamTag(team)} ordusu <color=#FFE27A>→</color> {why} gidiyor");
            _objPos[team] = pos;
            _objTime[team] = Time.time;

            if (_objLabels[team] == null)
            {
                GameObject go = new GameObject($"ArmyObjectiveMarker_T{team + 1}");
                go.transform.SetParent(transform, false);
                TextMesh tm = go.AddComponent<TextMesh>();
                tm.font = _font;
                tm.fontSize = 64;
                tm.anchor = TextAnchor.LowerCenter;
                tm.alignment = TextAlignment.Center;
                tm.fontStyle = FontStyle.Bold;
                tm.richText = true;
                MeshRenderer mr = go.GetComponent<MeshRenderer>();
                if (_font != null) mr.sharedMaterial = _font.material;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                WorldBillboardLabel wb = go.AddComponent<WorldBillboardLabel>();
                wb.LabelMesh = tm;
                wb.Priority = 9;
                wb.MaxVisibleDistance = 100000f;
                _objLabels[team] = tm;
            }
            _objLabels[team].text = $"▼ T{team + 1} HEDEFİ\n<size=44>{why}</size>";

            Color tc = RTSTeamColors.GetColor(team);
            if (BattleVFX.Instance != null)
                BattleVFX.Instance.SpawnRing(pos, 12f, 1.2f, new Color(tc.r, tc.g, tc.b, 0.9f));
        }

        private void UpdateObjectiveMarkers()
        {
            for (int t = 0; t < 4; t++)
            {
                TextMesh tm = _objLabels[t];
                if (tm == null) continue;
                float age = Time.time - _objTime[t];
                bool vis = age < ObjectiveMarkerSeconds;
                if (tm.gameObject.activeSelf != vis) tm.gameObject.SetActive(vis);
                if (!vis) continue;

                Vector3 p = _objPos[t];
                float k = _cam != null ? Mathf.Clamp(Vector3.Distance(_cam.transform.position, p) / 60f, 1f, 3.2f) : 1f;
                float bob = Mathf.Sin(Time.unscaledTime * 3f + t) * 0.4f;
                tm.transform.position = p + Vector3.up * (5f + 2f * k + bob);
                tm.transform.localScale = Vector3.one * (0.12f * k);
                if (_cam != null) tm.transform.rotation = _cam.transform.rotation;
                Color c = Color.Lerp(RTSTeamColors.GetColor(t), Color.white, 0.3f);
                c.a = age > ObjectiveMarkerSeconds - 2f ? (ObjectiveMarkerSeconds - age) / 2f : 1f;
                tm.color = c;
            }
        }

        private void Push(string key, string line)
        {
            float now = Time.unscaledTime;
            if (key.StartsWith("obj_"))
            {
                // An army has only one current destination: replace the old line instead of stacking
                for (int i = _entries.Count - 1; i >= 0; i--)
                    if (_entries[i].Key == key) _entries.RemoveAt(i);
                _entries.Insert(0, new Entry { Key = key, Text = line, Count = 1, Time = now });
                if (_entries.Count > MaxEntries) _entries.RemoveAt(_entries.Count - 1);
                _feedDirty = true;
                return;
            }
            for (int i = 0; i < _entries.Count && i < 3; i++)
            {
                if (_entries[i].Key == key && now - _entries[i].Time < 8f)
                {
                    Entry e = _entries[i];
                    e.Count++;
                    e.Time = now;
                    _entries.RemoveAt(i);
                    _entries.Insert(0, e);
                    _feedDirty = true;
                    return;
                }
            }
            _entries.Insert(0, new Entry { Key = key, Text = line, Count = 1, Time = now });
            if (_entries.Count > MaxEntries) _entries.RemoveAt(_entries.Count - 1);
            _feedDirty = true;
        }

        // =====================================================================
        // SEASON BANNER
        // =====================================================================

        private static void PhaseText(ClimatePhase p, out string title, out string body, out Color bg)
        {
            switch (p)
            {
                case ClimatePhase.ScoutSetup:
                    title = "KEŞİF VE KURULUM";
                    body = "Savaş yok. Keşifçiler adayı tarıyor, her takım Ana Kampını en iyi yere taşıyor.\nKıyı = erken zenginlik ama sel riski  ·  Yüksek plato = güvenli ama kışın izole.";
                    bg = new Color(0.1f, 0.24f, 0.34f, 0.95f);
                    break;
                case ClimatePhase.Drought:
                    title = "KRİZ 1: KURAKLIK";
                    body = "Nehir yatağı kurudu → haritayı kesen hızlı bir kestirme açıldı.\nÜslerdeki tarlalar %25'e düştü, ortadaki <b>VAHALAR 2x Erzak</b> veriyor. Tepedeki Okçular kuru nehre pusu kurar.";
                    bg = new Color(0.42f, 0.24f, 0.08f, 0.95f);
                    break;
                case ClimatePhase.WinterFreeze:
                    title = "KRİZ 2: KIŞ VE DON";
                    body = "Dağ geçitleri çığla kapandı, göller dondu → üslerin arkasına yeni baskın yolları.\nÜretim yarıya düştü (Ocak yakını hariç). <b>KÖMÜR noktaları 2x</b> — savaş donmuş gölde.";
                    bg = new Color(0.1f, 0.26f, 0.42f, 0.95f);
                    break;
                case ClimatePhase.Flood:
                    title = "KRİZ 3: SEL";
                    body = "Deniz yükseliyor! Kıyı ve vadiler sular altında: sudaki birimler <b>boğulur</b>, binalar batar.\nSadece yüksek platolar üretir. Ordular dar taş köprülere sıkışır.";
                    bg = new Color(0.06f, 0.16f, 0.38f, 0.95f);
                    break;
                case ClimatePhase.FloodRetreat2x:
                    title = "SEL ÇEKİLDİ — VADİLER 2x";
                    body = "Su çekildi: kıyı vadileri kısa süreliğine <b>İKİ KAT</b> verimli.\nVadiye ilk inen takım çok kazanır ama pusuya açık kalır.";
                    bg = new Color(0.1f, 0.34f, 0.16f, 0.95f);
                    break;
                default:
                    title = "ILIMAN DÖNEM";
                    body = "Normal üretim. Takımlar bölge ele geçirir, kaynak kampı kurar, ordu büyütür\nve üstteki sayacın gösterdiği bir sonraki krize hazırlanır.";
                    bg = new Color(0.12f, 0.28f, 0.16f, 0.95f);
                    break;
            }
        }

        private void ShowBanner(string title, string body, Color bg)
        {
            if (NorthgardHUD.Instance != null) NorthgardHUD.Instance.ShowEvent(title, body, bg);
        }

        private void UpdateBanner(RTSMatchManager mgr)
        {
            int phase = (int)mgr.CurrentPhase;
            if (phase != _lastPhase)
            {
                _lastPhase = phase;
                PhaseText((ClimatePhase)phase, out string t, out string b, out Color bg);
                ShowBanner(t, b, bg);
                Push($"ph_{phase}", $"<color=#FFC850>◆ Mevsim değişti:</color> {t}");
            }

        }

        // =====================================================================
        // UPDATE
        // =====================================================================

        private void Update()
        {
            RTSMatchManager mgr = RTSMatchManager.Instance;
            bool inMatch = mgr != null && mgr.IsSpawned && mgr.MatchStarted.Value;
            if (_canvasGo.activeSelf != inMatch)
            {
                _canvasGo.SetActive(inMatch);
                if (!inMatch)
                {
                    _entries.Clear();
                    _lastPhase = -1;
                    HideAllLabels();
                }
            }
            if (!inMatch) return;

            _cam = Camera.main;

            UpdateBanner(mgr);
            UpdateFeed();
            UpdateWorldLabels();
            UpdateObjectiveMarkers();

            _incomeTimer -= Time.deltaTime;
            if (_incomeTimer <= 0f)
            {
                _incomeTimer = IncomeTickSeconds;
                if (ShowIncomeFlows) TickIncomeVisuals(mgr);
            }
        }

        private void UpdateFeed()
        {
            float now = Time.unscaledTime;
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                if (now - _entries[i].Time > EntryLifetime)
                {
                    _entries.RemoveAt(i);
                    _feedDirty = true;
                }
            }
            if (!_feedDirty || _feedBody == null) return;
            _feedDirty = false;

            _feedHeader.text = "<color=#8BE39A>EKONOMİ & ÜRETİM</color>   <color=#7A8590>kim ne yapıyor?</color>";
            StringBuilder sb = new StringBuilder();
            if (_entries.Count == 0)
                sb.Append("<color=#7A8590><i>Takımlar keşif yapıyor...</i></color>");
            for (int i = 0; i < _entries.Count; i++)
            {
                sb.Append(_entries[i].Text);
                if (_entries[i].Count > 1) sb.Append($"  <b><color=#FFD36A>x{_entries[i].Count}</color></b>");
                sb.Append('\n');
            }
            _feedBody.text = sb.ToString();
        }

        // ---- Income visuals -----------------------------------------------------

        private void TickIncomeVisuals(RTSMatchManager mgr)
        {
            BattleVFX vfx = BattleVFX.Instance;
            if (vfx == null || mgr.CurrentPhase == ClimatePhase.ScoutSetup) return;
            SimBalanceConfig cfg = mgr.Config;

            for (int i = 0; i < NetworkResourceNode.AllNodes.Count; i++)
            {
                NetworkResourceNode n = NetworkResourceNode.AllNodes[i];
                if (n == null || !n.IsSpawned || !n.HasOutpost.Value) continue;
                int owner = n.OwnerPlayerId.Value;
                if (owner < 0 || owner > 3 || n.IsSubmerged()) continue;

                float baseRate = n.Type == ResourceType.Food ? cfg.BaseFoodYield
                               : n.Type == ResourceType.Timber ? cfg.BaseTimberYield
                               : cfg.BaseGoldCoalYield;
                float gain = baseRate * n.YieldMultiplier.Value * mgr.ComputeNodeClimateMultiplier(owner, n) * IncomeTickSeconds;
                Vector3 p = n.transform.position;
                Color rc = ResColor(n.Type);

                if (gain < 0.5f)
                {
                    vfx.SpawnFloatingText(p + Vector3.up * 4.5f, "üretim durdu", new Color(0.65f, 0.65f, 0.65f), 0.75f, 1.4f, false);
                    continue;
                }

                string boost = gain > baseRate * n.YieldMultiplier.Value * IncomeTickSeconds * 1.5f ? " 2x!" : "";
                vfx.SpawnFloatingText(p + Vector3.up * 4.5f, $"+{Mathf.RoundToInt(gain)} {ResName(n.Type)}{boost}", rc, boost.Length > 0 ? 1.15f : 0.95f, 1.6f, true);

                NetworkBuilding th = RTSPlayerController.FindTeamTownHall(owner);
                if (th != null && th.CurrentTHState == TownHallState.Deployed)
                    vfx.EmitResourceFlow(p + Vector3.up * 1.2f, th.transform.position + Vector3.up * 2.5f, rc, Mathf.Clamp(Mathf.RoundToInt(gain / 3f), 2, 6));
            }
        }

        // ---- World labels (training + capture progress) ---------------------

        private StatusLabel GetLabel(Object key)
        {
            if (_labels.TryGetValue(key, out StatusLabel l))
            {
                l.Used = true;
                return l;
            }
            if (_labelPool.Count > 0)
            {
                l = _labelPool[_labelPool.Count - 1];
                _labelPool.RemoveAt(_labelPool.Count - 1);
            }
            else
            {
                GameObject go = new GameObject("NarratorStatusLabel");
                go.transform.SetParent(transform, false);
                TextMesh tm = go.AddComponent<TextMesh>();
                tm.font = _font;
                tm.fontSize = 64;
                tm.anchor = TextAnchor.LowerCenter;
                tm.alignment = TextAlignment.Center;
                tm.fontStyle = FontStyle.Bold;
                tm.richText = true;
                MeshRenderer mr = go.GetComponent<MeshRenderer>();
                if (_font != null) mr.sharedMaterial = _font.material;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                WorldBillboardLabel wb = go.AddComponent<WorldBillboardLabel>();
                wb.LabelMesh = tm;
                wb.Priority = 8;               // training / capture bars beat ordinary labels in the declutter pass
                wb.MaxVisibleDistance = 100000f;
                l = new StatusLabel { Tf = go.transform, Tm = tm };
            }
            l.Tf.gameObject.SetActive(true);
            l.Used = true;
            _labels[key] = l;
            return l;
        }

        private static string Bar(float t, int cells)
        {
            int filled = Mathf.Clamp(Mathf.RoundToInt(t * cells), 0, cells);
            StringBuilder sb = new StringBuilder(cells + 2);
            sb.Append('[');
            for (int i = 0; i < cells; i++) sb.Append(i < filled ? '|' : '.');
            sb.Append(']');
            return sb.ToString();
        }

        private void PlaceLabel(StatusLabel l, Vector3 worldPos, string text, Color col, float size)
        {
            float k = _cam != null ? Mathf.Clamp(Vector3.Distance(_cam.transform.position, worldPos) / 60f, 1f, 3f) : 1f;
            l.Tf.position = worldPos + Vector3.up * (k - 1f) * 1.5f;
            l.Tf.localScale = Vector3.one * (0.11f * size * k);
            if (_cam != null) l.Tf.rotation = _cam.transform.rotation;
            l.Tm.text = text;
            l.Tm.color = col;
        }

        private void UpdateWorldLabels()
        {
            foreach (KeyValuePair<Object, StatusLabel> kv in _labels) kv.Value.Used = false;
            float now = Time.time;

            // Training progress above Town Halls / War Camps
            for (int i = 0; i < NetworkBuilding.AllBuildings.Count; i++)
            {
                NetworkBuilding b = NetworkBuilding.AllBuildings[i];
                if (b == null || !b.IsSpawned) continue;
                if (b.BType != BuildingType.TownHall && b.BType != BuildingType.WarCamp) continue;
                if (b.CraftQueueCount.Value <= 0 || b.CraftingRole.Value < 0 || b.CurrentTHState != TownHallState.Deployed) continue;

                StatusLabel l = GetLabel(b);
                string uName = BattleFeedUI.UnitName(b.CraftingRole.Value, false);
                int waiting = b.CraftQueueCount.Value - 1;
                string extra = waiting > 0 ? $"  <color=#9AA7B4>+{waiting} sırada</color>" : "";
                Color tc = Color.Lerp(RTSTeamColors.GetColor(b.OwnerTeamId.Value), Color.white, 0.35f);
                float h = b.BType == BuildingType.TownHall ? 9.5f : 7.5f;
                PlaceLabel(l, b.transform.position + Vector3.up * h,
                    $"Yetiştiriliyor: {uName}\n<color=#9BE38A>{Bar(b.CraftProgress.Value, 12)}</color>{extra}", tc, 1f);
            }

            // Capture progress above nodes being taken
            for (int i = 0; i < NetworkResourceNode.AllNodes.Count; i++)
            {
                NetworkResourceNode n = NetworkResourceNode.AllNodes[i];
                if (n == null || !n.IsSpawned) continue;
                float prog = n.CaptureProgress.Value;
                if (!_lastCaptureValue.TryGetValue(n, out float last) || Mathf.Abs(last - prog) > 0.01f)
                {
                    _lastCaptureValue[n] = prog;
                    _lastCaptureChange[n] = now;
                }
                bool active = prog > 0.5f && n.CapturingPlayerId.Value >= 0 &&
                              _lastCaptureChange.TryGetValue(n, out float changed) && now - changed < 1.2f;
                if (!active) continue;

                int team = n.CapturingPlayerId.Value;
                StatusLabel l = GetLabel(n);
                Color tc = Color.Lerp(RTSTeamColors.GetColor(team), Color.white, 0.3f);
                string verb = n.OwnerPlayerId.Value >= 0 ? "ALINIYOR" : "ELE GEÇİRİLİYOR";
                PlaceLabel(l, n.transform.position + Vector3.up * 6.2f,
                    $"T{team + 1} {verb} %{Mathf.RoundToInt(prog)}\n<color=#8FD3FF>{Bar(prog / 100f, 12)}</color>", tc, 0.95f);
            }

            // Recycle unused
            _staleKeys.Clear();
            foreach (KeyValuePair<Object, StatusLabel> kv in _labels)
                if (!kv.Value.Used || kv.Key == null) _staleKeys.Add(kv.Key);
            for (int i = 0; i < _staleKeys.Count; i++)
            {
                StatusLabel l = _labels[_staleKeys[i]];
                l.Tf.gameObject.SetActive(false);
                _labelPool.Add(l);
                _labels.Remove(_staleKeys[i]);
            }
        }

        private void HideAllLabels()
        {
            foreach (KeyValuePair<Object, StatusLabel> kv in _labels)
            {
                kv.Value.Tf.gameObject.SetActive(false);
                _labelPool.Add(kv.Value);
            }
            _labels.Clear();
            _lastCaptureValue.Clear();
            _lastCaptureChange.Clear();
        }
    }
}
