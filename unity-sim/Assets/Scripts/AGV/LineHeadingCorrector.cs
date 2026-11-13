using System;

namespace AGV.Controller
{
    /// <summary>Koreksi heading satu kali per edge setelah 0,30 m kondisi LINE stabil berturut-turut.</summary>
    public sealed class LineHeadingCorrector
    {
        public double StableDistanceM { get; private set; }
        public bool Applied { get; private set; }

        public void ResetEdge()
        {
            StableDistanceM = 0;
            Applied = false;
        }

        public bool Step(bool enabled, bool followLine, bool nodeCreep, bool turning,
            bool line, double posMm, double omegaCommand, double deltaEncoderM)
        {
            bool eligible = enabled && followLine && !nodeCreep && !turning && line &&
                Math.Abs(posMm) <= 2 && Math.Abs(omegaCommand) <= 0.02;
            if (!eligible) { StableDistanceM = 0; return false; }
            if (Applied) return false;
            StableDistanceM += Math.Max(0, deltaEncoderM);
            if (StableDistanceM < 0.30) return false;
            Applied = true;
            return true;
        }
    }
}
