using System;

namespace opentuner
{
    /// <summary>
    /// Auto Scan / Rotate: follow a station that changes its symbol rate on the same frequency
    /// (after DH1RK's OpenReceiver #471). A receiver without a lock for 5 s takes the rate the
    /// spectrum has shown on its frequency for 3 s. The same file is used on Windows and Linux.
    /// </summary>
    public sealed class SrFollow
    {
        public enum Step { None, Wait, Follow }

        private const double UnlockedSeconds = 5;   // no lock for this long...
        private const double SteadySeconds = 3;     // ...and the other rate shown for this long
        private const double GiveUpSeconds = 16;    // a rate that never settles: let the scan move on
        private const double StaleSeconds = 7;      // not checked for this long: start again

        private readonly DateTime[] unlockedSince, otherSince, lastCheck;
        private readonly double[] otherSr;

        public SrFollow(int receivers)
        {
            unlockedSince = new DateTime[receivers];
            otherSince = new DateTime[receivers];
            lastCheck = new DateTime[receivers];
            otherSr = new double[receivers];
        }

        /// <summary>Tuned again, or switched on / off: the receiver gets its full time to lock.</summary>
        public void Reset(int rx) { unlockedSince[rx] = otherSince[rx] = DateTime.MinValue; }

        /// <summary>Is this signal the station on the tuned frequency, not a wide neighbour reaching over it?</summary>
        public static bool SameStation(double signalMHz, double signalSrMs, double tunedMHz)
        {
            return Math.Abs(signalMHz - tunedMHz) < Math.Max(0.06, signalSrMs * 0.1);
        }

        /// <summary>A really different rate: the detector rounds to standard rates, the tuned one may be typed (360 / 333).</summary>
        private static bool Differs(double a, double b)
        {
            return a > 0 && b > 0 && Math.Max(a, b) / Math.Min(a, b) > 1.15;
        }

        /// <param name="spectrumSrMs">Rate of the free signal on the tuned frequency, in MS/s; 0 = none.</param>
        public Step Check(int rx, DateTime now, bool locked, double tunedSrMs, double spectrumSrMs)
        {
            if ((now - lastCheck[rx]).TotalSeconds > StaleSeconds) Reset(rx);
            lastCheck[rx] = now;
            if (locked) { Reset(rx); return Step.None; }
            if (unlockedSince[rx] == DateTime.MinValue) unlockedSince[rx] = now;

            if (!Differs(tunedSrMs, spectrumSrMs)) { otherSince[rx] = DateTime.MinValue; return Step.None; }
            if (otherSince[rx] == DateTime.MinValue || Differs(otherSr[rx], spectrumSrMs))
            {
                otherSr[rx] = spectrumSrMs;
                otherSince[rx] = now;
            }
            double unlocked = (now - unlockedSince[rx]).TotalSeconds;
            if (unlocked >= UnlockedSeconds && (now - otherSince[rx]).TotalSeconds >= SteadySeconds)
            {
                Reset(rx);
                return Step.Follow;
            }
            return unlocked < GiveUpSeconds ? Step.Wait : Step.None;
        }
    }
}
