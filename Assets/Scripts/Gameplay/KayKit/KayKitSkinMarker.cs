using UnityEngine;

namespace RTS.Gameplay
{
    /// <summary>Marks a spawned KayKit visual so graybox code (team tint loops, primitive hiders) can skip it.</summary>
    public class KayKitSkinMarker : MonoBehaviour
    {
        public int Key = -1;
        public float Height;
        public float Width;
    }
}
