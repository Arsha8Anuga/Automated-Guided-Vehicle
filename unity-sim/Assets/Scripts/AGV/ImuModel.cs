using System;

namespace AGV.Controller
{
    /// <summary>IMU yaw ideal. Masukan laju fisik rad/s; noise hanya sampel eksplisit, tanpa RNG.</summary>
    public sealed class ImuModel
    {
        public double bias_dps = 0;
        public double noise_dps = 0;
        public double IntegratedYaw { get; private set; }
        public double HeadingOffset { get; private set; }
        public double Yaw => IntegratedYaw + HeadingOffset;
        public double RateRadps { get; private set; }

        public void Reset(double commandedYaw)
        {
            IntegratedYaw = commandedYaw;
            HeadingOffset = 0;
            RateRadps = 0;
        }

        public void Step(double physicalRateRadps, double dt, double noiseSample = 0)
        {
            if (dt <= 0 || double.IsNaN(physicalRateRadps) || double.IsInfinity(physicalRateRadps))
                throw new ArgumentOutOfRangeException(nameof(dt));
            RateRadps = physicalRateRadps + (bias_dps + noise_dps * noiseSample) * Math.PI / 180;
            IntegratedYaw += RateRadps * dt;
        }

        public double CorrectHeading(double mapYaw)
        {
            double correction = Math.Atan2(Math.Sin(mapYaw - Yaw), Math.Cos(mapYaw - Yaw));
            HeadingOffset += correction;
            return correction;
        }
    }
}
