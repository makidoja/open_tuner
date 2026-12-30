using System;
using System.Net;
using System.Text;
using System.Net.Sockets;
using Serilog;
using opentuner.Utilities;

namespace opentuner.MediaSources.WinterHill
{
    public partial class WinterHillSource
    {
        UdpClient WH_Client = new UdpClient();

        UDPClient longmynd_status;
        private UDPClient[] winterHillStatusClients;
        private string runtimeUdpHost = "";

        // --- WH status diagnostics (read-only, logging only) ---
        // Purpose: discover exactly which $n status codes the PicoTuneWH /
        // WinterHill firmware sends, so we can see whether any useful data
        // (LNA gain, AGC, I/Q power, BCH/LDPC errors, constellation) is
        // already present but ignored by the parser below.
        // Logs the first few raw packets per status port, then each
        // unhandled code once per session with a sample value.
        private const int WhRawPacketLogLimit = 3;
        private readonly int[] whRawPacketsLogged = new int[2];
        private readonly System.Collections.Generic.HashSet<string> whUnknownCodesLogged =
            new System.Collections.Generic.HashSet<string>();
        private readonly object whDiagLock = new object();

        private void LogWhRawStatusPacket(int unit, string data)
        {
            if (unit < 0 || unit >= whRawPacketsLogged.Length) return;
            lock (whDiagLock)
            {
                if (whRawPacketsLogged[unit] >= WhRawPacketLogLimit) return;
                whRawPacketsLogged[unit]++;
                Log.Information("WH status diag: raw packet {N}/{Limit} unit {Unit}:\n{Raw}",
                    whRawPacketsLogged[unit], WhRawPacketLogLimit, unit + 1,
                    data.Replace("\r", "").TrimEnd('\n'));
            }
        }

        // Also log the first packets after each receiver locks, so the locked
        // field values ($12 MER, $13/$14 names, $30 D, $32) are captured.
        private const int WhLockedPacketLogLimit = 2;
        private readonly int[] whLockedPacketsLogged = new int[5];

        private void LogWhLockedStatusPacket(int receiver, string data)
        {
            if (receiver < 1 || receiver >= whLockedPacketsLogged.Length) return;
            lock (whDiagLock)
            {
                if (whLockedPacketsLogged[receiver] >= WhLockedPacketLogLimit) return;
                whLockedPacketsLogged[receiver]++;
                Log.Information("WH status diag: locked packet {N}/{Limit} RX{Rx}:\n{Raw}",
                    whLockedPacketsLogged[receiver], WhLockedPacketLogLimit, receiver,
                    data.Replace("\r", "").TrimEnd('\n', '\0', ' '));
            }
        }

        private bool enhancedStatusLogged;

        // Feeds the full Signal tab (LEDs from DSTATUS, carrier/timing levels,
        // RF power, constellation) when the firmware sends the enhanced
        // fields. Older firmware does not send them, and the IP-mode panel
        // from UpdateIpStatus is used instead.
        private void PublishEnhancedMeters(int tuner, ReceiverMessage rx, string dstatusText, string ldiText,
            string tmgText, string agc1Text, string agc2Text, string constI, string constQ)
        {
            int dstatus, ldi, tmg, agc1, agc2;
            if (!int.TryParse(dstatusText, out dstatus) || !int.TryParse(ldiText, out ldi) ||
                !int.TryParse(tmgText, out tmg) || !int.TryParse(agc1Text, out agc1))
                return;
            if (!int.TryParse(agc2Text, out agc2)) agc2 = 0;

            if (!enhancedStatusLogged)
            {
                enhancedStatusLogged = true;
                Log.Information("PicoTuneWH enhanced status detected: full Signal tab meters enabled over IP");
            }

            bool locked = rx.scanstate == 2 || rx.scanstate == 3;
            double mer;
            int merTenths = locked && double.TryParse(rx.mer, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out mer) ? (int)Math.Round(mer * 10) : 0;
            short rfDbm = opentuner.NimThread.get_rf_level((ushort)Math.Max(0, Math.Min(65535, agc1)),
                (ushort)Math.Max(0, Math.Min(65535, agc2)));
            rx.rf_level = rfDbm;

            ModernTunerDiagnostics.UpdateDemodStatus(tuner, (byte)Math.Max(0, Math.Min(255, rx.scanstate)));
            ModernTunerDiagnostics.UpdateConstellation(tuner, locked ? ParseConstellation(constI, constQ) : null);
            ModernTunerDiagnostics.UpdateSignalMeters(tuner, (byte)(dstatus & 0xFF), ldi, tmg, rfDbm, merTenths);
        }

        // $7 / $8: 16 hex bytes each (I and Q), e.g. "0AF3...".
        private static byte[,] ParseConstellation(string i, string q)
        {
            if (string.IsNullOrEmpty(i) || string.IsNullOrEmpty(q)) return null;
            i = i.Trim(); q = q.Trim();
            int n = Math.Min(i.Length, q.Length) / 2;
            if (n == 0) return null;
            byte[,] points = new byte[n, 2];
            for (int k = 0; k < n; k++)
            {
                byte bi, bq;
                if (!byte.TryParse(i.Substring(k * 2, 2), System.Globalization.NumberStyles.HexNumber, null, out bi) ||
                    !byte.TryParse(q.Substring(k * 2, 2), System.Globalization.NumberStyles.HexNumber, null, out bq))
                    return null;
                points[k, 0] = bi;
                points[k, 1] = bq;
            }
            return points;
        }

        private void LogWhUnknownStatusCode(int receiver, string[] dt)
        {
            if (dt == null || dt.Length == 0) return;
            string code = dt[0].Trim('\0', ' ', '\t');
            if (code.Length == 0) return;
            lock (whDiagLock)
            {
                if (!whUnknownCodesLogged.Add(code)) return;
            }
            string value = dt.Length > 1 ? string.Join(",", dt, 1, dt.Length - 1) : "";
            Log.Information("WH status diag: unhandled code {Code} (RX{Rx}) sample value '{Value}'",
                code, receiver, value);
        }

        private bool DualPicoEnabled
        {
            get { return _settings != null && _settings.DefaultInterface == 2 &&
                _settings.SecondPicoTunerEnabled; }
        }

        private int GetPicoBasePort(int receiver)
        {
            return MultiUnit ? UnitFor(receiver).BasePort : UdpBasePortSetting;
        }

        private int GetPicoLocalReceiver(int receiver)
        {
            return MultiUnit ? receiver - UnitFor(receiver).First : receiver;
        }

        private string GetRuntimeUdpHost(int receiver = 0)
        {
            if (MultiUnit)
                return UnitFor(receiver).Host;
            if (!string.IsNullOrWhiteSpace(runtimeUdpHost))
                return runtimeUdpHost;
            return UdpHostSetting;
        }

        private volatile bool _udpListening;

        // The receiver is on this PC (an SDR receiver): only listen to this PC.
        private bool ReceiverOnThisPc
        {
            get
            {
                if (MultiUnit || DualPicoEnabled || _settings == null) return false;
                string h = (UdpHostSetting ?? "").Trim();
                if (h.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
                IPAddress a;
                return IPAddress.TryParse(h, out a) && IPAddress.IsLoopback(a);
            }
        }

        public void ConnectWinterHillUDP(int port)
        {
            runtimeUdpHost = UdpHostSetting;
            _udpListening = true;

            // Each PicoTuner sends two receiver status sections on its own
            // base+1 port. Keep their local IDs separate, then map into
            // global RX A/B (unit 1) and C/D (unit 2).
            if (MultiUnit)
            {
                // One status listener per unit, on its base+1 (the listener's ID is the unit).
                winterHillStatusClients = new UDPClient[_units.Count];
                foreach (var u in _units)
                {
                    UDPClient listener = new UDPClient(u.BasePort + 1, u.Index);
                    listener.LoopbackOnly = u.Local;
                    listener.DataReceived += Longmynd_status_DataReceived;
                    listener.ConnectionStatusChanged += Longmynd_status_ConnectionStatusChanged;
                    winterHillStatusClients[u.Index] = listener;
                    listener.Connect();
                    Log.Information("{Unit} status listening on UDP {Port}", u.Name, u.BasePort + 1);
                }
            }
            else
            {
                // BATC WinterHill BIP+01 carries extended status for all RX.
                longmynd_status = new UDPClient(port);
                longmynd_status.LoopbackOnly = ReceiverOnThisPc;
                if (longmynd_status.LoopbackOnly)
                    Log.Information("WinterHill status: receiver is on this PC, packets from the network are ignored");
                longmynd_status.DataReceived += Longmynd_status_DataReceived;
                longmynd_status.ConnectionStatusChanged += Longmynd_status_ConnectionStatusChanged;
                longmynd_status.Connect();
                Log.Information("WinterHill status: listening on UDP {Port}", port);
            }
        }

        private void Longmynd_status_ConnectionStatusChanged(object sender, bool connection_status)
        {
            if (connection_status)
            {
                Log.Information("UDP Status Port Connected");
            }
            else
                Log.Warning("UDP Status Port Disconnected");
        }

        public void DisconnectWinterHillUDP()
        {
            _udpListening = false;
            System.Threading.Interlocked.Exchange(ref lastPicoStatusTicks, 0);
            longmynd_status?.Close();
            longmynd_status = null;
            if (winterHillStatusClients != null)
            {
                foreach (var client in winterHillStatusClients)
                    client?.Close();
                winterHillStatusClients = null;
            }
        }

        private void Longmynd_status_DataReceived(object sender, byte[] e)
        {
            // Learn the actual PicoTuner address from the sender of valid live status
            // packets. This avoids sending tune commands to a stale address or to the
            // Windows PC's own LAN address. Reception can still work in that situation
            // because status/TS arrive inbound, while control commands silently go nowhere.
            UDPClient statusClient = sender as UDPClient;
            if (!MultiUnit && statusClient != null &&
                !string.IsNullOrWhiteSpace(statusClient.LastRemoteAddress))
            {
                string detectedHost = statusClient.LastRemoteAddress;
                if (!string.Equals(runtimeUdpHost, detectedHost, StringComparison.OrdinalIgnoreCase))
                {
                    Log.Information("PicoTuner UDP control host learned from status packets: " + detectedHost +
                                    " (configured: " + _settings.WinterHillUdpHost + ")");
                    runtimeUdpHost = detectedHost;
                }
            }

            if (e == null || e.Length == 0) return;
            try
            {
            var data = Encoding.ASCII.GetString(e);

            int sourceUnit = MultiUnit && statusClient != null ? statusClient.getID() : 0;
            WhUnit statusUnit = MultiUnit && sourceUnit >= 0 && sourceUnit < _units.Count ? _units[sourceUnit] : null;
            if (MultiUnit)
            {
                if (statusClient == null || statusUnit == null)
                    return;
                // The local destination UDP port identifies the device.
                // PicoTuner firmware can report a different source address
                // when network interfaces, DHCP or NAT are involved. A strict
                // equality check here silently discarded every RX C/D packet.
                // Keep distinct local ports and receiver ID ranges as the
                // routing boundary; log any sender-IP discrepancy for diagnosis.
                string expectedHost = statusUnit.Host;
                if (!string.IsNullOrWhiteSpace(statusClient.LastRemoteAddress) &&
                    !string.Equals(statusClient.LastRemoteAddress, expectedHost,
                    StringComparison.OrdinalIgnoreCase))
                {
                    Log.Debug("{Unit} status received from {Sender}, configured IP {Configured}; mapping by local UDP port and RX ID",
                        statusUnit.Name, statusClient.LastRemoteAddress, expectedHost);
                }
            }
            int udp_base_port = statusUnit != null ? statusUnit.BasePort : UdpBasePortSetting;

            LogWhRawStatusPacket(sourceUnit, data);

            string[] status_strings = data.Split('\n');

            monitorMessage mm = new monitorMessage();
            mm.type = "RX";
            mm.timestamp = 0;
            int receiverCount = MultiUnit ? ts_devices : _settings.DefaultInterface == 3 ? 4 :
                _settings.DefaultInterface == 4 ? SdrReceiverCount : 2;
            mm.rx = new ReceiverMessage[receiverCount + 1];
            for (int i = 0; i < mm.rx.Length; i++)
            {
                mm.rx[i] = new ReceiverMessage();
                mm.rx[i].rx = 99;
            }

            // Extra WinterHill fields for the Signal tab (null = not in packet).
            string[] whFrame = new string[receiverCount + 1];
            string[] whPilots = new string[receiverCount + 1];
            string[] whLnb = new string[receiverCount + 1];
            // PicoTuneWH enhanced status (ptwh0v3e-m1 and later): raw demod
            // values, so the Signal tab can show the same meters as USB.
            string[] whDstatus = new string[receiverCount + 1];
            string[] whLdi = new string[receiverCount + 1];
            string[] whTmg = new string[receiverCount + 1];
            string[] whAgc1 = new string[receiverCount + 1];
            string[] whAgc2 = new string[receiverCount + 1];
            string[] whConstI = new string[receiverCount + 1];
            string[] whConstQ = new string[receiverCount + 1];
            // The SDR on this PC: RF power (about dBm), SR lock (%), C/N (dB) for the Signal tab.
            string[] sdrRf = new string[receiverCount + 1];
            string[] sdrSr = new string[receiverCount + 1];
            string[] sdrCn = new string[receiverCount + 1];

            // Multiple $0 receiver sections can arrive in ONE packet.
            // No assumptions about receiver identity based on UDP port.
            int receiver = 0;
            bool receiverIdentified = false;

            for (int c = 0; c < status_strings.Length; c++)
            {
                string[] dt = status_strings[c].Trim().Split(',');
                if (dt.Length == 0)
                    continue;

                if (dt[0] != "$0" && receiver == 0)
                    continue;
                switch (dt[0])
                {
                    case "$0":
                        if (dt.Length < 2) break;
                        int receiver_num = udp_base_port % 100;
                        int reportedReceiver;
                        if (!int.TryParse(dt[1].Trim(), out reportedReceiver))
                        {
                            Log.Warning("Ignoring malformed WinterHill receiver ID: '{Id}'", dt[1]);
                            receiver = 0;
                            break;
                        }
                        int localReceiver = reportedReceiver - receiver_num;
                        receiver = statusUnit != null ? statusUnit.First + localReceiver : localReceiver;
                        if (localReceiver < 1 || (statusUnit != null && localReceiver > statusUnit.Count) ||
                            receiver < 1 || receiver > receiverCount)
                        {
                            Log.Warning("WinterHill status rejected: reported RX={Reported}, base={Base}, decoded={Decoded}, expected 1..{Count}",
                                reportedReceiver, receiver_num, receiver, receiverCount);
                            receiver = 0;
                            break;
                        }
                        receiverIdentified = true;
                        mm.rx[receiver].rx = receiver;
                        if (statusUnit != null && statusUnit.Index > 0)
                            Log.Debug("{Unit} status mapped local RX{Local} to OpenTuner RX{Global}",
                                statusUnit.Name, localReceiver, receiver);
                        // Some firmware sends status in partial batches. Do not
                        // treat an omitted $1 demod state as a loss of lock.
                        mm.rx[receiver].scanstate = demodstate[receiver - 1];
                        break;

                    case "$1":
                        if (dt.Length < 2) break;

                        // PicoTuner/WinterHill firmware variants have used several labels
                        // for DVB-S and DVB-S2 over time. Normalise the text and accept
                        // descriptive suffixes (for example "DVB-S QPSK" or "DVB-S1 LOCK")
                        // rather than requiring one exact literal string.
                        string demodState = (dt[1] ?? "").Trim().ToUpperInvariant();
                        string compactState = demodState.Replace("_", "-").Replace(" ", "");

                        if (compactState.StartsWith("DVB-S2") || compactState.StartsWith("DVBS2"))
                        {
                            mm.rx[receiver].scanstate = 2;
                        }
                        else if (compactState.StartsWith("DVB-S1") ||
                                 compactState.StartsWith("DVBS1") ||
                                 compactState.StartsWith("DVB-S") ||
                                 compactState.StartsWith("DVBS"))
                        {
                            mm.rx[receiver].scanstate = 3;
                        }
                        else if (compactState == "HEADER")
                        {
                            mm.rx[receiver].scanstate = 1;
                        }
                        else if (compactState == "SEARCH" || compactState == "SEARCHING" || compactState == "LOST")
                        {
                            mm.rx[receiver].scanstate = 0;
                        }
                        else
                        {
                            Log.Warning("WH: Don't know how to decode demod state: '" + dt[1] + "'");
                            mm.rx[receiver].scanstate = 1;
                        }
                        break;

                    case "$6": if (dt.Length > 1) mm.rx[receiver].frequency = dt[1]; break;
                    case "$9": if (dt.Length > 1) mm.rx[receiver].symbol_rate = dt[1]; break;
                    case "$12": if (dt.Length > 1) mm.rx[receiver].mer = dt[1]; break;
                    case "$13": if (dt.Length > 1) mm.rx[receiver].service_name = dt[1]; break;
                    case "$14": if (dt.Length > 1) mm.rx[receiver].service_provider_name = dt[1]; break;
                    case "$15": if (dt.Length > 1) mm.rx[receiver].null_percentage = dt[1]; break;
                    case "$18": if (dt.Length > 1) mm.rx[receiver].modcod = dt[1]; break;
                    case "$30": if (dt.Length > 1) mm.rx[receiver].dbmargin = dt[1]; break;
                    case "$33":
                        if (dt.Length > 1)
                            mm.rx[receiver].rfport = dt[1].Trim() == "TOP" ? 0 : 1;
                        break;
                    case "$19": if (dt.Length > 1) whFrame[receiver] = dt[1]; break;
                    case "$20": if (dt.Length > 1) whPilots[receiver] = dt[1]; break;
                    case "$31": if (dt.Length > 1) mm.rx[receiver].video_type = dt[1]; break;
                    case "$34": if (dt.Length > 1) mm.rx[receiver].audio_type = dt[1]; break;
                    case "$86": if (dt.Length > 1) whLnb[receiver] = dt[1]; break;
                    case "$7": if (dt.Length > 1) whConstI[receiver] = dt[1]; break;
                    case "$8": if (dt.Length > 1) whConstQ[receiver] = dt[1]; break;
                    case "$40": if (dt.Length > 1) whDstatus[receiver] = dt[1]; break;
                    case "$41": if (dt.Length > 1) whLdi[receiver] = dt[1]; break;
                    case "$42": if (dt.Length > 1) whTmg[receiver] = dt[1]; break;
                    case "$43": if (dt.Length > 1) whAgc1[receiver] = dt[1]; break;
                    case "$44": if (dt.Length > 1) whAgc2[receiver] = dt[1]; break;
                    case "$11": if (dt.Length > 1) mm.rx[receiver].ber = dt[1]; break;
                    case "$21": if (dt.Length > 1) mm.rx[receiver].ldpc_errors = dt[1]; break;
                    case "$45": if (dt.Length > 1) mm.rx[receiver].carrier_offset = dt[1]; break;
                    // Enhanced fields not used yet: power I/Q, BCH counts.
                    case "$46": if (dt.Length > 1) sdrRf[receiver] = dt[1]; break;
                    case "$47": if (dt.Length > 1) sdrSr[receiver] = dt[1]; break;
                    case "$48": if (dt.Length > 1) sdrCn[receiver] = dt[1]; break;
                    case "$4": case "$5": case "$22": case "$23": break;
                    case "$92":
                        if (dt.Length > 1)
                        {
                            string[] ts_data = dt[1].Split(':');
                            if (ts_data.Length > 1)
                            {
                                mm.rx[receiver].ts_addr = ts_data[0];
                                mm.rx[receiver].ts_port = ts_data[1];
                            }
                        }
                        break;
                    default:
                        LogWhUnknownStatusCode(receiver, dt);
                        break;
                }
            }

            // Deliver all identified receivers from the batch. Earlier
            // code only marked the last receiver, discarding RX2/RX4.
            if (!receiverIdentified) return;
            for (int id = 1; id <= receiverCount; id++)
            {
                ReceiverMessage rx = mm.rx[id];
                if (rx.rx == 99) continue;
                if (rx.service_name == null) rx.service_name = "";
                if (rx.service_provider_name == null) rx.service_provider_name = "";
                if (rx.mer == null) rx.mer = "";
                if (rx.modcod == null) rx.modcod = "";
                if (rx.dbmargin == null) rx.dbmargin = "";
                if (rx.ts_port == null) rx.ts_port = "";
                if (rx.ts_addr == null) rx.ts_addr = "";

                // Feed the Signal tab. Only fields present in this packet are
                // passed; the others keep their last value.
                ModernTunerDiagnostics.UpdateIpStatus(id - 1, rx.scanstate,
                    rx.mer.Length > 0 ? rx.mer : null,
                    rx.dbmargin.Length > 0 ? rx.dbmargin : null,
                    rx.modcod.Length > 0 ? rx.modcod : null,
                    whFrame[id], whPilots[id], rx.video_type, rx.audio_type, whLnb[id]);
                if (rx.scanstate == 2 || rx.scanstate == 3)
                    LogWhLockedStatusPacket(id, data);

                PublishEnhancedMeters(id - 1, rx, whDstatus[id], whLdi[id], whTmg[id],
                    whAgc1[id], whAgc2[id], whConstI[id], whConstQ[id]);
                if (sdrRf[id] != null)
                    ModernTunerDiagnostics.UpdateIpSdrMeters(id - 1, sdrRf[id], sdrSr[id], sdrCn[id]);
            }
            UpdateInfo(mm);
            if (ModernIsPicoTunerEthernet || ModernIsStandardWinterHillUdp)
                System.Threading.Interlocked.Exchange(ref lastPicoStatusTicks, DateTime.UtcNow.Ticks);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Ignoring invalid PicoTuner UDP status packet during startup/reception");
            }
        }

        // Same remote RESET command and port calculation as WH Broadcast Listener.
        // RESET is not REBOOT: it resets the receiver without a power cycle.
        public bool ModernSendPicoReset()
        {
            if (!ModernIsPicoTunerEthernet) return false;
            IPAddress address;
            string host = GetRuntimeUdpHost();
            if (!IPAddress.TryParse(host, out address))
            {
                Log.Warning("PicoTuner reset skipped: invalid control host '{Host}'", host);
                return false;
            }

            int port = (_settings.WinterHillUdpBasePort / 100) * 100 + 20;
            try
            {
                byte[] command = Encoding.ASCII.GetBytes("[to@wh] reset=147");
                using (UdpClient client = new UdpClient())
                    client.Send(command, command.Length, new IPEndPoint(address, port));
                Log.Information("PicoTuner RESET sent to {Host}:{Port}", host, port);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "PicoTuner RESET failed");
                return false;
            }
        }

        public void UDPSetVoltage(int plug, uint voltage)
        {
            if (plug < 0 || plug > 3 || (plug >= 2 && !DualPicoEnabled) ||
                (voltage != 0 && voltage != 13 && voltage != 18))
                return;

            int device = plug / 2;
            int localPlug = plug % 2;
            int physicalBase = device == 1 ?
                _settings.SecondPicoTunerUdpBasePort : UdpBasePortSetting;
            string controlHost = GetRuntimeUdpHost(device == 1 ? 2 : 0);
            IPAddress hostAddress;
            if (!IPAddress.TryParse(controlHost, out hostAddress))
            {
                Log.Warning("PicoTuner {Unit} UDP LNB command skipped: invalid host {Host}",
                    device + 1, controlHost);
                return;
            }

            // PicoTuner 2 uses the verified WinterHill control endpoint
            // base+20, while preserving PicoTuner 1's working base+21 path.
            int controlPort = physicalBase + (device == 1 ? 20 : 21);
            string vg = localPlug == 0 ? "vgx" : "vgy";
            string state = voltage == 0 ? "OFF" : voltage == 13 ? "LO" : "HI";
            string command = "[to@wh] " + vg + "=" + state;
            byte[] payload = Encoding.ASCII.GetBytes(command);

            try
            {
                WH_Client.Client.SendTo(payload,
                    new IPEndPoint(hostAddress, controlPort));
                Log.Information("PicoTuner {Unit} LNB {Output} {State}: {Host}:{Port}",
                    device + 1, localPlug == 0 ? "A" : "B",
                    state, controlHost, controlPort);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "PicoTuner {Unit} LNB control failed: {Host}:{Port}",
                    device + 1, controlHost, controlPort);
            }
        }

        public void UDPSetFrequency(int device, int freq, int sr)
        {
            int physicalDevice = GetPicoLocalReceiver(device);
            int physicalBase = GetPicoBasePort(device);
            // PicoTunerWH accepts [to@wh] WinterHill-format control commands
            // at base+20. Base+21/+22 are MiniTioune-format receiver ports.
            // Preserve the proven PicoTuner 1 path while fixing PicoTuner 2,
            // whose TS targets remain 0.0.0.0 after commands to 9821/9822.
            // (PicoTuner 2 takes its commands on base+20.)
            WhUnit cmdUnit = MultiUnit ? UnitFor(device) : null;
            int base_port = cmdUnit != null && cmdUnit.Pico && cmdUnit.Index == 1 ?
                physicalBase + 20 : physicalBase + 21 + physicalDevice;
            int receiver_num = (physicalBase % 100) + 1 + physicalDevice;
            string controlHost = GetRuntimeUdpHost(device);
            IPAddress hostAddress;
            if (!IPAddress.TryParse(controlHost, out hostAddress))
            {
                Log.Warning("PicoTuner UDP tuning command deferred: invalid/unresolved host '{Host}'", controlHost);
                return;
            }
            IPEndPoint WinterHill_end_point = new IPEndPoint(hostAddress, base_port);

            Log.Information("WinterHill tune RX{Receiver}: destination={Host}:{Port}, receiver ID={ReceiverId}, freq={Frequency}, SR={Rate}, RF={Rf}",
                device + 1, controlHost, base_port, receiver_num, freq, sr,
                _settings.RFPort[device] == 0 ? "A" : "B");

            try
            {
                VideoChangeCB?.Invoke(device + 1, false);
                playing[device] = false;
                demodstate[device] = -1;
            }
            catch { }

            string command = "[to@wh] rcv=" + receiver_num.ToString() +
                             ",freq=" + freq.ToString() +
                             ",offset=" + _current_offset[device].ToString() +
                             ",srate=" + sr.ToString() +
                             ",fplug=" + (_settings.RFPort[device] == 0 ? "A" : "B") + "\n";

            Log.Information(command);

            byte[] outStream = Encoding.ASCII.GetBytes(command);
            try
            {
                Log.Information("Setting WH UDP Frequency: " + freq.ToString() + " via " + controlHost + ":" + base_port.ToString());
                WH_Client.Client.SendTo(outStream, WinterHill_end_point);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Error sending PicoTuner UDP tune command to " + controlHost + ":" + base_port.ToString());
            }
        }
    }
}
