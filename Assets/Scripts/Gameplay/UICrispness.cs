using UnityEngine;
using UnityEngine.UI;

namespace RTS.Gameplay
{
    /// <summary>
    /// Keeps all procedurally built uGUI text sharp:
    /// - Screen-space canvases render pixel-perfect (glyph quads snapped to whole pixels)
    /// - Text outlines are exactly 1 screen pixel wide, whatever the CanvasScaler factor
    ///   (a 1.2-unit outline at a 0.6 scale factor smears into a soft halo that reads as "blurry")
    /// Bootstraps itself; no scene setup needed.
    /// </summary>
    public class UICrispness : MonoBehaviour
    {
        private float _timer;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Boot()
        {
            if (FindFirstObjectByType<UICrispness>() != null) return;
            GameObject go = new GameObject("UICrispness");
            go.hideFlags = HideFlags.HideInHierarchy;
            DontDestroyOnLoad(go);
            go.AddComponent<UICrispness>();
        }

        private void Update()
        {
            _timer -= Time.unscaledDeltaTime;
            if (_timer > 0f) return;
            _timer = 0.5f;
            Sweep();
        }

        private static void Sweep()
        {
            Canvas[] canvases = FindObjectsByType<Canvas>(FindObjectsSortMode.None);
            for (int i = 0; i < canvases.Length; i++)
            {
                Canvas c = canvases[i];
                if (c.isRootCanvas && c.renderMode != RenderMode.WorldSpace && !c.pixelPerfect)
                    c.pixelPerfect = true;
            }

            Outline[] outlines = FindObjectsByType<Outline>(FindObjectsSortMode.None);
            for (int i = 0; i < outlines.Length; i++)
            {
                Outline o = outlines[i];
                if (o.GetComponent<Text>() == null) continue; // only text outlines (frames keep their look)
                Canvas c = o.GetComponentInParent<Canvas>();
                float scale = c != null && c.rootCanvas != null ? c.rootCanvas.scaleFactor : 1f;
                float px = 1f / Mathf.Max(0.05f, scale);
                Vector2 want = new Vector2(px, -px);
                if ((o.effectDistance - want).sqrMagnitude > 0.0001f)
                {
                    o.effectDistance = want;
                    Color ec = o.effectColor;
                    if (ec.a > 0.85f) { ec.a = 0.85f; o.effectColor = ec; }
                }
            }
        }
    }
}
