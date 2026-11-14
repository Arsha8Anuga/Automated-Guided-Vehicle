using System;

namespace AGV.Controller
{
    /// <summary>Belok searah hingga garis tujuan ditemukan. Seluruh sudut dalam yaw Unity/radian.</summary>
    public sealed class NodeTurnController
    {
        public enum TurnPhase { FAST, SEARCH, BRAKE, COMPLETE, NO_LINE }
        public TurnPhase Phase { get; private set; }
        public double TargetYaw { get; private set; }
        public double HeadingToleranceDeg = 12;
        public int Direction { get; private set; }
        public double YawRateCommand { get; private set; }
        public bool LastLineRejectedByHeading { get; private set; }
        private const double Deg = Math.PI / 180;

        public void Start(double yaw, double targetYaw)
        {
            double delta = Math.Atan2(Math.Sin(targetYaw - yaw), Math.Cos(targetYaw - yaw));
            // Seri tepat 180 derajat selalu ke kiri, sesuai arah lama; tidak berubah di tengah putaran.
            if (Math.Abs(Math.Abs(delta) - Math.PI) < 1e-6) delta = -Math.PI;
            Direction = delta < 0 ? -1 : 1;
            TargetYaw = yaw + delta;
            Phase = TurnPhase.FAST;
            YawRateCommand = 0;
        }

        public void Step(double yaw, bool line, double posMm, bool wheelsStopped, double rateRadps)
        {
            double remaining = Direction * (TargetYaw - yaw);
            bool headingAllowed = Math.Abs(TargetYaw - yaw) <= HeadingToleranceDeg * Deg;
            LastLineRejectedByHeading = line && !headingAllowed;
            if (Phase == TurnPhase.COMPLETE || Phase == TurnPhase.NO_LINE) { YawRateCommand = 0; return; }
            if (remaining < -30 * Deg)
            {
                Phase = TurnPhase.NO_LINE;
                YawRateCommand = 0;
                return;
            }
            if (Phase == TurnPhase.FAST && remaining <= 15 * Deg) Phase = TurnPhase.SEARCH;
            bool accepted = line && Math.Abs(posMm) <= 5 && headingAllowed;
            if (Phase == TurnPhase.SEARCH && accepted) Phase = TurnPhase.BRAKE;
            if (Phase == TurnPhase.BRAKE && wheelsStopped)
                Phase = accepted ? TurnPhase.COMPLETE : TurnPhase.SEARCH;
            YawRateCommand = Phase == TurnPhase.FAST ? Direction * rateRadps :
                (Phase == TurnPhase.SEARCH ? Direction * rateRadps * 0.5 : 0);
        }
    }
}
