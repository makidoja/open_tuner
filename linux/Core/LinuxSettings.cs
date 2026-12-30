using System.Linq;
using System;
using System.Collections.Generic;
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

        // ---- receiver type: 0 = PicoTuner (WinterHill mode) over IP, 1 = MiniTiouner on USB,
        //      2 = BATC WinterHill (Raspberry Pi, 4 receivers) over IP
        public int ReceiverType { get; set; } = 0;
        /// <summary>A Winter Hill: the BATC one, or the SDR type's virtual Winter Hill on this PC.</summary>
        [JsonIgnore]
        public bool WinterHillMode => ReceiverType == 2 || SdrMode;

        // ---- 5 = an SDR (RTL-SDR, SDRplay, HackRF, Pluto, Lime) as a virtual Winter Hill on this
        //      PC: DATV-OT starts the SDR kit's sdr-winterhill.py at CONNECT and tunes it on 127.0.0.1.
        [JsonIgnore]
        public bool SdrMode => ReceiverType == 5;
        /// <summary>0 RTL-SDR, 1 SDRplay RSP, 2 HackRF, 3 PlutoSDR, 4 LimeSDR (SdrService.Devices).</summary>
        public int SdrDevice { get; set; } = 1;
        public int SdrReceivers { get; set; } = 2;
        /// <summary>Receive filter roll-off: 0 = 0.35, 1 = 0.25, 2 = 0.20.</summary>
        public int SdrRollOff { get; set; } = 0;
        /// <summary>SDRplay LNA state (0 = most gain).</summary>
        public int SdrLnaState { get; set; } = 2;
        /// <summary>Gain in dB for RTL-SDR / HackRF / Pluto / Lime; -1 = the program's default (40).</summary>
        public double SdrGain { get; set; } = -1;
        /// <summary>The SDR kit's folder; empty = ~/datv-ot-sdr-kit.</summary>
        public string SdrFolder { get; set; } = "";
        public int SdrBasePort { get; set; } = 9900;
        /// <summary>Which SDR of that make (0 = the first found): two of the same make.</summary>
        public int SdrDeviceIndex { get; set; } = 0;

        // ---- More SDRs on this PC (up to 4 in all, as Windows 2.0.21): each its own sdr-winterhill.py on
        //      base + 100, + 200, + 300, so each can sit on its own band. Their receivers follow SDR 1's.
        public const int MoreSdrs = 3;
        public bool[] SdrMoreEnabled { get; set; } = new bool[MoreSdrs];
        public int[] SdrMoreDevice { get; set; } = { 0, 0, 0 };          // SdrService.Devices
        public int[] SdrMoreIndex { get; set; } = { 0, 1, 2 };
        public int[] SdrMoreReceivers { get; set; } = { 1, 1, 1 };
        public double[] SdrMoreGain { get; set; } = { -1, -1, -1 };      // SDRplay: the LNA state; others dB, -1 default
        /// <summary>The more SDRs ticked (index into the SdrMore arrays), with the SDR receiver type.</summary>
        [JsonIgnore]
        public int[] MoreSdrsInUse => SdrMode ? Enumerable.Range(0, MoreSdrs).Where(i => SdrMoreEnabled[i]).ToArray() : new int[0];
        /// <summary>Receivers of SDR unit u (0 = SDR 1), within 8 in all.</summary>
        public int SdrUnitReceivers(int unit)
        {
            int first = Math.Max(1, Math.Min(4, SdrReceivers));
            if (unit == 0) return first;
            int[] more = MoreSdrsInUse;
            int used = first;
            for (int k = 0; k < more.Length; k++)
            {
                int n = Math.Max(0, Math.Min(Math.Max(1, Math.Min(4, SdrMoreReceivers[more[k]])), MaxReceivers - used));
                if (k == unit - 1) return n;
                used += n;
            }
            return 0;
        }
        /// <summary>The base port of SDR unit u: SDR 1's, SDR n's base + 100 x (its row + 1).</summary>
        public int SdrUnitBase(int unit)
        {
            if (unit == 0) return SdrBasePort;
            int[] more = MoreSdrsInUse;
            return SdrBasePort + 100 * (more[unit - 1] + 1);
        }
        /// <summary>With the SDR receiver type: the spectrum strip shows the SDR's spectrum (else BATC's QO-100).</summary>
        public bool SpectrumSdr { get; set; } = false;
        /// <summary>Which SDR's spectrum: 0 = SDR 1, n = the more SDR in row n - 1 (SDR n + 1).</summary>
        public int SpectrumSdrUnit { get; set; } = 0;

        // ---- stream output (as the original OpenTuner's UDP Stream): each receiver's TS to an address
        public string[] UdpOutHost { get; set; } = Enumerable.Repeat("127.0.0.1", MaxReceivers).ToArray();
        public int[] UdpOutPort { get; set; } = Enumerable.Range(5000, MaxReceivers).ToArray();

        // ---- 3 = MiniTiouner on USB (RX A / B) + a network receiver (RX C / D)
        [JsonIgnore]
        public bool CombinedMode => ReceiverType == 3;
        /// <summary>Combined mode's RX C / D: 0 = PicoTuner (WinterHill mode, network), 1 = a second USB device, 2 = BATC WinterHill.</summary>
        public int CombinedNetType { get; set; } = 0;
        /// <summary>The network receiver in use is a BATC WinterHill (on its own or for RX C / D).</summary>
        [JsonIgnore]
        public bool UsesWinterHill => WinterHillMode || (CombinedMode && CombinedNetType == 2);

        // ---- BATC WinterHill (4 receivers): its own address and base port, so switching
        //      between it and PicoTuners doesn't mean retyping them. Base port must be xx00.
        public string WinterHillHost { get; set; } = "";
        public int WinterHillBasePort { get; set; } = 9900;

        /// <summary>Address / base port of the IP receiver in use (PicoTuner 1 or the WinterHill).</summary>
        [JsonIgnore]
        public string IpHost => SdrMode ? "127.0.0.1" : UsesWinterHill ? WinterHillHost : Host;
        [JsonIgnore]
        public int IpBasePort => SdrMode ? SdrBasePort : UsesWinterHill ? WinterHillBasePort : BasePort;
        /// <summary>Two PicoTuners (RX C/D on the second): only with the PicoTuner receiver type.</summary>
        [JsonIgnore]
        public bool DualPico => SecondPicoTuner && ReceiverType == 0;
        /// <summary>USB interface: 0 = auto (PicoTuner, then FTDI module), 1 = FTDI module, 2 = PicoTuner (USB).</summary>
        public int UsbInterface { get; set; } = 0;
        /// <summary>Receivers on the USB board (1 for most FTDI modules, 2 for PicoTuner / dual boards); found at start-up.</summary>
        [JsonIgnore]
        public int UsbDetectedReceivers { get; set; } = 1;
        [JsonIgnore]
        public bool UsbMode => ReceiverType == 1;
        /// <summary>Network streams (BATC, URL): no tuner, the windows play streams (ReceiverType 4).</summary>
        [JsonIgnore] public bool StreamMode => ReceiverType == 4;

        // ---- network streams (v1.8.0)
        public int StreamWindows { get; set; } = 4;
        /// <summary>With a tuner: extra windows beside the receivers that play streams (0 to 2).</summary>
        public int StreamExtraWindows { get; set; } = 0;
        /// <summary>With a tuner: receiver windows switched to play a stream instead (from STREAMS).</summary>
        public bool[] StreamOverride { get; set; } = new bool[MaxReceivers];
        public int StreamCachingMs { get; set; } = 1500;
        public bool StreamAutoReconnect { get; set; } = true;
        public int StreamReconnectSeconds { get; set; } = 10;
        public bool StreamLiveOnly { get; set; } = true;
        public string StreamGroup { get; set; } = "All";
        public List<string> StreamFavourites { get; set; } = new List<string>();
        public List<StreamEntry> StreamRecent { get; set; } = new List<StreamEntry>();
        public StreamEntry[] StreamAssigned { get; set; } = new StreamEntry[MaxReceivers];

        // ---- MiniTiouner default tuner settings (as the Windows MiniTiouner settings)
        /// <summary>Apply these at every connect (true, as Windows), or keep the last used values (false).</summary>
        public bool UsbUseDefaults { get; set; } = true;
        public long[] UsbDefaultLoKHz { get; set; } = { 9750000, 9750000 };
        /// <summary>0 = both tuners on A, 1 = RX A on A / RX B on B, 2 = RX A on B / RX B on A, 3 = both on B.</summary>
        public int UsbDefaultRfInput { get; set; } = 0;
        public int[] UsbDefaultLnbVolts { get; set; } = { 0, 0 };
        public long UsbDefaultFrequencyKHz { get; set; } = 10491500;
        public int UsbDefaultSymbolRate { get; set; } = 1500;

        // ---- optional second PicoTuner (Winter Hill mode): RX C and D
        public bool SecondPicoTuner { get; set; } = false;
        public string SecondHost { get; set; } = "";
        public int SecondBasePort { get; set; } = 10000;
        // PicoTuners start on base port 9900 at power-up: move the second one to SecondBasePort
        // automatically when both are heard on the same base port.
        public bool AutoMoveSecondBasePort { get; set; } = true;

        // ---- receivers 5-8 with the PicoTuners (up to 8, as the Windows 2.0.0): a third unit,
        //      0 none, 1 a BATC Winter Hill on the network (4 RX), 2 the SDR on this PC (1-4 RX).
        public const int MaxReceivers = 8;
        /// <summary>Auto Scan per receiver: 0 ALL, 1 WIDE (1 MS and above), 2 NARROW (500 kS and below).</summary>
        public int[] AutoScanBand { get; set; } = new int[MaxReceivers];
        /// <summary>ROTATE's period per receiver: 30, 60 or 120 s.</summary>
        public int[] RotateSeconds { get; set; } = new[] { 30, 30, 30, 30, 30, 30, 30, 30 };
        /// <summary>Tiles: clicking a receiver's header gives it the sound and mutes the others.</summary>
        public bool AudioFollowsPick { get; set; } = true;
        /// <summary>1-4 receivers: each receiver's info panel hidden for a bigger picture.</summary>
        public bool[] InfoHidden { get; set; } = new bool[MaxReceivers];
        /// <summary>Each receiver's channel scan list, and whether it scans when it connects.</summary>
        public ChannelScanSettings ChannelScan { get; set; } = new ChannelScanSettings();
        public int ThirdUnitKind { get; set; } = 0;
        public string ThirdUnitHost { get; set; } = "";
        public int ThirdUnitBasePort { get; set; } = 10100;
        public int ThirdUnitSdrReceivers { get; set; } = 4;
        /// <summary>The third unit is in use: PicoTuner receiver type with one chosen.</summary>
        [JsonIgnore] public bool ThirdUnit => ReceiverType == 0 && ThirdUnitKind != 0;
        [JsonIgnore] public int ThirdUnitReceivers => ThirdUnitKind == 1 ? 4 : Math.Max(1, Math.Min(4, ThirdUnitSdrReceivers));
        /// <summary>The SDR on this PC is receivers 5-8.</summary>
        [JsonIgnore] public bool ThirdUnitSdr => ThirdUnit && ThirdUnitKind == 2;

        /// <summary>Receivers on screen: 4 with a second PicoTuner, otherwise 1 or 2.</summary>
        [JsonIgnore]
        public int ActiveReceivers
        {
            get
            {
                int n = StreamMode ? StreamWindows
                      : UsbMode ? Math.Max(1, Math.Min(2, UsbDetectedReceivers))
                      : SdrMode ? Enumerable.Range(0, 1 + MoreSdrsInUse.Length).Sum(SdrUnitReceivers)
                      : ThirdUnit ? (DualPico ? 4 : 2) + ThirdUnitReceivers
                      : WinterHillMode || DualPico || CombinedMode ? 4 : Receivers;
                return ReceiverLimit > 0 ? Math.Min(n, ReceiverLimit) : n;
            }
        }

        /// <summary>
        /// Windows on screen: the receivers, plus any extra stream windows (a 1- or 2-receiver
        /// tuner with streams beside it, e.g. RX A/B live and RX C/D streams).
        /// </summary>
        [JsonIgnore]
        public int ScreenWindows
        {
            get
            {
                int n = ActiveReceivers;
                if (StreamMode || ReceiverLimit > 0) return n;
                int extra = Math.Max(0, Math.Min(2, StreamExtraWindows));
                if (extra == 0 || n >= 4) return n > 4 ? MaxReceivers : n;   // 5-8 receivers: the 4 x 2 tiles
                return n + extra >= 3 ? 4 : n + extra;    // 3 windows would not tile: 2 x 2 instead
            }
        }

        /// <summary>A window that plays a network stream rather than the tuner.</summary>
        public bool IsStreamWindow(int rx)
        {
            if (StreamMode) return true;
            if (rx >= ActiveReceivers) return true;
            return StreamOverride != null && rx >= 0 && rx < StreamOverride.Length && StreamOverride[rx];
        }

        /// <summary>
        /// Use only the first N receivers (not saved). The network side of USB + network uses
        /// receivers 1 and 2 only, so a BATC WinterHill's RX 3 / 4 are left alone.
        /// </summary>
        [JsonIgnore]
        public int ReceiverLimit { get; set; } = 0;

        /// <summary>RF input (0 = A, 1 = B) for a receiver from the default RF input choice.</summary>
        public int DefaultRfPort(int rx)
        {
            switch (UsbDefaultRfInput)
            {
                case 1: return rx == 0 ? 0 : 1;
                case 2: return rx == 0 ? 1 : 0;
                case 3: return 1;
                default: return 0;
            }
        }

        /// <summary>Connect with the MiniTiouner defaults: start frequency / SR, LO, RF inputs and LNB supplies.</summary>
        public void ApplyUsbDefaults()
        {
            for (int rx = 0; rx < 2; rx++)
            {
                FrequencyKHz[rx] = UsbDefaultFrequencyKHz;
                SymbolRate[rx] = UsbDefaultSymbolRate;
                OffsetKHz[rx] = UsbDefaultLoKHz[rx];
                RfPort[rx] = DefaultRfPort(rx);
                LnbVoltage[rx] = UsbDefaultLnbVolts[rx];
            }
        }

        /// <summary>A second unit needs a base port at least 100 away (its ports run base .. base+44).</summary>
        public static bool BasePortsCompatible(int first, int second) { return Math.Abs(first - second) >= 100; }

        // ---- per receiver (index 0 = RX A)
        public long[] FrequencyKHz { get; set; } = Enumerable.Repeat(10491500L, MaxReceivers).ToArray();
        public int[] SymbolRate { get; set; } = Enumerable.Repeat(1500, MaxReceivers).ToArray();
        public long[] OffsetKHz { get; set; } = Enumerable.Repeat(9750000L, MaxReceivers).ToArray();
        public int[] RfPort { get; set; } = new int[MaxReceivers];          // 0 = A (top), 1 = B
        public int[] Volume { get; set; } = Enumerable.Repeat(70, MaxReceivers).ToArray();
        public bool[] Muted { get; set; } = new bool[MaxReceivers];
        /// <summary>Pop-out video windows: "x,y,width,height" per receiver ("" = not yet placed).</summary>
        public string[] PopOutBounds { get; set; } = Enumerable.Repeat("", MaxReceivers).ToArray();

        // ---- LNB supply per input (0 = off, 13 = vertical, 18 = horizontal); C/D = second PicoTuner
        public int[] LnbVoltage { get; set; } = new int[MaxReceivers];

        // ---- app
        /// <summary>"VLC", "MPV" or "FFmpeg".</summary>
        public string Player { get; set; } = "VLC";
        /// <summary>Restore each receiver's mute state when OpenTuner starts.</summary>
        public bool RememberMute { get; set; } = true;
        /// <summary>Full screen: show the "Exit full screen (Esc / F11)" bar above the video.</summary>
        public bool ShowFullScreenBar { get; set; } = true;
        /// <summary>Draw the window without OpenGL (restart needed): for drivers that flicker or lose parts of the window.</summary>
        public bool SoftwareRendering { get; set; } = false;
        public bool ShowSpectrum { get; set; } = true;
        public bool AutoConnect { get; set; } = false;
        /// <summary>Look for a newer Linux build on GitHub at start-up (and every 6 hours).</summary>
        public bool CheckUpdates { get; set; } = true;

        // ---- BATC wideband chat
        public const string OldDefaultSigReport = "SigReport: {SN}/{SP} - {DBM} - ({MER}) - {SR} - {FREQ}";
        public const string DefaultSigReport = "SigReport: {SN}/{SP} - {DBM} - ({MER}) - {MODCOD} - {CODEC} - {SR} - {FREQ} - TS err: {TSERR}";
        public string ChatNick { get; set; } = "";
        // Chat channel: blank = the QO-100 wideband chat; else a BATC stream's chat room (its stream name).
        public string ChatRoom { get; set; } = "";
        public string ChatRoomTitle { get; set; } = "";
        /// <summary>The receiver type in use before the stream browser switched to Network streams (-1 = none).</summary>
        public int TunerReceiverType { get; set; } = -1;
        public bool ChatAutoLogin { get; set; } = true;
        public bool ChatStayOnTop { get; set; } = false;
        public string ChatDish { get; set; } = "";
        public string ChatSigReport { get; set; } = DefaultSigReport;
        /// <summary>Leave messages with a signal report ("SigReport:") out of the chat.</summary>
        public bool ChatHideReports { get; set; } = false;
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
        internal void Normalise()
        {
            if (ChannelScan == null) ChannelScan = new ChannelScanSettings();
            ChannelScan.Fit();
            FrequencyKHz = Fit(FrequencyKHz, MaxReceivers, 10491500L);
            SymbolRate = Fit(SymbolRate, MaxReceivers, 1500);
            // New receivers (E-H after an upgrade) take RX A's LNB offset, not 9750000: with a
            // calibrated LO the default put them hundreds of kHz off frequency.
            OffsetKHz = Fit(OffsetKHz, MaxReceivers, OffsetKHz != null && OffsetKHz.Length > 0 && OffsetKHz[0] > 0 ? OffsetKHz[0] : 9750000L);
            RfPort = Fit(RfPort, MaxReceivers, 0);
            Volume = Fit(Volume, MaxReceivers, 70);
            Muted = Fit(Muted, MaxReceivers, false);
            PopOutBounds = Fit(PopOutBounds, MaxReceivers, "");
            LnbVoltage = Fit(LnbVoltage, MaxReceivers, 0);
            if (SecondHost == null) SecondHost = "";
            if (ChatNick == null) ChatNick = "";
            UsbDefaultLoKHz = Fit(UsbDefaultLoKHz, 2, 9750000L);
            UsbDefaultLnbVolts = Fit(UsbDefaultLnbVolts, 2, 0);
            if (ReceiverType < 0 || ReceiverType > 5) ReceiverType = 0;
            if (SdrDevice < 0 || SdrDevice > 4) SdrDevice = 1;
            UdpOutHost = Fit(UdpOutHost, MaxReceivers, "127.0.0.1");
            UdpOutPort = Fit(UdpOutPort, MaxReceivers, 0);   // new ones: 5000 + i below
            for (int i = 0; i < MaxReceivers; i++)
            {
                if (string.IsNullOrWhiteSpace(UdpOutHost[i])) UdpOutHost[i] = "127.0.0.1";
                if (UdpOutPort[i] < 1 || UdpOutPort[i] > 65535) UdpOutPort[i] = 5000 + i;
            }
            if (SdrReceivers < 1 || SdrReceivers > 4) SdrReceivers = 2;
            if (SdrRollOff < 0 || SdrRollOff > 2) SdrRollOff = 0;
            SdrDeviceIndex = Math.Max(0, Math.Min(3, SdrDeviceIndex));
            SdrMoreEnabled = Fit(SdrMoreEnabled, MoreSdrs, false);
            SdrMoreDevice = Fit(SdrMoreDevice, MoreSdrs, 0);
            SdrMoreIndex = Fit(SdrMoreIndex, MoreSdrs, 0);
            SdrMoreReceivers = Fit(SdrMoreReceivers, MoreSdrs, 1);
            SdrMoreGain = Fit(SdrMoreGain, MoreSdrs, -1.0);
            for (int i = 0; i < MoreSdrs; i++)
            {
                SdrMoreDevice[i] = Math.Max(0, Math.Min(4, SdrMoreDevice[i]));
                SdrMoreIndex[i] = Math.Max(0, Math.Min(3, SdrMoreIndex[i]));
                SdrMoreReceivers[i] = Math.Max(1, Math.Min(4, SdrMoreReceivers[i]));
            }
            if (SdrBasePort > 65000 - 100 * MoreSdrs) SdrBasePort = 9900;
            if (StreamWindows != 1 && StreamWindows != 2 && StreamWindows != 8) StreamWindows = 4;
            StreamOverride = Fit(StreamOverride, MaxReceivers, false);
            StreamExtraWindows = Math.Max(0, Math.Min(2, StreamExtraWindows));
            StreamCachingMs = Math.Max(200, Math.Min(20000, StreamCachingMs));
            StreamReconnectSeconds = Math.Max(3, Math.Min(300, StreamReconnectSeconds));
            if (StreamFavourites == null) StreamFavourites = new List<string>();
            if (StreamRecent == null) StreamRecent = new List<StreamEntry>();
            StreamAssigned = Fit(StreamAssigned, MaxReceivers, null);
            AutoScanBand = Fit(AutoScanBand, MaxReceivers, 0);
            RotateSeconds = Fit(RotateSeconds, MaxReceivers, 30);
            for (int i = 0; i < RotateSeconds.Length; i++) if (RotateSeconds[i] != 60 && RotateSeconds[i] != 120) RotateSeconds[i] = 30;
            InfoHidden = Fit(InfoHidden, MaxReceivers, false);
            for (int i = 0; i < AutoScanBand.Length; i++) if (AutoScanBand[i] < 0 || AutoScanBand[i] > 2) AutoScanBand[i] = 0;
            if (ThirdUnitKind < 0 || ThirdUnitKind > 2) ThirdUnitKind = 0;
            if (ThirdUnitHost == null) ThirdUnitHost = "";
            if (ThirdUnitBasePort < 1024 || ThirdUnitBasePort > 65000) ThirdUnitBasePort = 10100;
            if (ThirdUnitSdrReceivers < 1 || ThirdUnitSdrReceivers > 4) ThirdUnitSdrReceivers = 4;
            if (string.IsNullOrWhiteSpace(StreamGroup)) StreamGroup = "All";
            if (CombinedNetType < 0 || CombinedNetType > 2) CombinedNetType = 0;
            if (WinterHillHost == null) WinterHillHost = "";
            if (WinterHillBasePort < 1024 || WinterHillBasePort > 65000) WinterHillBasePort = 9900;
            if (UsbInterface < 0 || UsbInterface > 2) UsbInterface = 0;
            if (UsbDefaultRfInput < 0 || UsbDefaultRfInput > 3) UsbDefaultRfInput = 0;
            if (UsbDefaultFrequencyKHz <= 0) UsbDefaultFrequencyKHz = 10491500;
            if (UsbDefaultSymbolRate <= 0) UsbDefaultSymbolRate = 1500;
            if (ChatDish == null) ChatDish = "";
            if (string.IsNullOrWhiteSpace(ChatSigReport) || ChatSigReport.Trim() == OldDefaultSigReport) ChatSigReport = DefaultSigReport;
            if (ChatFontSize < 8 || ChatFontSize > 30) ChatFontSize = 12;
            if (ChatWidth < 900 || ChatWidth == 1060) ChatWidth = 1120;   // 0.1.8 default, too narrow for the one-line header
            if (SecondBasePort < 1024 || SecondBasePort > 65000) SecondBasePort = 10000;
            if (SecondPicoTuner) Receivers = 2;
            if (Receivers != 1 && Receivers != 2) Receivers = 2;
            if (BasePort < 1024 || BasePort > 65000) BasePort = 9900;
            if (Player != "VLC" && Player != "MPV" && Player != "FFmpeg") Player = "VLC";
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
