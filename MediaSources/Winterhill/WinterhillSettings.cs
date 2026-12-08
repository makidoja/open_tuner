namespace opentuner.MediaSources.WinterHill
{ 
    public class WinterHillSettings
    {
        // websocket
        public string WinterHillWSHost = "192.168.1.91";
        public int WinterHillWSPort = 8080;
        public int WinterHillWSUdpBasePort = 9900;

        public byte DefaultInterface = 1;

        public string WinterHillUdpHost = "192.168.1.91";
        public int WinterHillUdpBasePort = 9900;

        // Optional second device. Existing single-PicoTuner operation is unchanged.
        public bool SecondPicoTunerEnabled = false;
        public string SecondPicoTunerUdpHost = "";
        public int SecondPicoTunerUdpBasePort = 10000;
        // PicoTuners start on base port 9900 at power-up: at CONNECT, move PicoTuner 2 to its own
        // base port (SecondPicoTunerUdpBasePort, e.g. 10000) when both are on the same one.
        public bool AutoMoveSecondPicoBasePort = true;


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
