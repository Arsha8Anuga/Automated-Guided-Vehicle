using System;

namespace AGV.Controller
{
    /// <summary>Motor N20 ideal tanpa noise; satu instance untuk setiap roda.</summary>
    public sealed class MotorModel
    {
        public const double TimeConstantS = 0.05;
        public const double MaxSpeedMps = 0.223;
        public double SpeedMps { get; private set; }

        public double Step(double setpointMps, double dt)
        {
            if (double.IsNaN(setpointMps) || double.IsInfinity(setpointMps) ||
                double.IsNaN(dt) || double.IsInfinity(dt) || dt <= 0 || dt > TimeConstantS)
                throw new ArgumentOutOfRangeException(nameof(dt), "Motor membutuhkan setpoint terhingga dan 0 < dt <= tau.");
            double target = Math.Max(-MaxSpeedMps, Math.Min(MaxSpeedMps, setpointMps));
            SpeedMps += (target - SpeedMps) * dt / TimeConstantS;
            SpeedMps = Math.Max(-MaxSpeedMps, Math.Min(MaxSpeedMps, SpeedMps));
            return SpeedMps;
        }

        public void Reset() { SpeedMps = 0; }
    }
}
