using UnityEngine;
using UnityEngine.InputSystem;

namespace RTS.Gameplay
{
    /// <summary>
    /// Smooth RTS Camera using Unity InputSystem (WASD / Arrows, Middle-Mouse Drag, Scroll Wheel Zoom, Space to Focus Town Hall).
    /// </summary>
    public class RTSCameraController : MonoBehaviour
    {
        public static RTSCameraController Instance { get; private set; }

        public float PanSpeed = 95f;
        public float ZoomSpeed = 16f;
        public float MinHeight = 22f;
        public float MaxHeight = 215f;
        public Vector2 BoundsX = new Vector2(-265f, 265f);
        public Vector2 BoundsZ = new Vector2(-240f, 240f);

        private float _targetHeight = 95f;
        private Vector2 _lastDragMousePos;
        private bool _dragging;

        private void Awake()
        {
            Instance = this;
            _targetHeight = transform.position.y > 5f ? transform.position.y : 46f;
        }

        public void FocusWorldPoint(Vector3 worldTarget)
        {
            Vector3 pos = transform.position;
            pos.x = Mathf.Clamp(worldTarget.x, BoundsX.x, BoundsX.y);
            pos.z = Mathf.Clamp(worldTarget.z - _targetHeight * 0.68f, BoundsZ.x, BoundsZ.y);
            transform.position = pos;
        }

        private void Update()
        {
            Keyboard kb = Keyboard.current;
            Mouse mouse = Mouse.current;
            float dt = Time.unscaledDeltaTime;

            Vector3 move = Vector3.zero;
            if (kb != null)
            {
                if (kb.wKey.isPressed || kb.upArrowKey.isPressed) move.z += 1f;
                if (kb.sKey.isPressed || kb.downArrowKey.isPressed) move.z -= 1f;
                if (kb.dKey.isPressed || kb.rightArrowKey.isPressed) move.x += 1f;
                if (kb.aKey.isPressed || kb.leftArrowKey.isPressed) move.x -= 1f;
            }

            if (mouse != null)
            {
                if (mouse.middleButton.wasPressedThisFrame)
                {
                    _dragging = true;
                    _lastDragMousePos = mouse.position.ReadValue();
                }
                else if (mouse.middleButton.wasReleasedThisFrame)
                {
                    _dragging = false;
                }

                if (_dragging)
                {
                    Vector2 cur = mouse.position.ReadValue();
                    Vector2 delta = cur - _lastDragMousePos;
                    _lastDragMousePos = cur;
                    move.x -= delta.x * 0.06f;
                    move.z -= delta.y * 0.06f;
                }

                float scroll = mouse.scroll.ReadValue().y;
                if (Mathf.Abs(scroll) > 0.01f)
                {
                    _targetHeight = Mathf.Clamp(_targetHeight - Mathf.Sign(scroll) * ZoomSpeed, MinHeight, MaxHeight);
                }
            }

            Vector3 pos = transform.position;
            float heightScale = Mathf.Lerp(0.75f, 1.85f, (_targetHeight - MinHeight) / (MaxHeight - MinHeight));
            pos.x = Mathf.Clamp(pos.x + move.x * PanSpeed * heightScale * dt, BoundsX.x, BoundsX.y);
            pos.z = Mathf.Clamp(pos.z + move.z * PanSpeed * heightScale * dt, BoundsZ.x, BoundsZ.y);
            pos.y = Mathf.Lerp(pos.y, _targetHeight, 10f * dt);
            transform.position = pos;
            transform.rotation = Quaternion.Euler(54f, 0f, 0f);
        }
    }
}
