using System;

namespace AGV.Controller
{
    /// <summary>Counter kuadratur ideal per roda; pecahan tetap dibawa termasuk saat mundur.</summary>
    public sealed class EncoderModel
    {
        public const int DefaultCpr = 5880; // TODO: konfirmasi PPR × rasio gearbox × 4 dari datasheet atau ukur
        public int EncoderCpr { get; private set; }
        public long Ticks { get; private set; }
        public double FractionalTicks { get; private set; }

        public EncoderModel(int encoderCpr = DefaultCpr)
        {
            if (encoderCpr <= 0) throw new ArgumentOutOfRangeException(nameof(encoderCpr));
            EncoderCpr = encoderCpr;
        }

        public long Step(double wheelDistanceM, double wheelDiameterM)
        {
            if (wheelDiameterM <= 0) throw new ArgumentOutOfRangeException(nameof(wheelDiameterM));
            double total = FractionalTicks + wheelDistanceM * EncoderCpr / (Math.PI * wheelDiameterM);
            long delta = checked((long)Math.Floor(total));
            Ticks = checked(Ticks + delta);
            FractionalTicks = total - delta;
            return delta;
        }

        /// <summary>Hanya untuk set_pose/reset eksplisit; bukan saat pindah edge atau koreksi RFID.</summary>
        public void Reset()
        {
            Ticks = 0;
            FractionalTicks = 0;
        }
    }
}
