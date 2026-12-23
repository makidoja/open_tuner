namespace opentuner.Utilities
{
    /// <summary>1-4 receivers: each receiver's info panel hidden for a bigger picture.</summary>
    public class InfoHiddenSettings
    {
        public bool[] hidden { get; set; } = new bool[GlobalDefines.MaxReceivers];
    }
}
