using AGV.Core;
using UnityEngine;

namespace AGV.Environment
{
    /// <summary>Geometri arena fisik tetap; terpisah dari peta navigasi yang dapat diperbarui.</summary>
    [DefaultExecutionOrder(-100)]
    public sealed class PhysicalArenaMap : MonoBehaviour
    {
        public MapContract WorldMap { get; private set; }
        private void Start()
        {
            var loader = GetComponent<MapLoader>();
            if (loader != null && loader.loadedMap != null)
                WorldMap = JsonUtility.FromJson<MapContract>(JsonUtility.ToJson(loader.loadedMap));
        }
        public void SetWorld(MapContract map)
        {
            if (map == null) throw new System.ArgumentNullException(nameof(map));
            WorldMap = JsonUtility.FromJson<MapContract>(JsonUtility.ToJson(map));
        }
        public MapNodeData GetNode(string id)
        {
            if (WorldMap == null || WorldMap.nodes == null) return null;
            return WorldMap.nodes.Find(n => n.id == id);
        }
    }
}
