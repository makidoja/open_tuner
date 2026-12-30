using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace OpenTuner.Linux.Core
{
    /// <summary>
    /// The saved default setup (HW menu → Save this setup as the default): the receiver type,
    /// connected or not, each receiver's tuning and the stream in each stream window. Streams are
    /// otherwise cleared at every start; a saved default brings its own back. As Windows 2.0.21.
    /// </summary>
    public sealed class StartupSetup
    {
        public bool Saved { get; set; }
        public DateTime SavedUtc { get; set; }
        public int ReceiverType { get; set; }
        public bool SecondPicoTuner { get; set; }
        public int ThirdUnitKind { get; set; }
        public bool Connect { get; set; }
        public long[] FrequencyKHz { get; set; } = new long[LinuxSettings.MaxReceivers];
        public int[] SymbolRate { get; set; } = new int[LinuxSettings.MaxReceivers];
        public long[] OffsetKHz { get; set; } = new long[LinuxSettings.MaxReceivers];
        public int[] RfPort { get; set; } = new int[LinuxSettings.MaxReceivers];
        public int StreamExtraWindows { get; set; }
        public bool[] StreamOverride { get; set; } = new bool[LinuxSettings.MaxReceivers];
        public StreamEntry[] StreamAssigned { get; set; } = new StreamEntry[LinuxSettings.MaxReceivers];

        public static string FilePath => Path.Combine(LinuxSettings.Folder, "startup-setup.json");
        private static readonly JsonSerializerOptions Json = new JsonSerializerOptions { WriteIndented = true };

        public static StartupSetup Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var s = JsonSerializer.Deserialize<StartupSetup>(File.ReadAllText(FilePath), Json);
                    if (s != null) return s;
                }
            }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Default setup could not be read"); }
            return new StartupSetup();
        }

        public static void Clear()
        {
            try { if (File.Exists(FilePath)) File.Delete(FilePath); } catch (Exception ex) { Serilog.Log.Warning(ex, "Default setup: clear"); }
        }

        public void Save()
        {
            Directory.CreateDirectory(LinuxSettings.Folder);
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, FilePath, true);
        }

        /// <summary>Take the setup from the settings now (connected: whether a receiver is running).</summary>
        public static StartupSetup From(LinuxSettings s, bool connected)
        {
            var d = new StartupSetup
            {
                Saved = true, SavedUtc = DateTime.UtcNow, ReceiverType = s.ReceiverType, SecondPicoTuner = s.SecondPicoTuner,
                ThirdUnitKind = s.ThirdUnitKind, Connect = connected, StreamExtraWindows = s.StreamExtraWindows,
                FrequencyKHz = (long[])s.FrequencyKHz.Clone(), SymbolRate = (int[])s.SymbolRate.Clone(),
                OffsetKHz = (long[])s.OffsetKHz.Clone(), RfPort = (int[])s.RfPort.Clone(),
                StreamOverride = (bool[])s.StreamOverride.Clone(),
                StreamAssigned = s.StreamAssigned.Select(e => e == null || string.IsNullOrWhiteSpace(e.Url) ? null : new StreamEntry(e.Title, e.Url)).ToArray()
            };
            return d;
        }

        /// <summary>At start: put the saved setup into the settings (before the receivers are laid out).</summary>
        public void ApplyTo(LinuxSettings s)
        {
            s.ReceiverType = ReceiverType;
            s.SecondPicoTuner = SecondPicoTuner;
            s.ThirdUnitKind = ThirdUnitKind;
            s.StreamExtraWindows = StreamExtraWindows;
            for (int i = 0; i < LinuxSettings.MaxReceivers; i++)
            {
                if (FrequencyKHz != null && i < FrequencyKHz.Length && FrequencyKHz[i] > 0) s.FrequencyKHz[i] = FrequencyKHz[i];
                if (SymbolRate != null && i < SymbolRate.Length && SymbolRate[i] > 0) s.SymbolRate[i] = SymbolRate[i];
                if (OffsetKHz != null && i < OffsetKHz.Length) s.OffsetKHz[i] = OffsetKHz[i];
                if (RfPort != null && i < RfPort.Length) s.RfPort[i] = RfPort[i];
                s.StreamOverride[i] = StreamOverride != null && i < StreamOverride.Length && StreamOverride[i];
                s.StreamAssigned[i] = StreamAssigned != null && i < StreamAssigned.Length ? StreamAssigned[i] : null;
            }
        }
    }
}
