using UnityEngine;

namespace RTS.Gameplay
{
    /// <summary>
    /// Client-side driver for the Muffalo herd / sub-event props: turns the herd to face its travel
    /// direction (the server only syncs position) and feeds the Animator "Speed" parameter.
    /// </summary>
    public class KayKitHerdAnimator : MonoBehaviour
    {
        public Transform Herd;
        public Animator[] Animators = new Animator[0];

        private Vector3 _lastPos;
        private float _speed;
        private static readonly int HashSpeed = Animator.StringToHash("Speed");

        private void OnEnable()
        {
            _lastPos = transform.position;
        }

        private void LateUpdate()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            Vector3 p = transform.position;
            Vector3 d = p - _lastPos;
            d.y = 0f;
            _lastPos = p;
            float inst = d.magnitude / dt;
            if (inst > 40f) inst = 0f;
            _speed = Mathf.Lerp(_speed, inst, 1f - Mathf.Exp(-6f * dt));

            if (Herd != null && d.sqrMagnitude > 0.00004f)
            {
                Quaternion want = Quaternion.LookRotation(d.normalized, Vector3.up);
                Herd.rotation = Quaternion.Slerp(Herd.rotation, want, 1f - Mathf.Exp(-4f * dt));
            }

            for (int i = 0; i < Animators.Length; i++)
                if (Animators[i] != null && Animators[i].isActiveAndEnabled)
                    Animators[i].SetFloat(HashSpeed, _speed);
        }
    }
}
