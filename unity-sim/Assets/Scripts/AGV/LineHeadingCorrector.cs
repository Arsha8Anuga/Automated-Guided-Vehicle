using System;
using System.Collections.Generic;

namespace AGV.Controller
{
    /// <summary>Regresi posisi garis pada jendela geser 0,30 m encoder yang kontinu.</summary>
    public sealed class LineHeadingCorrector
    {
        private struct Sample { public double S, Pos, OmegaAbs; }
        private readonly List<Sample> _samples = new List<Sample>();
        private double _distance, _lastAppliedDistance = double.NegativeInfinity;
        public double StableDistanceM { get; private set; }
        public double SlopeMmPer300Mm { get; private set; }
        public double MeanPosMm { get; private set; }
        public double MeanAbsOmegaRadps { get; private set; }

        public void ResetEdge()
        {
            _samples.Clear();
            StableDistanceM = 0;
        }

        public void ResetPose()
        {
            ResetEdge();
            _distance = 0;
            _lastAppliedDistance = double.NegativeInfinity;
        }

        public bool Step(bool enabled, bool followLine, bool nodeCreep, bool turning,
            bool line, double posMm, double omegaCommand, double deltaEncoderM, double omegaAlignMax)
        {
            _distance += Math.Max(0, deltaEncoderM);
            if (!enabled || !followLine || nodeCreep || turning || !line ||
                double.IsNaN(posMm) || double.IsInfinity(posMm))
            { ResetEdge(); return false; }
            // Sampel ketika diam tidak boleh mengubah bobot regresi.
            if (_samples.Count > 0 && _distance <= _samples[_samples.Count - 1].S) return false;
            _samples.Add(new Sample { S = _distance, Pos = posMm, OmegaAbs = Math.Abs(omegaCommand) });
            double cutoff = _distance - 0.30;
            while (_samples.Count > 1 && _samples[1].S <= cutoff) _samples.RemoveAt(0);
            StableDistanceM = _distance - _samples[0].S;
            if (StableDistanceM < 0.30 || _samples.Count < 2) return false;
            // Interpolasi batas kiri: jendela tepat 0,30 m, bukan melebar satu tick.
            Sample first = _samples[0], next = _samples[1];
            double fraction = (cutoff - first.S) / (next.S - first.S);
            first.Pos += (next.Pos - first.Pos) * fraction;
            first.OmegaAbs += (next.OmegaAbs - first.OmegaAbs) * fraction;
            first.S = cutoff;
            _samples[0] = first;
            StableDistanceM = 0.30;
            double sumS = 0, sumP = 0, sumOmegaAbs = 0;
            foreach (Sample sample in _samples)
            {
                sumS += sample.S - cutoff;
                sumP += sample.Pos;
                sumOmegaAbs += sample.OmegaAbs;
            }
            double meanS = sumS / _samples.Count;
            MeanPosMm = sumP / _samples.Count;
            MeanAbsOmegaRadps = sumOmegaAbs / _samples.Count;
            double covariance = 0, variance = 0;
            foreach (Sample sample in _samples)
            {
                double ds = sample.S - cutoff - meanS;
                covariance += ds * (sample.Pos - MeanPosMm);
                variance += ds * ds;
            }
            SlopeMmPer300Mm = variance > 0 ? covariance / variance * 0.30 : double.PositiveInfinity;
            if (Math.Abs(SlopeMmPer300Mm) > 0.5 || Math.Abs(MeanPosMm) > 2 ||
                MeanAbsOmegaRadps > omegaAlignMax ||
                _distance - _lastAppliedDistance < 0.30) return false;
            _lastAppliedDistance = _distance;
            return true;
        }
    }
}
