using System;
using UnityEngine;

namespace RTS.Gameplay
{
    /// <summary>
    /// Lightweight procedural scale/squash/punch tween component for juicy RTS graybox visuals:
    /// - Elastic pop-in on unit/building/ice/avalanche spawn
    /// - Smooth shrink-out on salvage/pack/death
    /// - Hit-punch recoil on combat damage
    /// - Seasonal foliage shrink/regrow for Drought & Winter
    /// </summary>
    public class TweenJuice : MonoBehaviour
    {
        private Vector3 _baseScale = Vector3.one;
        private bool _capturedBase;

        private enum Mode { Idle, PopIn, ShrinkOut, ScaleTo, Punch }
        private Mode _mode = Mode.Idle;
        private float _elapsed;
        private float _duration = 0.35f;
        private Vector3 _fromScale;
        private Vector3 _targetScale;
        private Action _onComplete;

        private void CaptureBaseIfNeeded()
        {
            if (!_capturedBase)
            {
                _capturedBase = true;
                _baseScale = transform.localScale;
                // A network client receives objects with the server's *current* scale. When the server has just
                // started its own pop-in, that is 2 % of the real size -> capturing it made every building and
                // unit stay tiny on joining players. A uniformly ~zero scale is never a real base: use 1.
                float maxAxis = Mathf.Max(Mathf.Abs(_baseScale.x), Mathf.Max(Mathf.Abs(_baseScale.y), Mathf.Abs(_baseScale.z)));
                if (maxAxis < 0.06f)
                    _baseScale = Vector3.one;
            }
        }

        public void SetBaseScaleExplicit(Vector3 scale)
        {
            _capturedBase = true;
            _baseScale = scale;
        }

        public static void PlayPopIn(GameObject go, float duration = 0.38f)
        {
            if (go == null) return;
            TweenJuice tj = go.GetComponent<TweenJuice>();
            if (tj == null) tj = go.AddComponent<TweenJuice>();
            tj.CaptureBaseIfNeeded();
            go.SetActive(true);
            tj._mode = Mode.PopIn;
            tj._elapsed = 0f;
            tj._duration = Mathf.Max(0.05f, duration);
            tj._onComplete = null;
            go.transform.localScale = tj._baseScale * 0.02f;
        }

        public static void PlayShrinkOut(GameObject go, float duration = 0.32f, bool deactivateOnComplete = true, Action onDone = null)
        {
            if (go == null || !go.activeInHierarchy)
            {
                onDone?.Invoke();
                return;
            }
            TweenJuice tj = go.GetComponent<TweenJuice>();
            if (tj == null) tj = go.AddComponent<TweenJuice>();
            tj.CaptureBaseIfNeeded();
            tj._fromScale = go.transform.localScale;
            tj._mode = Mode.ShrinkOut;
            tj._elapsed = 0f;
            tj._duration = Mathf.Max(0.05f, duration);
            tj._onComplete = () =>
            {
                if (deactivateOnComplete && go != null)
                {
                    go.SetActive(false);
                    go.transform.localScale = tj._baseScale;
                }
                onDone?.Invoke();
            };
        }

        public static void PlayScaleMultiplier(GameObject go, Vector3 mult, float duration = 0.6f)
        {
            if (go == null) return;
            TweenJuice tj = go.GetComponent<TweenJuice>();
            if (tj == null) tj = go.AddComponent<TweenJuice>();
            tj.CaptureBaseIfNeeded();
            tj._fromScale = go.transform.localScale;
            tj._targetScale = new Vector3(
                tj._baseScale.x * mult.x,
                tj._baseScale.y * mult.y,
                tj._baseScale.z * mult.z);
            tj._mode = Mode.ScaleTo;
            tj._elapsed = 0f;
            tj._duration = Mathf.Max(0.05f, duration);
            tj._onComplete = null;
        }

        public static void PlayHitPunch(GameObject go, float duration = 0.18f)
        {
            if (go == null || !go.activeInHierarchy) return;
            TweenJuice tj = go.GetComponent<TweenJuice>();
            if (tj == null) tj = go.AddComponent<TweenJuice>();
            tj.CaptureBaseIfNeeded();
            if (tj._mode == Mode.ShrinkOut || tj._mode == Mode.PopIn) return;
            tj._mode = Mode.Punch;
            tj._elapsed = 0f;
            tj._duration = duration;
        }

        private void Update()
        {
            if (_mode == Mode.Idle) return;

            _elapsed += Time.deltaTime;
            float t = Mathf.Clamp01(_elapsed / _duration);

            switch (_mode)
            {
                case Mode.PopIn:
                {
                    // Overshoot spring curve (0 -> 1.16 -> 1.0)
                    float s = EaseOutBack(t);
                    transform.localScale = _baseScale * Mathf.Max(0.01f, s);
                    if (t >= 1f)
                    {
                        transform.localScale = _baseScale;
                        _mode = Mode.Idle;
                    }
                    break;
                }

                case Mode.ShrinkOut:
                {
                    // Slight swell then crisp shrink to zero
                    float s = 1f - EaseInBack(t);
                    transform.localScale = _fromScale * Mathf.Max(0.001f, s);
                    if (t >= 1f)
                    {
                        _mode = Mode.Idle;
                        var cb = _onComplete;
                        _onComplete = null;
                        cb?.Invoke();
                    }
                    break;
                }

                case Mode.ScaleTo:
                {
                    float smooth = t * t * (3f - 2f * t);
                    transform.localScale = Vector3.LerpUnclamped(_fromScale, _targetScale, smooth);
                    if (t >= 1f)
                    {
                        transform.localScale = _targetScale;
                        _mode = Mode.Idle;
                    }
                    break;
                }

                case Mode.Punch:
                {
                    float wave = Mathf.Sin(t * Mathf.PI);
                    Vector3 squash = new Vector3(1f + 0.16f * wave, 1f - 0.14f * wave, 1f + 0.16f * wave);
                    transform.localScale = Vector3.Scale(_baseScale, squash);
                    if (t >= 1f)
                    {
                        transform.localScale = _baseScale;
                        _mode = Mode.Idle;
                    }
                    break;
                }
            }
        }

        private static float EaseOutBack(float x)
        {
            const float c1 = 1.70158f;
            const float c3 = c1 + 1f;
            float xm1 = x - 1f;
            return 1f + c3 * xm1 * xm1 * xm1 + c1 * xm1 * xm1;
        }

        private static float EaseInBack(float x)
        {
            const float c1 = 1.55f;
            const float c3 = c1 + 1f;
            return c3 * x * x * x - c1 * x * x;
        }
    }
}
