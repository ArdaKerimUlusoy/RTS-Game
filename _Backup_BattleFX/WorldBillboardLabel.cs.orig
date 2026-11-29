using UnityEngine;

namespace RTS.Gameplay
{
    /// <summary>
    /// Crisp 3D camera-facing overhead label for Units, Nomad Caravans, Shore Shipwrecks, and Chokepoints.
    /// Faces whichever camera is actively rendering (both Game View and Scene View!) so text is never backwards.
    /// </summary>
    [ExecuteAlways]
    public class WorldBillboardLabel : MonoBehaviour
    {
        public TextMesh LabelMesh;
        public float MaxVisibleDistance = 280f;

        public static WorldBillboardLabel Attach(Transform parent, Vector3 localOffset, string initialText, Color color, float characterSize = 0.16f)
        {
            GameObject go = new GameObject("OverheadLabel");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localOffset;

            TextMesh tm = go.AddComponent<TextMesh>();
            tm.text = initialText;
            tm.fontSize = 48;
            tm.characterSize = characterSize;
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

        private void LateUpdate()
        {
            Camera cam = Camera.main;
#if UNITY_EDITOR
            if (!Application.isPlaying && UnityEditor.SceneView.lastActiveSceneView != null && UnityEditor.SceneView.lastActiveSceneView.camera != null)
            {
                cam = UnityEditor.SceneView.lastActiveSceneView.camera;
            }
#endif
            if (cam == null || LabelMesh == null) return;

            float dSq = (cam.transform.position - transform.position).sqrMagnitude;
            bool vis = dSq <= MaxVisibleDistance * MaxVisibleDistance;
            if (LabelMesh.gameObject.activeSelf != vis)
                LabelMesh.gameObject.SetActive(vis);

            if (vis)
                transform.rotation = cam.transform.rotation;
        }
    }
}
