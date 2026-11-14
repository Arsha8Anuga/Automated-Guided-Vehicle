using System;
using System.Collections.Generic;

namespace AGV.Controller
{
    /// <summary>Model IR ideal pada bidang lantai, seluruh ukuran geometri dalam mm.</summary>
    public sealed class IrLineSensorModel
    {
        public struct Point
        {
            public double X, Z;
            public Point(double x, double z) { X = x; Z = z; }
        }

        public struct Shape
        {
            public Point A, B;
            public double WidthMm;
            public bool IsNode;
            public static Shape Edge(Point a, Point b, double widthMm = 19)
            { return new Shape { A = a, B = b, WidthMm = widthMm }; }
            public static Shape Node(Point center, double sizeMm)
            { return new Shape { A = center, B = center, WidthMm = sizeMm, IsNode = true }; }

            internal bool Near(Point p, double radius)
            {
                if (IsNode)
                {
                    // Batas per sumbu lalu jarak tepat ke persegi; sudut tidak terbuang.
                    double dx = Math.Max(0, Math.Abs(p.X - A.X) - WidthMm / 2);
                    double dz = Math.Max(0, Math.Abs(p.Z - A.Z) - WidthMm / 2);
                    return dx * dx + dz * dz <= radius * radius;
                }
                double vx = B.X - A.X, vz = B.Z - A.Z;
                double length2 = vx * vx + vz * vz;
                if (length2 <= 0) return false;
                double t = Math.Max(0, Math.Min(1, ((p.X - A.X) * vx + (p.Z - A.Z) * vz) / length2));
                double ex = p.X - A.X - t * vx, ez = p.Z - A.Z - t * vz;
                double limit = radius + WidthMm / 2;
                return ex * ex + ez * ez <= limit * limit;
            }

            internal bool Contains(Point p)
            {
                if (IsNode)
                    return Math.Abs(p.X - A.X) <= WidthMm / 2 && Math.Abs(p.Z - A.Z) <= WidthMm / 2;
                double vx = B.X - A.X, vz = B.Z - A.Z;
                double length2 = vx * vx + vz * vz;
                if (length2 <= 0) return false;
                double along = (p.X - A.X) * vx + (p.Z - A.Z) * vz;
                if (along < 0 || along > length2) return false;
                double cross = (p.X - A.X) * vz - (p.Z - A.Z) * vx;
                return cross * cross <= WidthMm * WidthMm * length2 / 4;
            }
        }

        public enum LineStatus { LINE, LOST, NODE }
        public sealed class Reading
        {
            public readonly int[] Adc = new int[8];
            public readonly double[] BlackFraction = new double[8];
            public bool Valid;
            // NaN ketika LOST: jangan menyamarkan garis hilang sebagai posisi nol.
            public double PosMm = double.NaN;
            public LineStatus Status = LineStatus.LOST;
        }

        public const double SpotDiameterMm = 6; // Dunia fisik; tidak ditimpa kontrak.
        public int AdcWhite = 300;
        public int AdcBlack = 3800;
        public double GridStepMm = 0.2;
        public double LostWeightThreshold = 0.01;
        public double NodeBlackThreshold = 0.9;
        public int NodeMinBlackChannels = 7;
        private readonly List<Point> _samples = new List<Point>();
        private readonly List<Shape> _candidates = new List<Shape>();
        private double _cachedStep = double.NaN;

        public void Evaluate(Point[] centers, IList<Shape> shapes, Reading result)
        {
            if (centers == null || centers.Length != 8) throw new ArgumentException("IR membutuhkan 8 pusat sensor.");
            if (result == null || shapes == null) throw new ArgumentNullException();
            if (AdcBlack <= AdcWhite) throw new ArgumentException("ADC hitam harus lebih besar daripada putih.");
            if (GridStepMm <= 0 || double.IsNaN(GridStepMm) || double.IsInfinity(GridStepMm))
                throw new ArgumentException("Resolusi grid harus positif dan terhingga.");
            if (_cachedStep != GridStepMm)
            {
                _samples.Clear();
                double radius = SpotDiameterMm * 0.5;
                int count = Math.Max(1, (int)Math.Ceiling(SpotDiameterMm / GridStepMm));
                double step = SpotDiameterMm / count;
                for (int z = 0; z < count; z++)
                    for (int x = 0; x < count; x++)
                    {
                        double dx = (x + 0.5) * step - radius, dz = (z + 0.5) * step - radius;
                        if (dx * dx + dz * dz <= radius * radius) _samples.Add(new Point(dx, dz));
                    }
                _cachedStep = GridStepMm;
            }

            double sum = 0, weighted = 0;
            int blackChannels = 0;
            for (int i = 0; i < 8; i++)
            {
                _candidates.Clear();
                for (int j = 0; j < shapes.Count; j++)
                    if (shapes[j].Near(centers[i], SpotDiameterMm * 0.5)) _candidates.Add(shapes[j]);
                int hits = 0;
                if (_candidates.Count > 0)
                    for (int k = 0; k < _samples.Count; k++)
                    {
                        Point p = new Point(centers[i].X + _samples[k].X, centers[i].Z + _samples[k].Z);
                        for (int j = 0; j < _candidates.Count; j++)
                            if (_candidates[j].Contains(p)) { hits++; break; }
                    }
                double fraction = (double)hits / _samples.Count;
                result.BlackFraction[i] = fraction;
                double rounded = Math.Round(AdcWhite + (AdcBlack - AdcWhite) * fraction, MidpointRounding.AwayFromZero);
                result.Adc[i] = (int)Math.Max(0, Math.Min(4095, rounded));
                double w = Math.Max(0, Math.Min(1, (double)(result.Adc[i] - AdcWhite) / (AdcBlack - AdcWhite)));
                sum += w;
                weighted += w * ((i - 3.5) * 12.7);
                if (w >= NodeBlackThreshold) blackChannels++;
            }
            result.Valid = sum > LostWeightThreshold;
            result.PosMm = result.Valid ? weighted / sum : double.NaN;
            result.Status = !result.Valid ? LineStatus.LOST :
                blackChannels >= NodeMinBlackChannels ? LineStatus.NODE : LineStatus.LINE;
        }
    }
}
