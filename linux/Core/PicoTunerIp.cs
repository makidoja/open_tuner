using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace OpenTuner.Linux.Core
{
    /// <summary>Live state of one receiver, built up from WinterHill status packets.</summary>
    public sealed class ReceiverStatus
    {
        /// <summary>-1 unknown, 0 searching, 1 header found, 2 DVB-S2 lock, 3 DVB-S lock.</summary>
        public int ScanState = -1;
        public long FrequencyKHz;          // downlink, as reported ($6)
        public int SymbolRate;             // kS ($9)
        public string Mer = "";            // dB ($12)
        public string Margin = "";         // dB ($30)
        public string Service = "";        // $13
        public string Provider = "";       // $14
        public string NullPercent = "";    // $15
        public string Modcod = "";         // $18
        public string Frame = "";          // $19
        public string Pilots = "";         // $20
        public string VideoType = "";      // $31
        public string AudioType = "";      // $34
        public string Ber = "";            // $11
        public string LdpcErrors = "";     // $21
        public string CarrierOffset = "";  // $45
        public int RfPort = -1;            // $33: 0 top/A, 1 bottom/B
        public string TsAddress = "";      // $92 address part
        public string TsPort = "";         // $92 port part
        public string Lnb = "";            // $86

        // M0CKE PicoTuneWH enhanced status (absent on standard firmware / Winter Hill)
        public int Dstatus = -1;           // $40 STV0910 DSTATUS
        public int Ldi = 0;                // $41 carrier lock detector (signed 8-bit)
        public int Tmg = 0;                // $42 timing (SR) lock level
        public int Agc1 = -1;              // $43
        public int Agc2 = -1;              // $44
        public byte[,] Constellation;      // $7 / $8 (16 I/Q points)
        public DateTime UpdatedUtc;

        /// <summary>The firmware sends the lock-detector and AGC fields (full Signal tab).</summary>
        public bool Enhanced => Dstatus >= 0 && Agc1 >= 0;
        public bool CarrierLock => Enhanced ? (Dstatus & 0x80) != 0 : ScanState >= 1;
        public bool TimingLock => Enhanced ? ((Dstatus >> 5) & 0x03) >= 2 : ScanState >= 1;
        public bool FullLock => Enhanced ? (Dstatus & 0x08) != 0 : Locked;

        /// <summary>RF level in dBm from the AGC (same calibration as the MiniTiouner); NaN if not sent.</summary>
        public double RfDbm => Agc1 >= 0 ? RfLevel.FromAgc(Agc1, Math.Max(0, Agc2)) : double.NaN;

        public bool Locked => ScanState == 2 || ScanState == 3;

        public string StateText
        {
            get
            {
                switch (ScanState)
                {
                    case 0: return "Searching";
                    case 1: return "Found header";
                    case 2: return "DVB-S2";
                    case 3: return "DVB-S";
                    default: return "—";
                }
            }
        }

        public ReceiverStatus Clone() { return (ReceiverStatus)MemberwiseClone(); }
    }

    /// <summary>
    /// PicoTuner (PicoTuneWH firmware) or BATC WinterHill over IP.
    /// Ported from the Windows WinterHillSource UDP code (WinterhillUDP.cs),
    /// without any UI: it raises events and fills one <see cref="TsPipe"/>
    /// per receiver.
    ///
    /// Ports (base 9900 by default):
    ///   base+1        status text from the receiver ($0 receiver id, $1 state, ...)
    ///   base+21+rx    tune commands "[to@wh] rcv=..,freq=..,offset=..,srate=..,fplug=.."
    ///   base+21       LNB supply "[to@wh] vgx=OFF|LO|HI" (vgy for input B)
    ///   (base/100)*100+20  "[to@wh] reset=147"
    ///   base+41+rx    transport stream to this PC (sent to whoever last tuned)
    ///   9997          PicoTuner discovery broadcasts
    /// </summary>
    public sealed class PicoTunerIp : IDisposable
    {
        public event Action<int, ReceiverStatus> StatusChanged;
        public event Action<int, bool> LockChanged;
        public event Action<string> HostLearned;

        public readonly TsPipe[] Pipes = { new TsPipe(), new TsPipe() };
        public readonly TsStats[] Stats = { new TsStats(), new TsStats() };
        private readonly ReceiverStatus[] _status = { new ReceiverStatus(), new ReceiverStatus() };
        private readonly long[] _pendingKHz = new long[2];

        private LinuxSettings _s;
        private string _host = "";
        private UdpClient _statusSock, _discoverSock;
        private readonly UdpClient[] _tsSock = new UdpClient[2];
        private readonly UdpClient _cmdSock = new UdpClient();
        private CancellationTokenSource _cts;
        private long _lastStatusTicks, _lastBroadcastTicks;
        private readonly HashSet<string> _unknownLogged = new HashSet<string>();

        public bool Running { get; private set; }
        public string Host => _host;
        public int Receivers => _s == null ? 2 : _s.Receivers;

        /// <summary>A PicoTuner broadcast was heard recently (it is powered and on the network).</summary>
        public bool Seen => Ago(_lastBroadcastTicks) < 10 || Ago(_lastStatusTicks) < 10;

        /// <summary>Status packets are arriving: the receiver is talking to this PC.</summary>
        public bool Live => Ago(_lastStatusTicks) < 4;

        private static double Ago(long ticks)
        {
            long t = Interlocked.Read(ref ticks);
            return t == 0 ? double.MaxValue : (DateTime.UtcNow.Ticks - t) / (double)TimeSpan.TicksPerSecond;
        }

        public ReceiverStatus GetStatus(int rx)
        {
            lock (_status) return _status[rx].Clone();
        }

        // ------------------------------------------------------------------ discovery

        /// <summary>
        /// Listen for PicoTuner broadcasts on UDP 9997 (also before CONNECT),
        /// so the CONNECT button can show when a receiver is present.
        /// </summary>
        public void StartDiscovery()
        {
            if (_discoverSock != null) return;
            try
            {
                var sock = new UdpClient();
                sock.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                sock.Client.Bind(new IPEndPoint(IPAddress.Any, 9997));
                _discoverSock = sock;
                Task.Run(() => DiscoveryLoop(sock));
                Log.Information("PicoTuner discovery: listening on UDP 9997");
            }
            catch (Exception ex)
            {
                Log.Information("PicoTuner discovery unavailable: " + ex.Message);
            }
        }

        private async Task DiscoveryLoop(UdpClient sock)
        {
            while (true)
            {
                UdpReceiveResult r;
                try { r = await sock.ReceiveAsync().ConfigureAwait(false); }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { return; }
                Interlocked.Exchange(ref _lastBroadcastTicks, DateTime.UtcNow.Ticks);
                string ip = ParseBroadcastIp(Encoding.ASCII.GetString(r.Buffer), r.RemoteEndPoint);
                if (ip != null && _s != null && _s.AutoDiscover && ip != _host)
                {
                    _host = ip;
                    Log.Information("PicoTuner discovered at " + ip);
                    HostLearned?.Invoke(ip);
                }
            }
        }

        /// <summary>Sender address, or the "IP address: x.x.x.x" line in the broadcast text.</summary>
        public static string ParseBroadcastIp(string text, IPEndPoint sender)
        {
            if (sender != null && sender.Address != null && !IPAddress.Any.Equals(sender.Address))
                return sender.Address.ToString();
            foreach (string raw in (text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = raw.Trim();
                if (line.IndexOf("IP address", StringComparison.OrdinalIgnoreCase) < 0) continue;
                int colon = line.IndexOf(':');
                if (colon < 0) continue;
                string ip = line.Substring(colon + 1).Trim();
                IPAddress a;
                if (IPAddress.TryParse(ip, out a)) return ip;
            }
            return null;
        }

        // ------------------------------------------------------------------ connect

        public void Start(LinuxSettings settings)
        {
            if (Running) return;
            _s = settings;
            if (string.IsNullOrWhiteSpace(_host) || !_s.AutoDiscover) _host = _s.Host;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;

            _statusSock = Bind(_s.BasePort + 1);
            Task.Run(() => StatusLoop(_statusSock, token));
            Log.Information("PicoTuner status: listening on UDP {Port}", _s.BasePort + 1);

            for (int rx = 0; rx < _s.Receivers; rx++)
            {
                Pipes[rx].Reopen();
                Stats[rx].Reset();
                lock (_status) _status[rx] = new ReceiverStatus();
                _tsSock[rx] = Bind(_s.BasePort + 41 + rx);
                int r = rx;
                Task.Run(() => TsLoop(r, _tsSock[r], token));
                Log.Information("RX{Rx} TS: listening on UDP {Port}", rx + 1, _s.BasePort + 41 + rx);
            }
            Running = true;

            // The PicoTuner sends each TS to whoever tuned it last, so tune
            // from this PC straight away; then restore the LNB supplies.
            for (int rx = 0; rx < _s.Receivers; rx++)
                Tune(rx, _s.FrequencyKHz[rx], _s.SymbolRate[rx]);
            SetLnbVoltage(0, _s.LnbVoltage[0]);
            SetLnbVoltage(1, _s.LnbVoltage[1]);
        }

        public void Stop()
        {
            if (!Running) return;
            Running = false;
            try { _cts?.Cancel(); } catch { }
            try { _statusSock?.Close(); } catch { }
            _statusSock = null;
            for (int rx = 0; rx < 2; rx++)
            {
                try { _tsSock[rx]?.Close(); } catch { }
                _tsSock[rx] = null;
                Pipes[rx].Close();
            }
            Interlocked.Exchange(ref _lastStatusTicks, 0);
            Log.Information("PicoTuner: disconnected");
        }

        public void Dispose()
        {
            Stop();
            try { _discoverSock?.Close(); } catch { }
            _discoverSock = null;
            _cmdSock.Dispose();
        }

        private static UdpClient Bind(int port)
        {
            var u = new UdpClient();
            u.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            u.Client.ReceiveBufferSize = 4 * 1024 * 1024;
            u.Client.Bind(new IPEndPoint(IPAddress.Any, port));
            return u;
        }

        // ------------------------------------------------------------------ receive

        private async Task TsLoop(int rx, UdpClient sock, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                UdpReceiveResult r;
                try { r = await sock.ReceiveAsync(token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                catch (ObjectDisposedException) { return; }
                catch (SocketException ex) { Log.Warning("RX{Rx} TS socket: {Msg}", rx + 1, ex.Message); return; }
                Pipes[rx].Write(r.Buffer, 0, r.Buffer.Length);
                Stats[rx].Add(r.Buffer, r.Buffer.Length);
            }
        }

        private async Task StatusLoop(UdpClient sock, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                UdpReceiveResult r;
                try { r = await sock.ReceiveAsync(token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                catch (ObjectDisposedException) { return; }
                catch (SocketException ex) { Log.Warning("Status socket: " + ex.Message); return; }

                // Learn the receiver's real address from live status, so tune
                // commands never go to a stale saved address.
                string sender = r.RemoteEndPoint.Address.ToString();
                if (_s.AutoDiscover && sender != _host)
                {
                    _host = sender;
                    Log.Information("PicoTuner control address learned from status packets: " + sender);
                    HostLearned?.Invoke(sender);
                }
                Interlocked.Exchange(ref _lastStatusTicks, DateTime.UtcNow.Ticks);

                try { ApplyStatusPacket(Encoding.ASCII.GetString(r.Buffer)); }
                catch (Exception ex) { Log.Warning(ex, "Ignoring invalid status packet"); }
            }
        }

        /// <summary>Parse one status packet (may hold several receivers) and raise events.</summary>
        public void ApplyStatusPacket(string data)
        {
            var updates = StatusParser.Parse(data, _s.BasePort, _s.Receivers, _unknownLogged);
            foreach (var u in updates)
            {
                int rx = u.Key;
                bool lockedBefore, lockedAfter;
                ReceiverStatus snapshot;
                lock (_status)
                {
                    var st = _status[rx];
                    lockedBefore = st.Locked;
                    u.Value(st);
                    st.UpdatedUtc = DateTime.UtcNow;

                    // After a retune the receiver can still report the old
                    // frequency for a moment: keep showing the requested one.
                    long pending = _pendingKHz[rx];
                    if (pending != 0 && st.FrequencyKHz != 0)
                    {
                        if (Math.Abs(st.FrequencyKHz - pending) > 2) st.FrequencyKHz = pending;
                        else _pendingKHz[rx] = 0;
                    }
                    lockedAfter = st.Locked;
                    snapshot = st.Clone();
                }
                if (lockedBefore != lockedAfter)
                {
                    Log.Information("RX{Rx}: {State}", rx + 1, lockedAfter ? "locked (" + snapshot.StateText + ")" : "lock lost");
                    if (!lockedAfter) Pipes[rx].Flush();
                    LockChanged?.Invoke(rx, lockedAfter);
                }
                StatusChanged?.Invoke(rx, snapshot);
            }
        }

        // ------------------------------------------------------------------ commands

        /// <summary>Tune a receiver. <paramref name="downlinkKHz"/> includes the LNB offset (e.g. 10491500).</summary>
        public void Tune(int rx, long downlinkKHz, int symbolRate)
        {
            if (_s == null || rx < 0 || rx >= _s.Receivers || downlinkKHz <= 0 || symbolRate <= 0) return;
            _s.FrequencyKHz[rx] = downlinkKHz;
            _s.SymbolRate[rx] = symbolRate;
            _pendingKHz[rx] = downlinkKHz;

            bool wasLocked;
            lock (_status)
            {
                wasLocked = _status[rx].Locked;
                _status[rx].ScanState = -1;
                _status[rx].FrequencyKHz = downlinkKHz;
                _status[rx].SymbolRate = symbolRate;
                _status[rx].Mer = ""; _status[rx].Margin = "";
            }
            Pipes[rx].Flush();
            if (wasLocked) LockChanged?.Invoke(rx, false);

            Send(_s.BasePort + 21 + rx, TuneCommand(_s, rx, downlinkKHz, symbolRate), "RX" + (rx + 1) + " tune");
        }

        /// <summary>WinterHill-format tune command, as the Windows UDPSetFrequency sends it.</summary>
        public static string TuneCommand(LinuxSettings s, int rx, long downlinkKHz, int symbolRate)
        {
            int receiverId = (s.BasePort % 100) + 1 + rx;
            return "[to@wh] rcv=" + receiverId +
                   ",freq=" + downlinkKHz.ToString(CultureInfo.InvariantCulture) +
                   ",offset=" + s.OffsetKHz[rx].ToString(CultureInfo.InvariantCulture) +
                   ",srate=" + symbolRate.ToString(CultureInfo.InvariantCulture) +
                   ",fplug=" + (s.RfPort[rx] == 0 ? "A" : "B") + "\n";
        }

        /// <summary>LNB supply on input A (0) or B (1): 0 off, 13 vertical, 18 horizontal.</summary>
        public void SetLnbVoltage(int input, int volts)
        {
            if (_s == null || input < 0 || input > 1 || (volts != 0 && volts != 13 && volts != 18)) return;
            _s.LnbVoltage[input] = volts;
            string state = volts == 0 ? "OFF" : volts == 13 ? "LO" : "HI";
            Send(_s.BasePort + 21, "[to@wh] " + (input == 0 ? "vgx" : "vgy") + "=" + state, "LNB " + (input == 0 ? "A" : "B"));
        }

        /// <summary>Reset the receiver (not a reboot).</summary>
        public void Reset()
        {
            if (_s == null) return;
            Send((_s.BasePort / 100) * 100 + 20, "[to@wh] reset=147", "RESET");
        }

        private void Send(int port, string text, string what)
        {
            IPAddress address;
            if (!IPAddress.TryParse(_host, out address))
            {
                Log.Warning("{What} not sent: no valid receiver address ('{Host}')", what, _host);
                return;
            }
            try
            {
                byte[] payload = Encoding.ASCII.GetBytes(text);
                _cmdSock.Send(payload, payload.Length, new IPEndPoint(address, port));
                Log.Information("{What} -> {Host}:{Port}: {Cmd}", what, _host, port, text.TrimEnd('\n'));
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "{What} failed to {Host}:{Port}", what, _host, port);
            }
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>IPv4 addresses of this PC, the one on the receiver's /24 first.</summary>
        public static List<string> LocalAddresses(string receiverHost)
        {
            var list = new List<string>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                            list.Add(ua.Address.ToString());
                }
            }
            catch { }
            string prefix = receiverHost != null && receiverHost.Count(c => c == '.') == 3
                ? receiverHost.Substring(0, receiverHost.LastIndexOf('.') + 1) : null;
            return list.OrderBy(a => prefix != null && a.StartsWith(prefix) ? 0 : 1).ToList();
        }
    }

    /// <summary>WinterHill / PicoTuneWH status text parser (no state, testable).</summary>
    public static class StatusParser
    {
        /// <summary>
        /// Returns, per receiver index (0-based), an action that applies the
        /// fields present in this packet to that receiver's status. Fields not
        /// in the packet are left unchanged (firmware sends partial batches).
        /// </summary>
        public static List<KeyValuePair<int, Action<ReceiverStatus>>> Parse(string data, int basePort, int receivers,
            HashSet<string> unknownLogged = null)
        {
            var result = new List<KeyValuePair<int, Action<ReceiverStatus>>>();
            var pending = new Dictionary<int, List<Action<ReceiverStatus>>>();
            var constI = new Dictionary<int, string>();
            var constQ = new Dictionary<int, string>();
            int receiver = -1;
            int idBase = basePort % 100;

            foreach (string raw in (data ?? "").Split('\n'))
            {
                string[] dt = raw.Trim().TrimEnd('\0').Split(',');
                if (dt.Length == 0 || dt[0].Length == 0) continue;
                string code = dt[0].Trim();
                if (code != "$0" && receiver < 0) continue;
                string v = dt.Length > 1 ? dt[1].Trim() : null;

                if (code == "$0")
                {
                    receiver = -1;
                    int reported;
                    if (v == null || !int.TryParse(v, out reported)) continue;
                    int local = reported - idBase;           // 1-based
                    if (local < 1 || local > receivers) continue;
                    receiver = local - 1;
                    if (!pending.ContainsKey(receiver)) pending[receiver] = new List<Action<ReceiverStatus>>();
                    continue;
                }
                if (v == null) continue;
                var list = pending[receiver];
                switch (code)
                {
                    case "$1":
                        int state = DecodeState(v);
                        list.Add(s => s.ScanState = state);
                        break;
                    case "$6":
                        double mhz;
                        if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out mhz))
                        {
                            long khz = (long)Math.Round(mhz * 1000);
                            list.Add(s => s.FrequencyKHz = khz);
                        }
                        break;
                    case "$9":
                        int sr;
                        if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out sr)) list.Add(s => s.SymbolRate = sr);
                        break;
                    case "$11": list.Add(s => s.Ber = v); break;
                    case "$12": list.Add(s => s.Mer = v); break;
                    case "$13": list.Add(s => s.Service = v); break;
                    case "$14": list.Add(s => s.Provider = v); break;
                    case "$15": list.Add(s => s.NullPercent = v); break;
                    case "$18": list.Add(s => s.Modcod = v); break;
                    case "$19": list.Add(s => s.Frame = v); break;
                    case "$20": list.Add(s => s.Pilots = v); break;
                    case "$21": list.Add(s => s.LdpcErrors = v); break;
                    case "$30": list.Add(s => s.Margin = v); break;
                    case "$31": list.Add(s => s.VideoType = v); break;
                    case "$33": int port = v == "TOP" ? 0 : 1; list.Add(s => s.RfPort = port); break;
                    case "$34": list.Add(s => s.AudioType = v); break;
                    case "$45": list.Add(s => s.CarrierOffset = v); break;
                    case "$92":
                        string[] ts = v.Split(':');
                        if (ts.Length > 1) { string a = ts[0], p = ts[1]; list.Add(s => { s.TsAddress = a; s.TsPort = p; }); }
                        break;
                    case "$7": constI[receiver] = v; break;
                    case "$8": constQ[receiver] = v; break;
                    case "$40": { int x; if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out x)) list.Add(s => s.Dstatus = x); } break;
                    case "$41": { int x; if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out x)) list.Add(s => s.Ldi = x); } break;
                    case "$42": { int x; if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out x)) list.Add(s => s.Tmg = x); } break;
                    case "$43": { int x; if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out x)) list.Add(s => s.Agc1 = x); } break;
                    case "$44": { int x; if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out x)) list.Add(s => s.Agc2 = x); } break;
                    case "$86": list.Add(s => s.Lnb = v); break;
                    // Known but not used (power readings).
                    case "$4": case "$5": case "$22": case "$23":
                        break;
                    default:
                        if (unknownLogged != null && unknownLogged.Add(code))
                            Log.Information("Status: unhandled code {Code} sample '{Value}'", code, v);
                        break;
                }
            }

            foreach (var kv in constI)
            {
                string q;
                if (!constQ.TryGetValue(kv.Key, out q)) continue;
                var points = ParseConstellation(kv.Value, q);
                if (points != null) pending[kv.Key].Add(s => s.Constellation = points);
            }

            foreach (var kv in pending)
            {
                var actions = kv.Value;
                result.Add(new KeyValuePair<int, Action<ReceiverStatus>>(kv.Key, s => { foreach (var a in actions) a(s); }));
            }
            return result;
        }

        /// <summary>$7 / $8: hex bytes (I and Q), e.g. "0AF3..." -> [n,2] signed-byte pairs.</summary>
        public static byte[,] ParseConstellation(string i, string q)
        {
            if (string.IsNullOrEmpty(i) || string.IsNullOrEmpty(q)) return null;
            i = i.Trim(); q = q.Trim();
            int n = Math.Min(i.Length, q.Length) / 2;
            if (n == 0) return null;
            var points = new byte[n, 2];
            for (int k = 0; k < n; k++)
            {
                byte bi, bq;
                if (!byte.TryParse(i.Substring(k * 2, 2), NumberStyles.HexNumber, null, out bi) ||
                    !byte.TryParse(q.Substring(k * 2, 2), NumberStyles.HexNumber, null, out bq))
                    return null;
                points[k, 0] = bi;
                points[k, 1] = bq;
            }
            return points;
        }

        /// <summary>Firmware variants use several labels; same rules as the Windows parser.</summary>
        public static int DecodeState(string text)
        {
            string c = (text ?? "").Trim().ToUpperInvariant().Replace("_", "-").Replace(" ", "");
            if (c.StartsWith("DVB-S2") || c.StartsWith("DVBS2")) return 2;
            if (c.StartsWith("DVB-S") || c.StartsWith("DVBS")) return 3;
            if (c == "HEADER") return 1;
            if (c == "SEARCH" || c == "SEARCHING" || c == "LOST") return 0;
            return 1;
        }
    }
}

namespace OpenTuner.Linux.Core
{
    /// <summary>RF level from the STV6120 AGC, using the MiniTiouner calibration tables (lookups.cs).</summary>
    public static class RfLevel
    {
        public static double FromAgc(int agc1, int agc2)
        {
            // As NimThread.get_rf_level: AGC1 is always used (it is unsigned, so ">= 0" always held there).
            var table = opentuner.lookups.agc1_lookup;
            int index = table.BinarySearch(Math.Max(0, Math.Min(65535, agc1)));
            if (index < 0) index = ~index;
            var levels = opentuner.lookups.rf_power_level;
            if (index >= levels.Count) index = levels.Count - 1;
            return levels[Math.Max(0, index)];
        }
    }

    /// <summary>
    /// Measured TS bitrate and null packets for one receiver, from the UDP
    /// stream itself (1 s samples, 2 minutes of history).
    /// </summary>
    public sealed class TsStats
    {
        private readonly object _lock = new object();
        private long _bytes, _packets, _nulls;
        private DateTime _windowStart = DateTime.UtcNow;
        private readonly Queue<double> _history = new Queue<double>();
        private readonly Queue<double> _usefulHistory = new Queue<double>();
        public const int HistorySeconds = 120;

        public double Kbps { get; private set; }
        public double UsefulKbps { get; private set; }
        public double NullPercent { get; private set; } = double.NaN;

        public void Reset()
        {
            lock (_lock)
            {
                _bytes = _packets = _nulls = 0;
                _windowStart = DateTime.UtcNow;
                _history.Clear(); _usefulHistory.Clear();
                Kbps = UsefulKbps = 0; NullPercent = double.NaN;
            }
        }

        public void Add(byte[] data, int length)
        {
            lock (_lock)
            {
                _bytes += length;
                // Count 188-byte TS packets and null packets (PID 0x1FFF).
                for (int i = 0; i + 188 <= length; i += 188)
                {
                    if (data[i] != 0x47) continue;
                    _packets++;
                    int pid = ((data[i + 1] & 0x1F) << 8) | data[i + 2];
                    if (pid == 0x1FFF) _nulls++;
                }
            }
        }

        /// <summary>Close the current 1 s window (called once a second by the UI).</summary>
        public void Tick()
        {
            lock (_lock)
            {
                double seconds = (DateTime.UtcNow - _windowStart).TotalSeconds;
                if (seconds < 0.5) return;
                Kbps = _bytes * 8 / 1000.0 / seconds;
                NullPercent = _packets > 0 ? 100.0 * _nulls / _packets : double.NaN;
                UsefulKbps = _packets > 0 ? Kbps * (1 - (double)_nulls / _packets) : Kbps;
                _history.Enqueue(Kbps); _usefulHistory.Enqueue(UsefulKbps);
                while (_history.Count > HistorySeconds) _history.Dequeue();
                while (_usefulHistory.Count > HistorySeconds) _usefulHistory.Dequeue();
                _bytes = _packets = _nulls = 0;
                _windowStart = DateTime.UtcNow;
            }
        }

        public double[] History() { lock (_lock) return _history.ToArray(); }
        public double[] UsefulHistory() { lock (_lock) return _usefulHistory.ToArray(); }

        /// <summary>Demo values for screenshots.</summary>
        public void Demo()
        {
            lock (_lock)
            {
                var r = new Random(3);
                for (int i = 0; i < HistorySeconds; i++)
                {
                    double t = 420 + 15 * Math.Sin(i / 9.0) + r.Next(-6, 6);
                    _history.Enqueue(t); _usefulHistory.Enqueue(t * 0.82);
                }
                Kbps = 431; UsefulKbps = 353; NullPercent = 18;
            }
        }
    }
}
