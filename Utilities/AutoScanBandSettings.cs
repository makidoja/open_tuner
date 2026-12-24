namespace opentuner.Utilities
{
    /// <summary>Auto Scan per receiver: 0 ALL, 1 WIDE (1 MS and above), 2 NARROW (500 kS and below).</summary>
    public class AutoScanBandSettings
    {
        public int[] band { get; set; } = new int[GlobalDefines.MaxReceivers];
        /// <summary>Rotate period per receiver, seconds (30, 60 or 120).</summary>
        public int[] rotate { get; set; }
    }
}
