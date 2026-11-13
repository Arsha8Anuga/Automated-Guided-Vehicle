using System;

namespace AGV.Controller
{
    /// <summary>PID posisi garis: galat dalam mm, omega positif belok kiri dalam rad/s.</summary>
    public sealed class LineFollowController
    {
        public double Kp { get; set; } = 0.020;
        public double Ki { get; set; } = 0.0;
        public double Kd { get; set; } = 0.001;
        public double WMax { get; set; } = 0.50;
        public double TrackM { get; set; }
        public double OmegaCommand { get; private set; }
        public double IntegralMmS { get; private set; }
        private double _previousError;
        private bool _hasPreviousError;

        public LineFollowController(double trackM)
        {
            if (!Finite(trackM) || trackM <= 0) throw new ArgumentOutOfRangeException(nameof(trackM));
            TrackM = trackM;
        }

        public void Reset()
        {
            IntegralMmS = 0;
            OmegaCommand = 0;
            _previousError = 0;
            _hasPreviousError = false;
        }

        public void Step(double posMm, bool valid, double vTarget, double dt, out double vLeft, out double vRight)
        {
            vLeft = vRight = 0;
            if (!valid || !Finite(posMm) || !Finite(vTarget) || !Finite(dt) || dt <= 0)
            {
                Reset();
                return;
            }
            if (!Finite(Kp) || !Finite(Ki) || !Finite(Kd) || !Finite(WMax) || WMax < 0 || !Finite(TrackM) || TrackM <= 0)
                throw new InvalidOperationException("Parameter PID dan track harus terhingga dengan batas yang valid.");

            double error = -posMm;
            double derivative = _hasPreviousError ? (error - _previousError) / dt : 0;
            double candidateIntegral = IntegralMmS + error * dt;
            double baseCommand = Kp * error + Kd * derivative;
            double candidateCommand = baseCommand + Ki * candidateIntegral;
            double integralIncrement = Ki * error * dt;
            // Anti-windup: integrasi hanya bila tidak mendorong lebih jauh ke arah saturasi.
            if (Ki != 0 && !((candidateCommand > WMax && integralIncrement > 0) ||
                            (candidateCommand < -WMax && integralIncrement < 0)))
                IntegralMmS = candidateIntegral;
            if (Ki == 0) IntegralMmS = 0;

            OmegaCommand = Math.Max(-WMax, Math.Min(WMax, baseCommand + Ki * IntegralMmS));
            vLeft = vTarget - OmegaCommand * TrackM / 2;
            vRight = vTarget + OmegaCommand * TrackM / 2;
            _previousError = error;
            _hasPreviousError = true;
        }

        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
