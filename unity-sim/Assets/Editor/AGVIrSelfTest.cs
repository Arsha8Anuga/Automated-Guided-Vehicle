#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEditor;
using UnityEngine;
using AGV.Controller;

namespace AGV.EditorTools
{
    public static class AGVIrSelfTest
    {
        [MenuItem("Tools/AGV/IR Self-Test")]
        public static void Run()
        {
            var model = new IrLineSensorModel();
            var centers = new IrLineSensorModel.Point[8];
            for (int i = 0; i < 8; i++) centers[i] = new IrLineSensorModel.Point((i - 3.5) * 12.7, 0);
            var shapes = new List<IrLineSensorModel.Shape>();
            var result = new IrLineSensorModel.Reading();
            int passed = 0, failed = 0;
            foreach (double shift in new double[] { 0, 10, -10 })
            {
                SetLine(shapes, shift);
                model.Evaluate(centers, shapes, result);
                bool ok = result.Valid && result.Status == IrLineSensorModel.LineStatus.LINE &&
                    (shift == 0 ? Math.Abs(result.PosMm) < 1e-9 :
                    Math.Sign(result.PosMm) == Math.Sign(shift) && Math.Abs(result.PosMm - shift) <= 2);
                Check(ok, "Garis " + shift + " mm: pos_mm=" + F(result.PosMm), ref passed, ref failed);
            }
            shapes.Clear();
            model.Evaluate(centers, shapes, result);
            Check(!result.Valid && double.IsNaN(result.PosMm) && result.Status == IrLineSensorModel.LineStatus.LOST,
                "Tanpa garis: LOST, valid=false, pos_mm=NaN", ref passed, ref failed);
            shapes.Add(IrLineSensorModel.Shape.Node(new IrLineSensorModel.Point(0, 0), 120));
            model.Evaluate(centers, shapes, result);
            Check(result.Valid && result.Status == IrLineSensorModel.LineStatus.NODE && Array.TrueForAll(result.Adc, a => a == 3800),
                "Area penuh hitam: NODE, delapan ADC=3800", ref passed, ref failed);

            bool monotonic = true, deterministic = true, adcRange = true;
            double previous = double.NegativeInfinity;
            var repeat = new IrLineSensorModel.Reading();
            var table = new StringBuilder("[IR Self-Test] Sapuan: pergeseran_mm -> pos_mm\n");
            for (int step = 0; step <= 80; step++)
            {
                double shift = -20 + step * 0.5;
                SetLine(shapes, shift);
                model.Evaluate(centers, shapes, result);
                model.Evaluate(centers, shapes, repeat);
                if (!result.Valid || result.PosMm < previous - 1e-9) monotonic = false;
                if (result.PosMm != repeat.PosMm || result.Status != repeat.Status) deterministic = false;
                for (int i = 0; i < 8; i++)
                {
                    if (result.Adc[i] != repeat.Adc[i]) deterministic = false;
                    if (result.Adc[i] < 0 || result.Adc[i] > 4095) adcRange = false;
                }
                previous = result.PosMm;
                table.Append(F(shift)).Append(" -> ").Append(F(result.PosMm)).AppendLine();
            }
            Debug.Log(table.ToString());
            Check(monotonic, "Sapuan -20..+20 mm langkah 0,5 mm: tidak pernah menurun", ref passed, ref failed);
            Check(deterministic, "Pembacaan ulang identik", ref passed, ref failed);
            Check(adcRange, "ADC dalam rentang 0..4095", ref passed, ref failed);
            Debug.Log("[IR Self-Test] " + (failed == 0 ? "PASS" : "FAIL") + ": " + passed + " lulus, " + failed + " gagal.");
        }

        private static string F(double value) { return value.ToString("F4", CultureInfo.InvariantCulture); }
        private static void SetLine(List<IrLineSensorModel.Shape> shapes, double shift)
        {
            shapes.Clear();
            shapes.Add(IrLineSensorModel.Shape.Edge(
                new IrLineSensorModel.Point(shift, -1000), new IrLineSensorModel.Point(shift, 1000)));
        }
        private static void Check(bool ok, string name, ref int passed, ref int failed)
        {
            if (ok) { passed++; Debug.Log("[IR Self-Test] PASS " + name); }
            else { failed++; Debug.LogError("[IR Self-Test] FAIL " + name); }
        }
    }
}
#endif
