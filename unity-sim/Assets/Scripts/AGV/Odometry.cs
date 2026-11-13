using System;

namespace AGV.Controller
{
    /// <summary>Pose XZ dari delta tick. Yaw radian positif ke kanan, nol menghadap +Z.</summary>
    public sealed class Odometry
    {
        public double X { get; private set; }
        public double Z { get; private set; }
        public double Yaw { get; private set; }
        public double TravelM { get; private set; }
        public double WheelDiameterM { get; }
        public double WheelTrackM { get; }
        public int EncoderCpr { get; }

        public Odometry(double wheelDiameterM, double wheelTrackM, int encoderCpr = EncoderModel.DefaultCpr)
        {
            if (wheelDiameterM <= 0) throw new ArgumentOutOfRangeException(nameof(wheelDiameterM));
            if (wheelTrackM <= 0) throw new ArgumentOutOfRangeException(nameof(wheelTrackM));
            if (encoderCpr <= 0) throw new ArgumentOutOfRangeException(nameof(encoderCpr));
            WheelDiameterM = wheelDiameterM;
            WheelTrackM = wheelTrackM;
            EncoderCpr = encoderCpr;
        }

        public void SetPose(double x, double z, double yaw)
        {
            X = x;
            Z = z;
            Yaw = yaw;
            TravelM = 0;
        }

        public void Step(long deltaLeft, long deltaRight)
        {
            double tickM = Math.PI * WheelDiameterM / EncoderCpr;
            double leftM = deltaLeft * tickM, rightM = deltaRight * tickM;
            double distanceM = (leftM + rightM) * 0.5;
            Yaw -= (rightM - leftM) / WheelTrackM;
            // Urutan yang sama dengan integrasi fisik §2.3: yaw dahulu, lalu translasi.
            X += distanceM * Math.Sin(Yaw);
            Z += distanceM * Math.Cos(Yaw);
            TravelM += distanceM;
        }

        /// <summary>Mode S5: translasi dari encoder, yaw dari IMU.</summary>
        public void Step(long deltaLeft, long deltaRight, double imuYaw)
        {
            double distanceM = (deltaLeft + deltaRight) * 0.5 * Math.PI * WheelDiameterM / EncoderCpr;
            Yaw = imuYaw;
            X += distanceM * Math.Sin(Yaw);
            Z += distanceM * Math.Cos(Yaw);
            TravelM += distanceM;
        }

        public void SetHeading(double yaw) { Yaw = yaw; }

        /// <summary>RFID hanya memberi posisi; tidak mengoreksi yaw atau perjalanan encoder.</summary>
        public double CorrectPosition(double x, double z)
        {
            double dx = x - X, dz = z - Z;
            X = x;
            Z = z;
            return Math.Sqrt(dx * dx + dz * dz);
        }
    }
}
