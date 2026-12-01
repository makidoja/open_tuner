using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenTuner.Linux.Core
{
    /// <summary>
    /// Settings for the Linux version, saved as JSON in
    /// ~/.config/opentuner-m0cke/settings.json.
    /// </summary>
    public sealed class LinuxSettings
    {
        // ---- PicoTuner / WinterHill over IP
        public string Host { get; set; } = "192.168.1.91";
        public int BasePort { get; set; } = 9900;
        public int Receivers { get; set; } = 2;
        /// <summary>Learn the PicoTuner address from its UDP 9997 broadcasts and status packets.</summary>
        public bool AutoDiscover { get; set; } = true;
        /// <summary>This PC's address for the TS; empty = pick the one on the receiver's subnet.</summary>
        public string LocalIp { get; set; } = "";

        // ---- optional second PicoTuner (Winter Hill mode): RX C and D
        public bool SecondPicoTuner { get; set; } = false;
        public string SecondHost { get; set; } = "";
        public int SecondBasePort { get; set; } = 10000;

        /// <summary>Receivers on screen: 4 with a second PicoTuner, otherwise 1 or 2.</summary>
        [JsonIgnore]
        public int ActiveReceivers => SecondPicoTuner ? 4 : Receivers;

        /// <summary>A second unit needs a base port at least 100 away (its ports run base .. base+44).</summary>
        public static bool BasePortsCompatible(int first, int second) { return Math.Abs(first - second) >= 100; }

        // ---- per receiver (index 0 = RX A)
        public long[] FrequencyKHz { get; set; } = { 10491500, 10491500, 10491500, 10491500 };
        public int[] SymbolRate { get; set; } = { 1500, 1500, 1500, 1500 };
        public long[] OffsetKHz { get; set; } = { 9750000, 9750000, 9750000, 9750000 };
        public int[] RfPort { get; set; } = { 0, 0, 0, 0 };          // 0 = A (top), 1 = B
        public int[] Volume { get; set; } = { 70, 70, 70, 70 };
        public bool[] Muted { get; set; } = { false, false, false, false };

        // ---- LNB supply per input (0 = off, 13 = vertical, 18 = horizontal); C/D = second PicoTuner
        public int[] LnbVoltage { get; set; } = { 0, 0, 0, 0 };

        // ---- app
        /// <summary>"VLC" or "MPV".</summary>
        public string Player { get; set; } = "VLC";
        /// <summary>Restore each receiver's mute state when OpenTuner starts.</summary>
        public bool RememberMute { get; set; } = true;
        public bool ShowSpectrum { get; set; } = true;
        public bool AutoConnect { get; set; } = false;

        // ---- BATC wideband chat
        public const string DefaultSigReport = "SigReport: {SN}/{SP} - {DBM} - ({MER}) - {SR} - {FREQ}";
        public string ChatNick { get; set; } = "";
        public bool ChatAutoLogin { get; set; } = true;
        public bool ChatStayOnTop { get; set; } = false;
        public string ChatDish { get; set; } = "";
        public string ChatSigReport { get; set; } = DefaultSigReport;
        public int ChatFontSize { get; set; } = 12;
        public int ChatWidth { get; set; } = 1120;
        public int ChatHeight { get; set; } = 600;
        public string MediaPath { get; set; } = "";
        public int WindowWidth { get; set; } = 1500;
        public int WindowHeight { get; set; } = 900;

        [JsonIgnore]
        public static string Folder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "opentuner-m0cke");

        [JsonIgnore]
        public static string FilePath => Path.Combine(Folder, "settings.json");

        private static readonly JsonSerializerOptions Json = new JsonSerializerOptions
        {
            WriteIndented = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        public static LinuxSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var s = JsonSerializer.Deserialize<LinuxSettings>(File.ReadAllText(FilePath), Json);
                    if (s != null) { s.Normalise(); return s; }
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Settings could not be read; using defaults");
            }
            var d = new LinuxSettings();
            d.Normalise();
            return d;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Folder);
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
                File.Move(tmp, FilePath, true);   // atomic replace: no half-written file on a crash
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Settings could not be saved");
            }
        }

        /// <summary>Keep arrays the right length after loading an older or edited file.</summary>
        private void Normalise()
        {
            FrequencyKHz = Fit(FrequencyKHz, 4, 10491500L);
            SymbolRate = Fit(SymbolRate, 4, 1500);
            OffsetKHz = Fit(OffsetKHz, 4, 9750000L);
            RfPort = Fit(RfPort, 4, 0);
            Volume = Fit(Volume, 4, 70);
            Muted = Fit(Muted, 4, false);
            LnbVoltage = Fit(LnbVoltage, 4, 0);
            if (SecondHost == null) SecondHost = "";
            if (ChatNick == null) ChatNick = "";
            if (ChatDish == null) ChatDish = "";
            if (string.IsNullOrWhiteSpace(ChatSigReport)) ChatSigReport = DefaultSigReport;
            if (ChatFontSize < 8 || ChatFontSize > 30) ChatFontSize = 12;
            if (ChatWidth == 900 || ChatWidth == 1060) ChatWidth = 1120;   // 0.1.8 default, too narrow for the one-line header
            if (SecondBasePort < 1024 || SecondBasePort > 65000) SecondBasePort = 10000;
            if (SecondPicoTuner) Receivers = 2;
            if (Receivers != 1 && Receivers != 2) Receivers = 2;
            if (BasePort < 1024 || BasePort > 65000) BasePort = 9900;
            if (Player != "VLC" && Player != "MPV") Player = "VLC";
            if (Host == null) Host = "";
            if (LocalIp == null) LocalIp = "";
            if (MediaPath == null) MediaPath = "";
        }

        private static T[] Fit<T>(T[] a, int n, T fill)
        {
            var r = new T[n];
            for (int i = 0; i < n; i++) r[i] = a != null && i < a.Length ? a[i] : fill;
            return r;
        }
    }
}
