namespace opentuner.MediaSources.WinterHill
{ 
    public class WinterHillSettings
    {
        // websocket
        public string WinterHillWSHost = "192.168.1.91";
        public int WinterHillWSPort = 8080;
        public int WinterHillWSUdpBasePort = 9900;

        public byte DefaultInterface = 1;

        // The address and base port in use (PicoTuner Ethernet or BATC Winter Hill UDP: whichever is selected).
        public string WinterHillUdpHost = "192.168.1.91";
        public int WinterHillUdpBasePort = 9900;

        // Each type's own address and port, kept when switching between them (a PicoTuner for the
        // repeater, a Winter Hill for the satellite): empty / 0 = not set yet.
        public string SavedPicoTunerUdpHost = "";
        public int SavedPicoTunerUdpBasePort = 0;
        public string SavedWinterHillUdpHost = "";
        public int SavedWinterHillUdpBasePort = 0;

        // The address in use, kept as that type's own.
        public void StoreUdpProfile(int iface)
        {
            if (iface == 2) { SavedPicoTunerUdpHost = WinterHillUdpHost; SavedPicoTunerUdpBasePort = WinterHillUdpBasePort; }
            if (iface == 3) { SavedWinterHillUdpHost = WinterHillUdpHost; SavedWinterHillUdpBasePort = WinterHillUdpBasePort; }
        }

        // Another receiver type: its own address and port come back (if it has them yet).
        public void SwitchInterface(byte iface)
        {
            StoreUdpProfile(DefaultInterface);
            DefaultInterface = iface;
            string host; int port;
            if (SavedUdpProfile(iface, out host, out port))
            {
                WinterHillUdpHost = host;
                WinterHillUdpBasePort = port;
            }
        }

        public bool SavedUdpProfile(int iface, out string host, out int port)
        {
            host = iface == 2 ? SavedPicoTunerUdpHost : iface == 3 ? SavedWinterHillUdpHost : "";
            port = iface == 2 ? SavedPicoTunerUdpBasePort : iface == 3 ? SavedWinterHillUdpBasePort : 0;
            return !string.IsNullOrWhiteSpace(host) && port > 0;
        }

        // Optional second device. Existing single-PicoTuner operation is unchanged.
        public bool SecondPicoTunerEnabled = false;
        public string SecondPicoTunerUdpHost = "";
        public int SecondPicoTunerUdpBasePort = 10000;
        // PicoTuners start on base port 9900 at power-up: at CONNECT, move PicoTuner 2 to its own
        // base port (SecondPicoTunerUdpBasePort, e.g. 10000) when both are on the same one.
        public bool AutoMoveSecondPicoBasePort = true;


        // A third unit for RX 5-8 with the PicoTuners (up to 8 receivers, after DH1RK's OpenReceiver):
        // 0 none, 1 a BATC Winter Hill on the network (4 RX), 2 the SDR on this PC (sdrwh, 1-4 RX).
        public int ThirdUnitKind = 0;
        public string ThirdUnitHost = "";
        public int ThirdUnitBasePort = 10100;
        public int ThirdUnitSdrReceivers = 4;
        // ThirdUnitKind 3: a Longmynd (1 RX) at ThirdUnitHost, its websocket port, and the UDP port
        // it sends the TS to on this PC.
        public int ThirdUnitLongmyndWsPort = 8080;
        public int ThirdUnitLongmyndTsPort = 1234;

        public const int MaxReceivers = 8;

        // Settings saved for 4 receivers: one per receiver for all 8 (copies of RX 1's).
        public void Normalize()
        {
            RFPort = Pad(RFPort, 0u);
            DefaultFrequency = Pad(DefaultFrequency, 10491500u);
            DefaultSR = Pad(DefaultSR, 1500u);
            DefaultOffset = Pad(DefaultOffset, 9750000u);
            DefaultVolume = Pad(DefaultVolume, 50u);
            DefaultMuted = Pad(DefaultMuted, true);
            SdrMoreEnabled = Fix(SdrMoreEnabled, false);
            SdrMoreRadio = Fix(SdrMoreRadio, "rtl");
            SdrMoreIndex = Fix(SdrMoreIndex, 0);
            SdrMoreReceivers = Fix(SdrMoreReceivers, 1);
            SdrMoreGainDb = Fix(SdrMoreGainDb, -1);
            SdrRadioIndex = System.Math.Max(0, System.Math.Min(3, SdrRadioIndex));
            for (int i = 0; i < MoreSdrs; i++)
            {
                SdrMoreIndex[i] = System.Math.Max(0, System.Math.Min(3, SdrMoreIndex[i]));
                SdrMoreReceivers[i] = System.Math.Max(1, System.Math.Min(4, SdrMoreReceivers[i]));
                if (SdrMoreRadio[i] == null) SdrMoreRadio[i] = "";
            }
        }

        private static T[] Fix<T>(T[] a, T fill)
        {
            var r = new T[MoreSdrs];
            for (int i = 0; i < r.Length; i++) r[i] = a != null && i < a.Length ? a[i] : fill;
            return r;
        }

        private static T[] Pad<T>(T[] a, T fill)
        {
            if (a != null && a.Length >= MaxReceivers) return a;
            var r = new T[MaxReceivers];
            for (int i = 0; i < r.Length; i++) r[i] = a != null && i < a.Length ? a[i] : (a != null && a.Length > 0 ? a[0] : fill);
            return r;
        }

        // SDR on this PC (DefaultInterface 4): sdrwh.exe turns one SDR into a Winter Hill on
        // 127.0.0.1, with OnAir's DVB-S/S2 receiver.
        public string SdrRadio = "sdrplay";     // sdrplay, rtl, pluto, hackrf, lime, airspy, or "" for the first found
        public int SdrGainDb = -1;              // -1: automatic
        public int SdrReceivers = 4;
        public int SdrBasePort = 9900;
        public int SdrRateKsps = 0;             // 0: the radio's default (10 MS/s SDRplay, 2.4 RTL-SDR, 6 others)
        public string SdrExePath = "";          // empty: sdr\sdrwh.exe in the program folder
        public int SdrRadioIndex = 0;           // which of that make (0 = the first found): two of the same make

        // More SDRs on this PC (up to 4 in all), each its own sdrwh on base + 100, + 200, + 300, so each
        // can sit on its own band (QO-100 on one, 70 cm on another). Their receivers follow SDR 1's.
        public const int MoreSdrs = 3;
        public bool[] SdrMoreEnabled = new bool[MoreSdrs];
        public string[] SdrMoreRadio = { "rtl", "rtl", "rtl" };
        public int[] SdrMoreIndex = { 0, 1, 2 };
        public int[] SdrMoreReceivers = { 1, 1, 1 };
        public int[] SdrMoreGainDb = { -1, -1, -1 };

        // Address of this PC that the receiver should send the TS to. Empty =
        // pick automatically (the address on the receiver's subnet).
        public string TsLocalIp = "";

        public uint[] RFPort = new uint[] { 0, 0, 0, 0 };

        
        // lnba1, lnbb1, lnba2, lnbb2
        public uint[] LNBVoltage = new uint[] { 0, 0 };
        // Device 2 LNB X/Y states, persisted separately from device 1.
        public uint[] SecondPicoTunerLNBVoltage = new uint[] { 0, 0 };

        public uint[] DefaultFrequency = new uint[] { 10491500, 10491500, 10491500, 10491500 };
        public uint[] DefaultSR = new uint[] { 1500, 1500, 1500, 1500 };
        public uint[] DefaultOffset = new uint[] { 9750000, 9750000, 9750000, 9750000 };
        public uint[] DefaultVolume = new uint[] { 50, 50, 50, 50 };
        public bool[] DefaultMuted = new bool[] { true, true, true, true };
    }
}
