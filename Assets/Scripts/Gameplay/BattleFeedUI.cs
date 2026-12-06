using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.UI;
using RTS.Simulation;

namespace RTS.Gameplay
{
    /// <summary>
    /// Spectator kill feed ("SAVAS AKISI") under the top-right control bar:
    /// - "T1 Akinci  >  T3 Okcu" style colored kill lines (repeated kills merge into x2, x3...)
    /// - Building destroyed / drowned lines
    /// - Per-team kill / loss score + live battle count + [B] hotkey hint
    /// Non-interactive (no raycast targets) so it never blocks clicks on the map or HUD.
    /// </summary>
    public class BattleFeedUI : MonoBehaviour
    {
        public static BattleFeedUI Instance { get; private set; }

        public float EntryLifetime = 14f;
        public int MaxEntries = 7;

        private class Entry
        {
            public string Key;
            public string Text;
            public int Count;
            public float Time;
        }

        private readonly List<Entry> _entries = new List<Entry>();
        private readonly int[] _kills = new int[4];
        private readonly int[] _losses = new int[4];

        private GameObject _canvasGo;
        private GameObject _panel;
        private Text _headerText;
        private Text _scoreText;
        private Text _bodyText;
        private Font _font;

        /// <summary>Driven by the HUD: shown for spectators, hidden for players (clean AoE IV-style screen).</summary>
        public static bool Visible = true;

        /// <summary>Driven by the HUD: top edge (below the player list), in 1920x1080 canvas units.</summary>
        public static float TopOffset = -250f;
        private RectTransform _panelRect;
        private bool _dirty = true;
        private float _refreshTimer;
        private int _lastBattleCount = -1;

        private void Awake()
        {
            Instance = this;
            BuildUI();
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        private void BuildUI()
        {
            _font = UISkin.Font;

            _canvasGo = new GameObject("RTS_BattleFeedCanvas");
            _canvasGo.transform.SetParent(transform, false);
            Canvas canvas = _canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 19;
            CanvasScaler scaler = _canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            _panel = new GameObject("BattleFeedPanel");
            RectTransform prt = _panel.AddComponent<RectTransform>();
            prt.SetParent(_canvasGo.transform, false);
            prt.anchorMin = new Vector2(1f, 1f);
            prt.anchorMax = new Vector2(1f, 1f);
            prt.pivot = new Vector2(1f, 1f);
            prt.anchoredPosition = new Vector2(-14f, -120f);
            prt.sizeDelta = new Vector2(360f, 236f);
            _panelRect = prt;
            Image bg = _panel.AddComponent<Image>();
            bg.color = new Color(0.06f, 0.08f, 0.11f, 0.82f);
            bg.raycastTarget = false;
            Sprite skin = UISkin.Get("panel_dark");
            if (skin != null)
            {
                bg.sprite = skin;
                bg.type = Image.Type.Sliced;
                bg.color = new Color(1f, 1f, 1f, 0.95f);
            }

            GameObject stripe = new GameObject("FeedStripe");
            RectTransform srt = stripe.AddComponent<RectTransform>();
            srt.SetParent(_panel.transform, false);
            srt.anchorMin = new Vector2(0f, 1f);
            srt.anchorMax = new Vector2(1f, 1f);
            srt.pivot = new Vector2(0.5f, 1f);
            srt.anchoredPosition = Vector2.zero;
            srt.sizeDelta = new Vector2(0f, 3f);
            Image si = stripe.AddComponent<Image>();
            si.color = new Color(1f, 0.55f, 0.22f, 0.95f);
            si.raycastTarget = false;

            _headerText = CreateText("Header", 13, FontStyle.Bold, TextAnchor.UpperLeft, new Vector2(14f, -10f), new Vector2(336f, 20f));
            _scoreText = CreateText("Score", 12, FontStyle.Bold, TextAnchor.UpperLeft, new Vector2(14f, -32f), new Vector2(336f, 18f));
            _bodyText = CreateText("Body", 12, FontStyle.Normal, TextAnchor.UpperLeft, new Vector2(14f, -56f), new Vector2(336f, 174f));
            stripe.SetActive(false);
            _bodyText.lineSpacing = 1.1f;

            _canvasGo.SetActive(false);
        }

        private Text CreateText(string textName, int size, FontStyle style, TextAnchor anchor, Vector2 pos, Vector2 dims)
        {
            GameObject go = new GameObject(textName);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.SetParent(_panel.transform, false);
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = pos;
            rt.sizeDelta = dims;
            Text t = go.AddComponent<Text>();
            t.font = _font;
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
        // PUSH API
        // =====================================================================

        public static string UnitName(int role, bool scout)
        {
            if (scout) return "Keşifçi";
            switch (role)
            {
                case (int)UnitType.Vanguard: return "Kalkanlı";
                case (int)UnitType.Ranger: return "Okçu";
                case (int)UnitType.Raider: return "Akıncı";
                default: return "Birim";
            }
        }

        public static string BuildingName(int kind)
        {
            switch (kind)
            {
                case (int)BuildingType.TownHall: return "ANA KAMP";
                case (int)BuildingType.NomadYurt: return "Çadır";
                case (int)BuildingType.ResourceOutpost: return "Kaynak Kampı";
                case (int)BuildingType.WarCamp: return "Savaş Kampı";
                case (int)BuildingType.Hearth: return "Ocak";
                case (int)BuildingType.Watchtower: return "Gözcü Kulesi";
                default: return "Yapı";
            }
        }

        private static string Team(int team, string body)
        {
            if (team < 0 || team > 3) return $"<color=#B0B4BA>{body}</color>";
            Color c = Color.Lerp(RTSTeamColors.GetColor(team), Color.white, 0.18f);
            return $"<color=#{ColorUtility.ToHtmlStringRGB(c)}>{body}</color>";
        }

        private static string KillerName(int killerTeam, int killerRole)
        {
            if (killerRole == -2) return Team(killerTeam, $"T{killerTeam + 1} Gözcü Kulesi");
            if (killerTeam < 0) return Team(-1, "?");
            return Team(killerTeam, $"T{killerTeam + 1} {UnitName(killerRole, false)}");
        }

        /// <param name="cause">0 melee, 1 ranged, 2 tower, 3 drowned</param>
        public void PushUnitKill(int killerTeam, int killerRole, int victimTeam, int victimRole, bool victimScout, int cause)
        {
            if (victimTeam >= 0 && victimTeam < 4) _losses[victimTeam]++;
            string victim = Team(victimTeam, $"T{victimTeam + 1} {UnitName(victimRole, victimScout)}");

            string line;
            string key;
            if (cause == 3)
            {
                line = $"{victim} <color=#7EC8FF>boğuldu</color>";
                key = $"drown_{victimTeam}_{victimRole}";
            }
            else
            {
                if (killerTeam >= 0 && killerTeam < 4) _kills[killerTeam]++;
                string verb = cause == 1 || cause == 2 ? "<color=#FFD36A>  ·»  </color>" : "<color=#FF8A5C>  »  </color>";
                line = $"{KillerName(killerTeam, killerRole)}{verb}{victim}";
                key = $"k_{killerTeam}_{killerRole}_{victimTeam}_{victimRole}_{cause}";
            }
            Push(key, line);
        }

        public void PushBuildingDestroyed(int killerTeam, int killerRole, int ownerTeam, int kind, bool flooded)
        {
            string bName = Team(ownerTeam, $"T{ownerTeam + 1} {BuildingName(kind)}");
            string line = flooded
                ? $"{bName} <color=#7EC8FF>sel altında kaldı</color>"
                : $"<b>{KillerName(killerTeam, killerRole)}</b>  <color=#FF6A3C>yıktı:</color>  <b>{bName}</b>";
            Push($"b_{killerTeam}_{ownerTeam}_{kind}_{flooded}", line);
        }

        private void Push(string key, string line)
        {
            float now = Time.unscaledTime;
            if (_entries.Count > 0 && _entries[0].Key == key && now - _entries[0].Time < 4f)
            {
                _entries[0].Count++;
                _entries[0].Time = now;
            }
            else
            {
                _entries.Insert(0, new Entry { Key = key, Text = line, Count = 1, Time = now });
                if (_entries.Count > MaxEntries) _entries.RemoveAt(_entries.Count - 1);
            }
            _dirty = true;
        }

        public void ResetFeed()
        {
            _entries.Clear();
            for (int i = 0; i < 4; i++) { _kills[i] = 0; _losses[i] = 0; }
            _dirty = true;
        }

        // =====================================================================
        // UPDATE
        // =====================================================================

        private void Update()
        {
            bool inMatch = RTSMatchManager.Instance != null && RTSMatchManager.Instance.IsSpawned && RTSMatchManager.Instance.MatchStarted.Value;
            if (_panel.activeSelf != Visible) _panel.SetActive(Visible);
            if (_panelRect != null && Mathf.Abs(_panelRect.anchoredPosition.y - TopOffset) > 0.5f)
                _panelRect.anchoredPosition = new Vector2(-10f, TopOffset);
            if (_canvasGo.activeSelf != inMatch)
            {
                _canvasGo.SetActive(inMatch);
                if (!inMatch) ResetFeed();
            }
            if (!inMatch) return;

            float now = Time.unscaledTime;
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                if (now - _entries[i].Time > EntryLifetime)
                {
                    _entries.RemoveAt(i);
                    _dirty = true;
                }
            }

            int battles = BattleVFX.Instance != null ? BattleVFX.Instance.ActiveBattleCount : 0;
            if (battles != _lastBattleCount)
            {
                _lastBattleCount = battles;
                _dirty = true;
            }

            _refreshTimer -= Time.unscaledDeltaTime;
            if (!_dirty && _refreshTimer > 0f) return;
            _refreshTimer = 0.5f;
            _dirty = false;
            Rebuild(now, battles);
        }

        private void Rebuild(float now, int battles)
        {
            string battleStr = battles > 0
                ? $"<color=#FF8A5C>{battles} aktif çatışma</color>   <color=#9AA7B4>[B] çatışmaya git</color>"
                : "<color=#9AA7B4>Sakin   ·   [B] çatışmaya git</color>";
            _headerText.text = $"<color=#E9CB8B>SAVAŞ AKIŞI</color>     {battleStr}";

            StringBuilder sb = new StringBuilder();
            for (int t = 0; t < 4; t++)
            {
                if (t > 0) sb.Append("    ");
                sb.Append(Team(t, $"T{t + 1}  {_kills[t]}<color=#8A939C>/</color>{_losses[t]}"));
            }
            sb.Append("   <color=#7A8590>(leş/kayıp)</color>");
            _scoreText.text = sb.ToString();

            sb.Length = 0;
            if (_entries.Count == 0)
            {
                sb.Append("<color=#7A8590><i>Henüz kayıp yok...</i></color>");
            }
            for (int i = 0; i < _entries.Count; i++)
            {
                Entry e = _entries[i];
                sb.Append(e.Text);
                if (e.Count > 1) sb.Append($"  <b><color=#FFD36A>x{e.Count}</color></b>");
                sb.Append('\n');
            }
            _bodyText.text = sb.ToString();
        }
    }
}
