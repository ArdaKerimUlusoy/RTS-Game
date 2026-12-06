using System.Collections.Generic;
using UnityEngine;

namespace RTS.Gameplay
{
    /// <summary>
    /// Crisp 3D camera-facing overhead label for Units, Nomad Caravans, Shore Shipwrecks, and Chokepoints.
    /// Faces whichever camera is actively rendering (both Game View and Scene View!) so text is never backwards.
    ///
    /// Screen-space declutter (play mode): every frame, labels are ranked by Priority (Ana Kamp > Savas Kampi >
    /// contested nodes > ... > unit labels) and a label that would overlap a more important one on screen is hidden.
    /// This keeps a busy base readable instead of a pile of overlapping text.
    /// </summary>
    [ExecuteAlways]
    public class WorldBillboardLabel : MonoBehaviour
    {
        public TextMesh LabelMesh;
        public float MaxVisibleDistance = 280f;

        [Tooltip("Higher wins when two labels overlap on screen. Units 1, minor buildings 2, nodes 2-4, War Camp 5, Ana Kamp 7, narrator 8+.")]
        public int Priority = 1;

        private MeshRenderer _renderer;
        private bool _inRange = true;
        private bool _declutterHidden;
        private bool _shownLastPass;

        private static readonly List<WorldBillboardLabel> s_active = new List<WorldBillboardLabel>();
        private static readonly List<WorldBillboardLabel> s_candidates = new List<WorldBillboardLabel>();
        private static readonly List<Rect> s_accepted = new List<Rect>();
        private static readonly Vector3[] s_corners = new Vector3[8];
        private static int s_lastDeclutterFrame = -1;
        public static bool DeclutterEnabled = true;

        public static WorldBillboardLabel Attach(Transform parent, Vector3 localOffset, string initialText, Color color, float characterSize = 0.16f)
        {
            GameObject go = new GameObject("OverheadLabel");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localOffset;

            TextMesh tm = go.AddComponent<TextMesh>();
            tm.text = initialText;
            // High glyph resolution + proportionally smaller characterSize = same size, much crisper text
            tm.fontSize = 128;
            tm.characterSize = characterSize * (48f / 128f);
            tm.anchor = TextAnchor.LowerCenter;
            tm.alignment = TextAlignment.Center;
            tm.fontStyle = FontStyle.Bold;
            tm.color = color;

            MeshRenderer mr = go.GetComponent<MeshRenderer>();
            if (mr != null)
            {
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
            }

            WorldBillboardLabel bill = go.AddComponent<WorldBillboardLabel>();
            bill.LabelMesh = tm;
            return bill;
        }

        public void SetTextAndColor(string text, Color color)
        {
            if (LabelMesh == null) return;
            if (LabelMesh.text != text) LabelMesh.text = text;
            LabelMesh.color = color;
        }

        private void OnEnable()
        {
            if (!s_active.Contains(this)) s_active.Add(this);
        }

        private void OnDisable()
        {
            s_active.Remove(this);
        }

        private void LateUpdate()
        {
            Camera cam = Camera.main;
#if UNITY_EDITOR
            if (!Application.isPlaying && UnityEditor.SceneView.lastActiveSceneView != null && UnityEditor.SceneView.lastActiveSceneView.camera != null)
            {
                cam = UnityEditor.SceneView.lastActiveSceneView.camera;
            }
#endif
            if (cam == null) return;
            if (LabelMesh == null) LabelMesh = GetComponent<TextMesh>();
            if (LabelMesh == null) return;

            // Toggle the renderer, not the GameObject: this component lives on the same GameObject,
            // so SetActive(false) would also stop LateUpdate and the label would never come back.
            if (_renderer == null) _renderer = LabelMesh.GetComponent<MeshRenderer>();

            float dSq = (cam.transform.position - transform.position).sqrMagnitude;
            _inRange = dSq <= MaxVisibleDistance * MaxVisibleDistance;
            if (_inRange)
                transform.rotation = cam.transform.rotation;

            if (Application.isPlaying && DeclutterEnabled && Time.frameCount != s_lastDeclutterFrame)
            {
                s_lastDeclutterFrame = Time.frameCount;
                RunDeclutter(cam);
            }
            if (!Application.isPlaying || !DeclutterEnabled) _declutterHidden = false;

            bool vis = _inRange && !_declutterHidden;
            if (_renderer != null && _renderer.enabled != vis)
                _renderer.enabled = vis;
        }

        private static void RunDeclutter(Camera cam)
        {
            s_candidates.Clear();
            Vector3 camPos = cam.transform.position;
            for (int i = s_active.Count - 1; i >= 0; i--)
            {
                WorldBillboardLabel l = s_active[i];
                if (l == null) { s_active.RemoveAt(i); continue; }
                l._declutterHidden = false;
                if (!l._inRange || l._renderer == null || l.LabelMesh == null || string.IsNullOrEmpty(l.LabelMesh.text)) continue;
                s_candidates.Add(l);
            }

            s_candidates.Sort((a, b) => SortKey(b, camPos).CompareTo(SortKey(a, camPos)));
            s_accepted.Clear();

            for (int i = 0; i < s_candidates.Count; i++)
            {
                WorldBillboardLabel l = s_candidates[i];
                if (!TryScreenRect(cam, l._renderer.bounds, out Rect r))
                {
                    l._shownLastPass = false;
                    continue;
                }

                bool overlaps = false;
                for (int k = 0; k < s_accepted.Count; k++)
                {
                    if (s_accepted[k].Overlaps(r)) { overlaps = true; break; }
                }

                l._declutterHidden = overlaps;
                l._shownLastPass = !overlaps;
                if (!overlaps) s_accepted.Add(r);
            }
        }

        private static float SortKey(WorldBillboardLabel l, Vector3 camPos)
        {
            float dist = Vector3.Distance(camPos, l.transform.position);
            // Priority dominates; a label that was visible last frame gets a small bonus so labels don't flicker
            return l.Priority * 1000f + (l._shownLastPass ? 120f : 0f) - dist;
        }

        private static bool TryScreenRect(Camera cam, Bounds b, out Rect rect)
        {
            Vector3 mn = b.min, mx = b.max;
            s_corners[0] = new Vector3(mn.x, mn.y, mn.z);
            s_corners[1] = new Vector3(mx.x, mn.y, mn.z);
            s_corners[2] = new Vector3(mn.x, mx.y, mn.z);
            s_corners[3] = new Vector3(mx.x, mx.y, mn.z);
            s_corners[4] = new Vector3(mn.x, mn.y, mx.z);
            s_corners[5] = new Vector3(mx.x, mn.y, mx.z);
            s_corners[6] = new Vector3(mn.x, mx.y, mx.z);
            s_corners[7] = new Vector3(mx.x, mx.y, mx.z);

            float xMin = float.MaxValue, yMin = float.MaxValue, xMax = float.MinValue, yMax = float.MinValue;
            for (int i = 0; i < 8; i++)
            {
                Vector3 sp = cam.WorldToScreenPoint(s_corners[i]);
                if (sp.z <= 0f)
                {
                    rect = default(Rect);
                    return false;
                }
                xMin = Mathf.Min(xMin, sp.x);
                yMin = Mathf.Min(yMin, sp.y);
                xMax = Mathf.Max(xMax, sp.x);
                yMax = Mathf.Max(yMax, sp.y);
            }
            // Shrink slightly: AABB of rotated text is a bit larger than the glyphs themselves
            float shrinkX = (xMax - xMin) * 0.06f;
            float shrinkY = (yMax - yMin) * 0.1f;
            rect = Rect.MinMaxRect(xMin + shrinkX, yMin + shrinkY, xMax - shrinkX, yMax - shrinkY);
            return true;
        }
    }
}
