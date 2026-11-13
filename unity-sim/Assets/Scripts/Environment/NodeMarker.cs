using UnityEngine;

namespace AGV.Environment
{
    /// <summary>
    /// Komponen penanda metadata pada setiap objek Node (A-I) di Arena 3D.
    /// Dipakai oleh RFID Reader (`RC522`) dan sistem navigasi.
    /// </summary>
    public class NodeMarker : MonoBehaviour
    {
        public string nodeId;
        public string nodeType;
        public string role;
        public string rfidUid;
        public Vector2 arenaPositionCm;
        public Vector3 worldPosition;
    }
}
