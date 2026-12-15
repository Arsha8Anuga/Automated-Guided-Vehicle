using System.Collections.Generic;
using AGV.Core;
using UnityEngine;

namespace AGV.Controller
{
    /// <summary>Pembacaan IR saja; tidak mengirim alarm atau perintah gerak.</summary>
    public sealed class AGVIrArray : MonoBehaviour
    {
        public MapLoader mapLoader;
        public Transform[] channels = new Transform[8];
        public int adcWhite = 300;
        public int adcBlack = 3800;
        public float gridStepMm = 0.2f;
        public float lostWeightThreshold = 0.01f;
        public float nodeBlackThreshold = 0.9f;
        public int nodeMinBlackChannels = 7;
        // TODO: konfirmasi ukuran dan bentuk penanda fisik; docs/02 belum menetapkannya.
        // Persegi hitam sisi 0,12 m untuk model, berbeda dari palang visual lama 80 mm.
        public float nodeMarkerSizeM = 0.12f;

        public IrLineSensorModel.Reading Reading { get; } = new IrLineSensorModel.Reading();
        public bool Ready { get; private set; }
        private readonly IrLineSensorModel _model = new IrLineSensorModel();
        private readonly IrLineSensorModel.Point[] _centers = new IrLineSensorModel.Point[8];
        private readonly List<IrLineSensorModel.Shape> _shapes = new List<IrLineSensorModel.Shape>();

        private void Start()
        {
            // Kalibrasi ADC boleh mengikuti kontrak; geometri dunia tetap dari builder/model.
            if (mapLoader == null) mapLoader = GetComponent<AGVKinematics>()?.mapLoader;
            var p = mapLoader != null ? mapLoader.RuntimeParams : null;
            if (p == null) return;
            adcWhite = Mathf.RoundToInt(p.ir_adc_white);
            adcBlack = Mathf.RoundToInt(p.ir_adc_black);
        }

        private void FixedUpdate()
        {
            Ready = false;
            Reading.Valid = false;
            Reading.PosMm = double.NaN;
            Reading.Status = IrLineSensorModel.LineStatus.LOST;
            if (mapLoader == null || mapLoader.loadedMap == null || channels == null || channels.Length != 8) return;
            for (int i = 0; i < 8; i++)
            {
                if (channels[i] == null) return;
                _centers[i] = FloorPoint(channels[i].position);
            }
            _shapes.Clear();
            var physical = mapLoader.GetComponent<AGV.Environment.PhysicalArenaMap>();
            var map = physical != null && physical.WorldMap != null ? physical.WorldMap : mapLoader.loadedMap;
            if (map.edges != null)
                foreach (var edge in map.edges)
                {
                    if (edge == null) continue;
                    var a = physical != null && physical.WorldMap != null ? physical.GetNode(edge.a) : mapLoader.GetNode(edge.a);
                    var b = physical != null && physical.WorldMap != null ? physical.GetNode(edge.b) : mapLoader.GetNode(edge.b);
                    if (a == null || b == null) continue;
                    _shapes.Add(IrLineSensorModel.Shape.Edge(
                        FloorPoint(MapLoader.ArenaCmToWorld(a.x, a.y)),
                        FloorPoint(MapLoader.ArenaCmToWorld(b.x, b.y))));
                }
            if (map.nodes != null)
                foreach (var node in map.nodes)
                    if (node != null)
                        _shapes.Add(IrLineSensorModel.Shape.Node(
                            FloorPoint(MapLoader.ArenaCmToWorld(node.x, node.y)), nodeMarkerSizeM * 1000.0));
            _model.AdcWhite = adcWhite;
            _model.AdcBlack = adcBlack;
            // Pembulatan menghindari 0,2f berubah menjadi grid 31 sel akibat representasi float.
            _model.GridStepMm = System.Math.Round(gridStepMm, 6);
            _model.LostWeightThreshold = lostWeightThreshold;
            _model.NodeBlackThreshold = nodeBlackThreshold;
            _model.NodeMinBlackChannels = nodeMinBlackChannels;
            _model.Evaluate(_centers, _shapes, Reading);
            Ready = true;
        }

        private static IrLineSensorModel.Point FloorPoint(Vector3 world)
        {
            return new IrLineSensorModel.Point(world.x * 1000.0, world.z * 1000.0);
        }
    }
}
