using UnityEngine;

namespace AGV.Environment.Decor
{
    /// <summary>Gerak dekoratif konstan; tidak terhubung ke kendali atau data produksi.</summary>
    public sealed class DecorConstantMotion : MonoBehaviour
    {
        public Transform rotatingPart;
        public Vector3 localAxis = Vector3.up;
        public float degreesPerSecond = 35f;
        public Renderer beltRenderer;
        public Vector2 textureSpeed = new Vector2(0f, 0.03f);
        private Material _beltMaterial;
        private Vector2 _offset;

        private void Update()
        {
            if (rotatingPart != null)
                rotatingPart.Rotate(localAxis, degreesPerSecond * Time.deltaTime, Space.Self);

            if (beltRenderer == null) return;
            if (_beltMaterial == null) _beltMaterial = beltRenderer.material;
            _offset.x = Mathf.Repeat(_offset.x + textureSpeed.x * Time.deltaTime, 1f);
            _offset.y = Mathf.Repeat(_offset.y + textureSpeed.y * Time.deltaTime, 1f);
            _beltMaterial.SetTextureOffset("_BaseMap", _offset);
        }
    }
}
