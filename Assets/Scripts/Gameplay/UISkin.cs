using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace RTS.Gameplay
{
    /// <summary>
    /// AoE-style UI skin: loads the generated sprites from Resources/RTSUI (wood frames, gold trim, bronze
    /// buttons, resource / unit / building icons) and offers small factory helpers so the main menu, lobby
    /// and in-game HUD all share one look. If a sprite was imported as a plain texture, it is converted at
    /// runtime with the right 9-slice border, so it works either way.
    /// </summary>
    public static class UISkin
    {
        private static readonly Dictionary<string, Sprite> s_cache = new Dictionary<string, Sprite>();
        private static Font s_font, s_titleFont;
        private static bool s_fontsLoaded;

        // left, bottom, right, top (pixels) — must match the .meta files
        private static readonly Dictionary<string, Vector4> s_borders = new Dictionary<string, Vector4>
        {
            { "frame_wood", new Vector4(24, 24, 24, 24) },
            { "panel_dark", new Vector4(14, 14, 14, 14) },
            { "frame_parchment", new Vector4(20, 20, 20, 20) },
            { "btn_stone", new Vector4(14, 12, 14, 12) },
            { "btn_gold", new Vector4(14, 12, 14, 12) },
            { "slot_frame", new Vector4(14, 14, 14, 14) },
            { "bar_top", new Vector4(8, 12, 8, 8) },
            { "btn_rim", new Vector4(16, 14, 16, 14) },
            { "bar_center", new Vector4(60, 20, 60, 4) },
            { "ribbon", new Vector4(40, 8, 40, 8) }
        };

        // AoE IV palette: cream text, muted gold trim, dark slate panels
        public static readonly Color Gold = new Color(0.94f, 0.80f, 0.50f);
        public static readonly Color GoldDim = new Color(0.78f, 0.66f, 0.44f);
        public static readonly Color Parchment = new Color(0.95f, 0.9f, 0.78f);
        public static readonly Color TextLight = new Color(0.93f, 0.90f, 0.82f);
        public static readonly Color TextMuted = new Color(0.64f, 0.62f, 0.58f);
        public static readonly Color Slate = new Color(0.36f, 0.41f, 0.50f);

        /// <summary>Body / data font (Source Sans 3 SemiBold). Falls back to Unity's built-in font.</summary>
        public static Font Font
        {
            get { LoadFonts(); return s_font; }
        }

        /// <summary>Heading font (Cinzel Bold — Trajan-style capitals like Age of Empires). Falls back to the body font.</summary>
        public static Font TitleFont
        {
            get { LoadFonts(); return s_titleFont; }
        }

        private static void LoadFonts()
        {
            if (s_fontsLoaded && s_font != null && s_titleFont != null) return;
            s_fontsLoaded = true;
            s_font = Resources.Load<Font>("RTSUI/Fonts/SourceSans3-SemiBold");
            if (s_font == null) s_font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            s_titleFont = Resources.Load<Font>("RTSUI/Fonts/Cinzel-Bold");
            if (s_titleFont == null) s_titleFont = s_font;
        }

        /// <summary>Cinzel has no arrows / check marks: use it only when every character exists in it.</summary>
        public static Font PickFont(string text, bool preferTitle)
        {
            if (!preferTitle) return Font;
            Font tf = TitleFont;
            if (tf == Font || string.IsNullOrEmpty(text)) return tf;
            bool inTag = false;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch == '<') { inTag = true; continue; }
                if (ch == '>') { inTag = false; continue; }
                if (inTag || char.IsWhiteSpace(ch)) continue;
                if (!tf.HasCharacter(ch)) return Font;
            }
            return tf;
        }

        /// <summary>Switches a label to the heading font (if its text allows).</summary>
        public static Text AsTitle(Text t)
        {
            if (t == null) return null;
            t.font = PickFont(t.text, true);
            if (t.font == TitleFont && TitleFont != Font) t.fontStyle = FontStyle.Normal;
            return t;
        }

        public static Sprite Get(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (s_cache.TryGetValue(name, out Sprite cached) && cached != null) return cached;

            Sprite sp = Resources.Load<Sprite>("RTSUI/" + name);
            if (sp == null)
            {
                Texture2D tex = Resources.Load<Texture2D>("RTSUI/" + name);
                if (tex != null)
                {
                    s_borders.TryGetValue(name, out Vector4 border);
                    sp = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f, 0,
                                       SpriteMeshType.FullRect, border);
                    sp.name = name;
                }
            }
            s_cache[name] = sp;
            return sp;
        }

        // ---------------------------------------------------------------------
        // Factory helpers
        // ---------------------------------------------------------------------

        public static RectTransform Rect(GameObject go, Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot, Vector2 pos, Vector2 size)
        {
            RectTransform rt = go.GetComponent<RectTransform>();
            if (rt == null) rt = go.AddComponent<RectTransform>();
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.pivot = pivot;
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            return rt;
        }

        public static GameObject Node(string name, Transform parent)
        {
            GameObject go = new GameObject(name);
            go.AddComponent<RectTransform>().SetParent(parent, false);
            return go;
        }

        /// <summary>Sliced framed panel ("frame_wood", "panel_dark", "frame_parchment", "bar_top"...).</summary>
        public static Image Panel(string name, Transform parent, string sprite, Color tint, bool raycast = false)
        {
            GameObject go = Node(name, parent);
            Image img = go.AddComponent<Image>();
            Sprite sp = Get(sprite);
            if (sp != null)
            {
                img.sprite = sp;
                img.type = Image.Type.Sliced;
                img.color = tint;
            }
            else
            {
                img.color = new Color(tint.r * 0.12f, tint.g * 0.1f, tint.b * 0.08f, 0.92f);
            }
            img.raycastTarget = raycast;
            return img;
        }

        public static Image Icon(string name, Transform parent, string sprite, Vector2 pos, Vector2 size, Vector2? anchor = null)
        {
            GameObject go = Node(name, parent);
            Vector2 a = anchor ?? new Vector2(0.5f, 0.5f);
            Rect(go, a, a, new Vector2(0.5f, 0.5f), pos, size);
            Image img = go.AddComponent<Image>();
            img.sprite = Get(sprite);
            img.preserveAspect = true;
            img.raycastTarget = false;
            if (img.sprite == null) img.color = new Color(1f, 1f, 1f, 0f);
            return img;
        }

        public static Text Label(Transform parent, string content, int size, FontStyle style, TextAnchor align, Color color,
                                 bool outline = true)
        {
            GameObject go = Node("Text", parent);
            Text t = go.AddComponent<Text>();
            t.font = Font;
            t.text = content;
            t.fontSize = size;
            t.fontStyle = style;
            t.alignment = align;
            t.color = color;
            t.supportRichText = true;
            t.raycastTarget = false;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            if (outline)
            {
                Outline o = go.AddComponent<Outline>();
                o.effectColor = new Color(0f, 0f, 0f, 0.75f);
                o.effectDistance = new Vector2(1.2f, -1.2f);
            }
            return t;
        }

        public static Text LabelAt(Transform parent, string content, int size, FontStyle style, TextAnchor align, Color color,
                                   Vector2 anchor, Vector2 pivot, Vector2 pos, Vector2 dims, bool outline = true)
        {
            Text t = Label(parent, content, size, style, align, color, outline);
            Rect(t.gameObject, anchor, anchor, pivot, pos, dims);
            return t;
        }

        /// <summary>Bevelled button. Primary = gold, otherwise tintable stone/bronze.</summary>
        public static Button Button(Transform parent, string label, Vector2 pos, Vector2 size, UnityAction onClick,
                                    bool primary = false, Color? tint = null, int fontSize = 16, Vector2? anchor = null)
        {
            GameObject go = Node("Btn_" + label, parent);
            Vector2 a = anchor ?? new Vector2(0.5f, 0.5f);
            Rect(go, a, a, new Vector2(0.5f, 0.5f), pos, size);
            Image img = go.AddComponent<Image>();
            Sprite sp = Get(primary ? "btn_gold" : "btn_stone");
            Color baseTint = tint ?? (primary ? Color.white : Slate);
            if (sp != null)
            {
                img.sprite = sp;
                img.type = Image.Type.Sliced;
                img.color = baseTint;
            }
            else
            {
                img.color = primary ? new Color(0.8f, 0.6f, 0.2f) : baseTint * 0.6f;
            }

            Button b = go.AddComponent<Button>();
            b.targetGraphic = img;
            ColorBlock cb = b.colors;
            cb.normalColor = Color.white;
            cb.highlightedColor = new Color(1.15f, 1.12f, 1.02f);
            cb.pressedColor = new Color(0.78f, 0.74f, 0.68f);
            cb.disabledColor = new Color(0.45f, 0.45f, 0.45f, 0.8f);
            cb.colorMultiplier = 1.15f;
            b.colors = cb;
            if (onClick != null) b.onClick.AddListener(onClick);

            // Gold rim drawn on top, untinted, so coloured buttons keep the same trim
            Sprite rimSp = primary ? null : Get("btn_rim");
            if (rimSp != null)
            {
                GameObject rimGo = Node("Rim", go.transform);
                Rect(rimGo, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
                Image ri = rimGo.AddComponent<Image>();
                ri.sprite = rimSp;
                ri.type = Image.Type.Sliced;
                ri.raycastTarget = false;
            }

            Text t = Label(go.transform, label, fontSize, FontStyle.Bold, TextAnchor.MiddleCenter,
                           primary ? new Color(0.2f, 0.11f, 0.03f) : TextLight, outline: !primary);
            t.font = PickFont(label, true);
            t.fontStyle = t.font == TitleFont && TitleFont != Font ? FontStyle.Normal : FontStyle.Bold;
            RectTransform trt = t.rectTransform;
            trt.anchorMin = Vector2.zero;
            trt.anchorMax = Vector2.one;
            trt.offsetMin = new Vector2(6f, 2f);
            trt.offsetMax = new Vector2(-6f, -2f);
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Truncate;
            return b;
        }

        public static void SetButtonLabel(Button b, string label)
        {
            if (b == null) return;
            Text t = b.GetComponentInChildren<Text>();
            if (t == null) return;
            t.text = label;
            if (t.font == Font || t.font == TitleFont)
            {
                t.font = PickFont(label, true);
                t.fontStyle = t.font == TitleFont && TitleFont != Font ? FontStyle.Normal : FontStyle.Bold;
            }
        }

        public static InputField Input(Transform parent, string initial, string placeholder, Vector2 pos, Vector2 size,
                                       int charLimit = 24, Vector2? anchor = null)
        {
            GameObject go = Node("Input", parent);
            Vector2 a = anchor ?? new Vector2(0.5f, 0.5f);
            Rect(go, a, a, new Vector2(0.5f, 0.5f), pos, size);
            Image bg = go.AddComponent<Image>();
            Sprite sp = Get("frame_parchment");
            if (sp != null)
            {
                bg.sprite = sp;
                bg.type = Image.Type.Sliced;
                bg.color = new Color(1f, 0.97f, 0.9f);
            }
            else bg.color = Parchment;

            InputField inp = go.AddComponent<InputField>();
            inp.characterLimit = charLimit;

            Text txt = Label(go.transform, "", 17, FontStyle.Bold, TextAnchor.MiddleLeft, new Color(0.22f, 0.13f, 0.06f), outline: false);
            txt.supportRichText = false;
            RectTransform trt = txt.rectTransform;
            trt.anchorMin = Vector2.zero;
            trt.anchorMax = Vector2.one;
            trt.offsetMin = new Vector2(12f, 4f);
            trt.offsetMax = new Vector2(-12f, -4f);
            txt.horizontalOverflow = HorizontalWrapMode.Overflow;

            Text ph = Label(go.transform, placeholder, 16, FontStyle.Italic, TextAnchor.MiddleLeft, new Color(0.42f, 0.32f, 0.22f, 0.7f), outline: false);
            RectTransform prt = ph.rectTransform;
            prt.anchorMin = Vector2.zero;
            prt.anchorMax = Vector2.one;
            prt.offsetMin = new Vector2(12f, 4f);
            prt.offsetMax = new Vector2(-12f, -4f);

            inp.textComponent = txt;
            inp.placeholder = ph;
            inp.text = initial;
            return inp;
        }

        /// <summary>Simple hover callbacks for tooltips.</summary>
        public static void Hover(GameObject go, UnityAction onEnter, UnityAction onExit)
        {
            EventTrigger trig = go.GetComponent<EventTrigger>();
            if (trig == null) trig = go.AddComponent<EventTrigger>();
            EventTrigger.Entry e1 = new EventTrigger.Entry { eventID = EventTriggerType.PointerEnter };
            e1.callback.AddListener(_ => onEnter());
            trig.triggers.Add(e1);
            EventTrigger.Entry e2 = new EventTrigger.Entry { eventID = EventTriggerType.PointerExit };
            e2.callback.AddListener(_ => onExit());
            trig.triggers.Add(e2);
        }

        public static string Hex(Color c) => ColorUtility.ToHtmlStringRGB(c);

        /// <summary>Round bronze medallion button (AoE IV style) with an icon and an optional caption under it.</summary>
        public static Button RoundButton(Transform parent, string icon, Vector2 pos, float size, UnityAction onClick,
                                         Vector2? anchor = null, string caption = null, int captionSize = 15)
        {
            GameObject go = Node("Round_" + icon, parent);
            Vector2 a = anchor ?? new Vector2(0.5f, 0.5f);
            Rect(go, a, a, new Vector2(0.5f, 0.5f), pos, new Vector2(size, size));
            Image bg = go.AddComponent<Image>();
            bg.sprite = Get("btn_round");
            bg.color = bg.sprite != null ? Color.white : new Color(0.15f, 0.18f, 0.23f, 0.95f);
            bg.raycastTarget = true;
            Button b = go.AddComponent<Button>();
            b.targetGraphic = bg;
            ColorBlock cb = b.colors;
            cb.normalColor = Color.white;
            cb.highlightedColor = new Color(1.18f, 1.12f, 1f);
            cb.pressedColor = new Color(0.8f, 0.76f, 0.7f);
            cb.disabledColor = new Color(0.5f, 0.5f, 0.5f, 0.85f);
            cb.colorMultiplier = 1.2f;
            b.colors = cb;
            if (onClick != null) b.onClick.AddListener(onClick);
            Icon("Icon", go.transform, icon, Vector2.zero, new Vector2(size * 0.56f, size * 0.56f));
            if (!string.IsNullOrEmpty(caption))
            {
                Text c = LabelAt(go.transform, caption, captionSize, FontStyle.Normal, TextAnchor.UpperCenter, Gold,
                    new Vector2(0.5f, 0f), new Vector2(0.5f, 1f), new Vector2(0f, -1f), new Vector2(size + 60f, captionSize + 8f));
                AsTitle(c);
                c.name = "Caption";
            }
            return b;
        }

        /// <summary>AoE IV main-menu entry: large serif caption, turns gold with an ornament when hovered.</summary>
        public static Button MenuItem(Transform parent, string label, string description, Vector2 pos, UnityAction onClick,
                                      Text descriptionTarget = null, int fontSize = 30, Vector2? anchor = null)
        {
            GameObject go = Node("MenuItem_" + label, parent);
            Vector2 a = anchor ?? new Vector2(0f, 1f);
            Rect(go, a, a, new Vector2(0f, 0.5f), pos, new Vector2(520f, fontSize + 22f));
            Image hit = go.AddComponent<Image>();
            hit.color = new Color(0f, 0f, 0f, 0f);
            Button b = go.AddComponent<Button>();
            b.transition = Selectable.Transition.None;
            b.targetGraphic = hit;
            if (onClick != null) b.onClick.AddListener(onClick);

            Image marker = Icon("Marker", go.transform, "ornament", new Vector2(250f, -(fontSize * 0.5f + 8f)), new Vector2(500f, 22f), new Vector2(0f, 0.5f));
            marker.preserveAspect = false;
            Text t = LabelAt(go.transform, label, fontSize, FontStyle.Normal, TextAnchor.MiddleLeft, TextLight,
                new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 2f), new Vector2(520f, fontSize + 16f));
            AsTitle(t);
            t.horizontalOverflow = HorizontalWrapMode.Overflow;

            MenuItemFx fx = go.AddComponent<MenuItemFx>();
            fx.Label = t;
            fx.Marker = marker;
            fx.Description = description;
            fx.DescriptionTarget = descriptionTarget;
            return b;
        }
    }

    /// <summary>Hover animation for <see cref="UISkin.MenuItem"/>: slide right, gold text, ornament underline, description line.</summary>
    public class MenuItemFx : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
    {
        public Text Label;
        public Image Marker;
        public string Description;
        public Text DescriptionTarget;
        private bool _hover;
        private float _t;

        public void OnPointerEnter(PointerEventData e)
        {
            _hover = true;
            if (DescriptionTarget != null) DescriptionTarget.text = Description ?? "";
        }

        public void OnPointerExit(PointerEventData e)
        {
            _hover = false;
            if (DescriptionTarget != null && DescriptionTarget.text == (Description ?? "")) DescriptionTarget.text = "";
        }

        private void Start()
        {
            Apply();
        }

        private void OnDisable()
        {
            _hover = false;
            _t = 0f;
            Apply();
        }

        private void Update()
        {
            float target = _hover ? 1f : 0f;
            if (Mathf.Approximately(_t, target)) return;
            _t = Mathf.MoveTowards(_t, target, Time.unscaledDeltaTime * 7f);
            Apply();
        }

        private void Apply()
        {
            if (Label != null)
            {
                Label.color = Color.Lerp(UISkin.TextLight, UISkin.Gold, _t);
                Label.rectTransform.anchoredPosition = new Vector2(16f * _t, 2f);
            }
            if (Marker != null) Marker.color = new Color(1f, 1f, 1f, _t);
        }
    }
}
