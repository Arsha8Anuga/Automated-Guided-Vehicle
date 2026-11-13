using UnityEngine;

namespace AGV.Environment
{
    /// <summary>
    /// Komponen penanda metadata pada setiap segmen garis lakban Edge (12 edge @ 100 cm).
    /// </summary>
    public class EdgeMarker : MonoBehaviour
    {
        public string edgeId;
        public string nodeA;
        public string nodeB;
        public float lengthCm = 100f;
        public float headingDeg = 0f;
        public Vector3 startWorld;
        public Vector3 endWorld;
        public Vector3 centerWorld;
        public bool isBlocked = false;
        public Renderer tapeRenderer;
    }
}
