using System;

namespace opentuner.MediaPlayers
{
    /// <summary>
    /// The volume slider in dB: 100 % is full level, 0 is silence, and every step between is the same number of dB
    /// (40 dB over the slider), so a quarter of the way is no longer nearly silent. VLC and MPV take a cubic volume
    /// and the FFmpeg player a linear one, so the same slider gave three different loudnesses; each player now
    /// converts this one scale into its own. (After DH1RK's dB volume scale in OpenReceiver.)
    /// </summary>
    public static class VolumeCurve
    {
        public const double RangeDb = 40;

        /// <summary>The slider position (0..100 %) as a level in dB (negative infinity for 0).</summary>
        public static double Db(int percent)
        {
            if (percent <= 0) return double.NegativeInfinity;
            return -RangeDb * (1.0 - Math.Min(100, percent) / 100.0);
        }

        /// <summary>The amplitude factor (1 = full level).</summary>
        public static double Gain(int percent)
        {
            return percent <= 0 ? 0 : Math.Pow(10.0, Db(percent) / 20.0);
        }

        /// <summary>For VLC and MPV, whose volume is cubic: the setting (0..100) that gives this slider's level.</summary>
        public static int CubicVolume(int percent)
        {
            return (int)Math.Round(100.0 * Math.Pow(Gain(percent), 1.0 / 3.0));
        }

        /// <summary>For a player whose volume is linear in amplitude (the FFmpeg player).</summary>
        public static int LinearVolume(int percent)
        {
            return (int)Math.Round(100.0 * Gain(percent));
        }
    }
}
