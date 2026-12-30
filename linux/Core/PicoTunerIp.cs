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
        public long TsErrors = -1;         // TS continuity / TEI errors since tuning (filled for the signal report)
        // Network streams (no tuner): StreamState is set only for them ("Playing", "Connecting", ...).
        public string StreamState;
        public string StreamUrl = "";
        public string StreamSize = "";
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

        // The SDR on this PC (sdr-winterhill.py / sdrwh), measured from its spectrum and decoder.
        public double SdrRfDbm = double.NaN;   // $46 channel power, about dBm (an SDR has no calibrated level)
        public double SdrSrLock = double.NaN;  // $47 SR lock %, from the decoder's state and margin
        public double SdrCn = double.NaN;      // $48 C/N from the spectrum, dB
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
    public sealed class PicoTunerIp : IReceiverSource
    {
        public event Action<int, ReceiverStatus> StatusChanged;
        public event Action<int, bool> LockChanged;
        /// <summary>(unit, address): unit 0 = first PicoTuner, 1 = second.</summary>
        public event Action<int, string> HostLearned;

        public const int MaxReceivers = LinuxSettings.MaxReceivers;
        public TsPipe[] Pipes { get; } = Enumerable.Range(0, MaxReceivers).Select(i => new TsPipe()).ToArray();
        public TsStats[] Stats { get; } = Enumerable.Range(0, MaxReceivers).Select(i => new TsStats()).ToArray();
        private readonly ReceiverStatus[] _status = Enumerable.Range(0, MaxReceivers).Select(i => new ReceiverStatus()).ToArray();
        private const int MaxUnits = 4;
        private readonly long[] _pendingKHz = new long[MaxReceivers];

        // Unit 0 = first PicoTuner / WinterHill (RX A, B), unit 1 = second PicoTuner (RX C, D).
        private LinuxSettings _s;
        private readonly string[] _host = { "", "", "", "" };
        private readonly UdpClient[] _statusSock = new UdpClient[MaxUnits];
        private UdpClient _discoverSock;
        private readonly UdpClient[] _tsSock = new UdpClient[MaxReceivers];
        private readonly UdpClient _cmdSock = new UdpClient();
        private CancellationTokenSource _cts;
        private readonly long[] _lastStatusTicks = new long[MaxUnits];
        private long _lastBroadcastTicks;
        private readonly HashSet<string> _unknownLogged = new HashSet<string>();

        public bool Running { get; private set; }
        public string Host => _host[0];
        public string HostOf(int unit) { return _host[unit]; }
        public int Receivers => _s == null ? 2 : _s.ActiveReceivers;
        public bool Dual => _s != null && _s.DualPico;

        /// <summary>A PicoTuner broadcast was heard recently (it is powered and on the network).</summary>
        public bool Seen => Ago(_lastBroadcastTicks) < 10 || UnitLive(0, 10) || UnitLive(1, 10) || UnitLive(2, 10) || UnitLive(3, 10);

        /// <summary>Status packets are arriving: the receiver(s) are talking to this PC.</summary>
        public bool Live => UnitLive(0, 4) || UnitLive(1, 4) || UnitLive(2, 4) || UnitLive(3, 4);

        /// <summary>Status arriving from this unit within the last <paramref name="seconds"/>.</summary>
        public bool UnitLive(int unit, double seconds = 4) { return Ago(_lastStatusTicks[unit]) < seconds; }

        // ---- receiver -> unit mapping (as the Windows 2.0.0)
        // A BATC WinterHill is one unit with receivers 1-4 (local = rx); two PicoTuners are two
        // units with receivers 1-2 each; a third unit (a BATC Winter Hill or the SDR on this PC)
        // follows them: up to 8 receivers, numbered one after another.
        // The SDR receiver type with more SDRs (up to 4): one unit per SDR, its receivers one after another.
        public static int UnitCount(LinuxSettings s) { return s.SdrMode ? 1 + s.MoreSdrsInUse.Length : 1 + (s.DualPico ? 1 : 0) + (s.ThirdUnit ? 1 : 0); }
        public static bool IsThird(LinuxSettings s, int unit) { return !s.SdrMode && s.ThirdUnit && unit == UnitCount(s) - 1; }
        public static int FirstOf(LinuxSettings s, int unit)
        {
            if (s.SdrMode) { int f = 0; for (int u = 0; u < unit; u++) f += s.SdrUnitReceivers(u); return f; }
            return unit == 0 ? 0 : unit == 1 && s.DualPico ? 2 : s.DualPico ? 4 : 2;
        }
        public static int CountOf(LinuxSettings s, int unit)
        {
            if (s.SdrMode) return s.SdrUnitReceivers(unit);
            if (IsThird(s, unit)) return s.ThirdUnitReceivers;
            return s.DualPico || s.ThirdUnit ? 2 : s.ActiveReceivers;
        }
        public static int UnitOf(LinuxSettings s, int rx)
        {
            for (int u = UnitCount(s) - 1; u > 0; u--) if (rx >= FirstOf(s, u)) return u;
            return 0;
        }
        public static int LocalOf(LinuxSettings s, int rx) { return UnitCount(s) > 1 ? rx - FirstOf(s, UnitOf(s, rx)) : rx; }
        public static int BasePortOf(LinuxSettings s, int unit)
        {
            if (s.SdrMode) return s.SdrUnitBase(unit);
            if (IsThird(s, unit)) return s.ThirdUnitBasePort;
            return unit == 1 ? s.SecondBasePort : s.IpBasePort;
        }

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
                string text = Encoding.ASCII.GetString(r.Buffer);
                string ip = ParseBroadcastIp(text, r.RemoteEndPoint);
                if (ip == null) continue;
                int basePort = RecordBroadcast(ip, text);
                if (_s != null && Dual && !_s.WinterHillMode && _s.AutoMoveSecondBasePort && basePort > 0)
                    MoveDuplicateBasePort(ip, basePort);

                // A BATC WinterHill doesn't broadcast: PicoTuner broadcasts must not change its address.
                if (_s == null || !_s.AutoDiscover || _s.WinterHillMode || ip == _host[0] || ip == _host[1]) continue;
                if (!Dual)
                {
                    if (basePort > 0 && basePort != _s.IpBasePort)
                    {
                        // Another PicoTuner is the one on our port: leave this one alone.
                        if (AnyDeviceOnPort(_s.IpBasePort)) continue;
                        if (_portWarned.Add(ip))
                            Log.Warning("PicoTuner at {Ip} broadcasts base port {Port} but Settings use {Ours}: change one to match (Settings > PicoTuner tools)",
                                ip, basePort, _s.IpBasePort);
                    }
                    _host[0] = ip;
                    Log.Information("PicoTuner discovered at " + ip);
                    HostLearned?.Invoke(0, ip);
                }
                else if (basePort > 0)
                {
                    // Two PicoTuners: the base port in the broadcast says which is which.
                    int unit = basePort == _s.BasePort ? 0 : basePort == _s.SecondBasePort ? 1 : -1;
                    if (unit < 0 || UnitLive(unit)) continue;
                    _host[unit] = ip;
                    if (unit == 1) _s.SecondHost = ip;
                    Log.Information("PicoTuner {Unit} discovered at {Ip} (base port {Port})", unit + 1, ip, basePort);
                    HostLearned?.Invoke(unit, ip);
                }
                else if (string.IsNullOrWhiteSpace(_host[1]) && !string.IsNullOrWhiteSpace(_host[0]) && UnitLive(0))
                {
                    // Firmware without the base port line: a new address, once
                    // the first unit is talking, is the second one.
                    _host[1] = ip;
                    _s.SecondHost = ip;
                    Log.Information("Second PicoTuner discovered at " + ip);
                    HostLearned?.Invoke(1, ip);
                }
                else if (!UnitLive(0) && ip != _s.SecondHost)
                {
                    _host[0] = ip;
                    Log.Information("PicoTuner discovered at " + ip);
                    HostLearned?.Invoke(0, ip);
                }
            }
        }

        private readonly Dictionary<string, DateTime> _moveSent = new Dictionary<string, DateTime>();

        /// <summary>
        /// Two PicoTuners both start on base port 9900 at power-up. When this broadcast and another
        /// recent one show the same base port, send the second unit "[to@wh] bip=SecondBasePort"
        /// so it moves to its own ports; its next broadcast then maps it to RX C / D.
        /// </summary>
        private void MoveDuplicateBasePort(string ip, int basePort)
        {
            string other = null;
            lock (_devices)
                foreach (var d in _devices.Values)
                    if (d.Address != ip && d.BasePort > 0 && Math.Abs(d.BasePort - basePort) < 100 &&
                        (DateTime.UtcNow - d.LastSeenUtc).TotalSeconds < 5) { other = d.Address; break; }
            if (other == null) return;
            int target = _s.SecondBasePort;
            if (Math.Abs(target - basePort) < 100 || !ValidPicoBasePort(target)) return;   // nowhere to move it to

            // Which one moves: the known second unit, else the one that isn't RX A / B's unit.
            string move = other == _s.SecondHost ? other
                        : ip == _s.SecondHost ? ip
                        : ip == _host[0] ? other : ip;
            string stay = move == ip ? other : ip;
            lock (_moveSent)
            {
                DateTime last;
                if (_moveSent.TryGetValue(move, out last) && (DateTime.UtcNow - last).TotalSeconds < 15) return;
                _moveSent[move] = DateTime.UtcNow;
            }
            Log.Information("PicoTuners {A} and {B} are both on base port {Port}: moving {Move} to {Target}", stay, move, basePort, move, target);
            if (!SendControl(move, basePort, "[to@wh] bip=" + target)) return;
            if (_host[0] == move && !UnitLive(0)) { _host[0] = stay; HostLearned?.Invoke(0, stay); }
            _s.SecondHost = move;
        }

        /// <summary>Remember the unit and its base port; tell the PicoTuner tools window.</summary>
        private int RecordBroadcast(string ip, string text)
        {
            int basePort = ParseBroadcastBasePort(text);
            lock (_devices)
            {
                DetectedPicoTuner d;
                if (!_devices.TryGetValue(ip, out d))
                {
                    d = new DetectedPicoTuner { Address = ip };
                    _devices[ip] = d;
                    Log.Information("PicoTuner broadcast from {Ip} (base port {Port})", ip, basePort > 0 ? basePort.ToString() : "not sent");
                }
                else if (basePort > 0 && d.BasePort > 0 && basePort != d.BasePort)
                    Log.Information("PicoTuner {Ip} now on base port {Port} (was {Old})", ip, basePort, d.BasePort);
                if (basePort > 0) d.BasePort = basePort;
                d.LastSeenUtc = DateTime.UtcNow;
            }
            Broadcast?.Invoke(ip, basePort, text);
            return basePort;
        }

        /// <summary>Screenshots / tests: process a broadcast as if it arrived on UDP 9997.</summary>
        public void InjectBroadcast(string ip, string text)
        {
            int basePort = RecordBroadcast(ip, text);
            if (_s != null && Dual && !_s.WinterHillMode && _s.AutoMoveSecondBasePort && basePort > 0)
                MoveDuplicateBasePort(ip, basePort);
        }

        /// <summary>Tests: use these settings without starting.</summary>
        public void UseSettingsForTest(LinuxSettings settings) { _s = settings; }

        /// <summary>Tests: (address, command) of every control command sent.</summary>
        public event Action<string, string> ControlSent;

        // ---- PicoTuner tools (same commands as the Windows broadcast listener)

        private readonly Dictionary<string, DetectedPicoTuner> _devices = new Dictionary<string, DetectedPicoTuner>();
        private readonly HashSet<string> _portWarned = new HashSet<string>();

        private bool AnyDeviceOnPort(int basePort)
        {
            lock (_devices)
                foreach (var d in _devices.Values)
                    if (d.BasePort == basePort && (DateTime.UtcNow - d.LastSeenUtc).TotalSeconds < 30) return true;
            return false;
        }

        /// <summary>(address, base port or 0, full text) for every UDP 9997 broadcast.</summary>
        public event Action<string, int, string> Broadcast;

        public List<DetectedPicoTuner> DetectedDevices()
        {
            lock (_devices)
            {
                var list = new List<DetectedPicoTuner>();
                foreach (var d in _devices.Values) list.Add(d.Clone());
                list.Sort((a, b) => string.CompareOrdinal(a.Address, b.Address));
                return list;
            }
        }

        /// <summary>"Base IP port 9900" line of the PicoTuner broadcast; 0 if absent.</summary>
        public static int ParseBroadcastBasePort(string text)
        {
            foreach (string raw in (text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = raw.Trim();
                int pos = line.IndexOf("Base IP port", StringComparison.OrdinalIgnoreCase);
                if (pos < 0) continue;
                string tail = line.Substring(pos + "Base IP port".Length).Trim().TrimStart(':', '=').Trim();
                int end = 0;
                while (end < tail.Length && char.IsDigit(tail[end])) end++;
                int port;
                if (end > 0 && int.TryParse(tail.Substring(0, end), NumberStyles.Integer, CultureInfo.InvariantCulture, out port)) return port;
            }
            return 0;
        }

        /// <summary>The firmware accepts even base ports ending in 00..14 (e.g. 9900, 10000).</summary>
        public static bool ValidPicoBasePort(int port)
        {
            return port >= 1024 && port <= 65400 && port % 2 == 0 && port % 100 <= 14;
        }

        /// <summary>
        /// Send a maintenance command ("[to@wh] bip=10000", "reset=147",
        /// "reboot=258", "bootsel=369") to a PicoTuner's control port.
        /// </summary>
        public bool SendControl(string address, int basePort, string command)
        {
            IPAddress a;
            if (!IPAddress.TryParse(address, out a) || basePort <= 0) return false;
            int port = (basePort / 100) * 100 + 20;
            ControlSent?.Invoke(address, command);
            try
            {
                var bytes = Encoding.ASCII.GetBytes(command);
                lock (_cmdSock) _cmdSock.Send(bytes, bytes.Length, new IPEndPoint(a, port));
                Log.Information("PicoTuner tools: {Cmd} -> {Ip}:{Port}", command, address, port);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "PicoTuner tools: {Cmd} to {Ip}:{Port} failed", command, address, port);
                return false;
            }
        }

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
            if (string.IsNullOrWhiteSpace(_host[0]) || !_s.AutoDiscover || _s.WinterHillMode || _host[0] == _host[1]) _host[0] = _s.IpHost;
            _host[1] = _s.SecondHost ?? "";
            if (Dual && !LinuxSettings.BasePortsCompatible(_s.BasePort, _s.SecondBasePort))
                throw new InvalidOperationException("the second PicoTuner's base port must be at least 100 away from " + _s.BasePort);
            int units = UnitCount(_s);
            if (_s.SdrMode)
                for (int u = 0; u < units; u++)
                {
                    _host[u] = "127.0.0.1";
                    Log.Information("Receivers: RX {From}-{To} from SDR {N} on this PC, base port {Port}", FirstOf(_s, u) + 1, FirstOf(_s, u) + CountOf(_s, u), u + 1, BasePortOf(_s, u));
                }
            else if (_s.ThirdUnit)
            {
                int third = units - 1;
                _host[third] = _s.ThirdUnitKind == 2 ? "127.0.0.1" : (_s.ThirdUnitHost ?? "").Trim();
                for (int u = 0; u < third; u++)
                    if (!LinuxSettings.BasePortsCompatible(BasePortOf(_s, u), _s.ThirdUnitBasePort))
                        throw new InvalidOperationException("receivers 5-8 need a base port at least 100 away from " + BasePortOf(_s, u));
                Log.Information("Receivers: RX {From}-{To} from {Unit} {Host}:{Port}", FirstOf(_s, third) + 1, FirstOf(_s, third) + CountOf(_s, third),
                    _s.ThirdUnitKind == 2 ? "the SDR on this PC" : "Winter Hill", _host[third], _s.ThirdUnitBasePort);
            }
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            try
            {
                for (int unit = 0; unit < units; unit++)
                {
                    int statusPort = BasePortOf(_s, unit) + 1;
                    _statusSock[unit] = Bind(statusPort);
                    int u = unit;
                    Task.Run(() => StatusLoop(u, _statusSock[u], token));
                    Log.Information("PicoTuner {Unit} status: listening on UDP {Port} (control {Host})", unit + 1, statusPort,
                        string.IsNullOrWhiteSpace(_host[unit]) ? "address not known yet" : _host[unit]);
                }

                for (int rx = 0; rx < _s.ActiveReceivers; rx++)
                {
                    Pipes[rx].Reopen();
                    Stats[rx].Reset();
                    lock (_status) _status[rx] = new ReceiverStatus();
                    int tsPort = BasePortOf(_s, UnitOf(_s, rx)) + 41 + LocalOf(_s, rx);
                    _tsSock[rx] = Bind(tsPort);
                    int r = rx;
                    Task.Run(() => TsLoop(r, _tsSock[r], token));
                    Log.Information("RX{Rx} TS: listening on UDP {Port}", rx + 1, tsPort);
                }
            }
            catch
            {
                Running = true;   // let Stop close what was opened
                Stop();
                throw;
            }
            Running = true;

            // The PicoTuner sends each TS to whoever tuned it last, so tune
            // from this PC straight away; then restore the LNB supplies.
            for (int rx = 0; rx < _s.ActiveReceivers; rx++)
                Tune(rx, _s.FrequencyKHz[rx], _s.SymbolRate[rx]);
            for (int input = 0; input < (Dual ? 4 : 2); input++)
                SetLnbVoltage(input, _s.LnbVoltage[input]);
        }

        public void Stop()
        {
            if (!Running) return;
            Running = false;
            try { _cts?.Cancel(); } catch { }
            for (int unit = 0; unit < MaxUnits; unit++)
            {
                try { _statusSock[unit]?.Close(); } catch { }
                _statusSock[unit] = null;
                Interlocked.Exchange(ref _lastStatusTicks[unit], 0);
            }
            for (int rx = 0; rx < MaxReceivers; rx++)
            {
                try { _tsSock[rx]?.Close(); } catch { }
                _tsSock[rx] = null;
                Pipes[rx].Close();
            }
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
                if ((_s.SdrMode || (_s.ThirdUnitSdr && UnitOf(_s, rx) == UnitCount(_s) - 1)) &&
                    !IPAddress.IsLoopback(r.RemoteEndPoint.Address)) continue;   // not ours (see StatusLoop)
                Pipes[rx].Write(r.Buffer, 0, r.Buffer.Length);
                Stats[rx].Add(r.Buffer, r.Buffer.Length);
            }
        }

        private async Task StatusLoop(int unit, UdpClient sock, CancellationToken token)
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
                // Each unit has its own status port, so the port says which one sent it.
                string sender = r.RemoteEndPoint.Address.ToString();
                // SDR receiver type: only this PC's virtual Winter Hill. A PicoTuner or Winter Hill
                // on the network that still sends this PC its status would otherwise overwrite it
                // (lock flapping every second).
                bool sdrUnit = _s.SdrMode || (_s.ThirdUnitSdr && IsThird(_s, unit));
                if (sdrUnit && !IPAddress.IsLoopback(r.RemoteEndPoint.Address)) continue;
                if (!sdrUnit && (_s.AutoDiscover || string.IsNullOrWhiteSpace(_host[unit])) && sender != _host[unit])
                {
                    _host[unit] = sender;
                    if (IsThird(_s, unit)) _s.ThirdUnitHost = sender;
                    else if (unit == 1) _s.SecondHost = sender;
                    else if (_s.WinterHillMode && !_s.SdrMode) _s.WinterHillHost = sender;
                    Log.Information("PicoTuner {Unit} control address learned from status packets: {Sender}", unit + 1, sender);
                    HostLearned?.Invoke(unit, sender);
                }
                Interlocked.Exchange(ref _lastStatusTicks[unit], DateTime.UtcNow.Ticks);

                try { ApplyStatusPacket(Encoding.ASCII.GetString(r.Buffer), unit); }
                catch (Exception ex) { Log.Warning(ex, "Ignoring invalid status packet"); }
            }
        }

        /// <summary>Parse one status packet (may hold several receivers) and raise events.</summary>
        public void ApplyStatusPacket(string data, int unit = 0)
        {
            bool multi = UnitCount(_s) > 1;
            int unitReceivers = multi ? CountOf(_s, unit) : _s.ActiveReceivers;   // 4 for a BATC WinterHill
            var updates = StatusParser.Parse(data, BasePortOf(_s, unit), unitReceivers, _unknownLogged);
            foreach (var u in updates)
            {
                int rx = (multi ? FirstOf(_s, unit) : 0) + u.Key;
                if (rx < 0 || rx >= MaxReceivers) continue;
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
            if (_s == null || rx < 0 || rx >= _s.ActiveReceivers || downlinkKHz <= 0 || symbolRate <= 0) return;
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

            int unit = UnitOf(_s, rx);
            Send(unit, BasePortOf(_s, unit) + 21 + LocalOf(_s, rx), TuneCommand(_s, rx, downlinkKHz, symbolRate),
                "RX" + (char)('A' + rx) + " tune");
        }

        /// <summary>WinterHill-format tune command, as the Windows UDPSetFrequency sends it.</summary>
        public static string TuneCommand(LinuxSettings s, int rx, long downlinkKHz, int symbolRate)
        {
            int receiverId = (BasePortOf(s, UnitOf(s, rx)) % 100) + 1 + LocalOf(s, rx);
            return "[to@wh] rcv=" + receiverId +
                   ",freq=" + downlinkKHz.ToString(CultureInfo.InvariantCulture) +
                   ",offset=" + s.OffsetKHz[rx].ToString(CultureInfo.InvariantCulture) +
                   ",srate=" + symbolRate.ToString(CultureInfo.InvariantCulture) +
                   ",fplug=" + (s.RfPort[rx] == 0 ? "A" : "B") + "\n";
        }

        /// <summary>
        /// LNB supply: inputs 0/1 = A/B on the first PicoTuner, 2/3 = C/D (A/B
        /// of the second one). 0 off, 13 vertical, 18 horizontal.
        /// </summary>
        public void SetLnbVoltage(int input, int volts)
        {
            int inputs = Dual ? 4 : 2;
            if (_s == null || input < 0 || input >= inputs || (volts != 0 && volts != 13 && volts != 18)) return;
            _s.LnbVoltage[input] = volts;
            int unit = input / 2;
            Send(unit, BasePortOf(_s, unit) + 21, LnbCommand(input % 2, volts), "LNB " + (char)('A' + input));
        }

        public static string LnbCommand(int localInput, int volts)
        {
            return "[to@wh] " + (localInput == 0 ? "vgx" : "vgy") + "=" + (volts == 0 ? "OFF" : volts == 13 ? "LO" : "HI");
        }

        /// <summary>Reset the receiver(s) (not a reboot).</summary>
        public void Reset()
        {
            if (_s == null) return;
            for (int unit = 0; unit < UnitCount(_s); unit++)
                if (!(_s.ThirdUnitSdr && IsThird(_s, unit)))
                    Send(unit, (BasePortOf(_s, unit) / 100) * 100 + 20, "[to@wh] reset=147", "RESET " + (unit + 1));
        }

        private void Send(int unit, int port, string text, string what)
        {
            IPAddress address;
            string host = _host[unit];
            if (!IPAddress.TryParse(host, out address))
            {
                Log.Warning("{What} not sent: no valid address for PicoTuner {Unit} ('{Host}')", what, unit + 1, host);
                return;
            }
            try
            {
                byte[] payload = Encoding.ASCII.GetBytes(text);
                _cmdSock.Send(payload, payload.Length, new IPEndPoint(address, port));
                Log.Information("{What} -> {Host}:{Port}: {Cmd}", what, host, port, text.TrimEnd('\n'));
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "{What} failed to {Host}:{Port}", what, host, port);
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
                    case "$46": { double d; if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) list.Add(s => s.SdrRfDbm = d); break; }
                    case "$47": { double d; if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) list.Add(s => s.SdrSrLock = d); break; }
                    case "$48": { double d; if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) list.Add(s => s.SdrCn = d); break; }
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
    public sealed class DetectedPicoTuner
    {
        public string Address = "";
        public int BasePort;              // 0 until a broadcast with "Base IP port" arrives
        public DateTime LastSeenUtc;
        public DetectedPicoTuner Clone() { return (DetectedPicoTuner)MemberwiseClone(); }
    }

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

        // TS errors since tuning: continuity-counter jumps (lost packets) and packets with the
        // transport error indicator set. For the signal report.
        private readonly int[] _lastCc = NewCc();
        private long _errors;
        public long Errors { get { lock (_lock) return _errors; } }
        private static int[] NewCc() { var a = new int[8192]; for (int i = 0; i < a.Length; i++) a[i] = -1; return a; }

        /// <summary>PAT / PMT / SDT / NIT details of the stream (the PIDs tab).</summary>
        public readonly TsPsi Psi = new TsPsi();

        public void ResetErrors()
        {
            lock (_lock) { _errors = 0; for (int i = 0; i < _lastCc.Length; i++) _lastCc[i] = -1; }
            Psi.Reset();
        }

        private void CheckPacket(byte[] p, int i)
        {
            Psi.Feed(p, i);
            if ((p[i + 1] & 0x80) != 0) { _errors++; return; }      // transport error indicator
            int pid = ((p[i + 1] & 0x1F) << 8) | p[i + 2];
            if (pid == 0x1FFF) return;
            int afc = (p[i + 3] >> 4) & 3, cc = p[i + 3] & 0x0F;
            if ((afc & 1) == 0) return;                                // no payload: CC does not count
            bool discontinuity = (afc & 2) != 0 && p[i + 4] > 0 && (p[i + 5] & 0x80) != 0;
            int last = _lastCc[pid];
            _lastCc[pid] = cc;
            if (last < 0 || discontinuity || cc == last) return;
            if (cc != ((last + 1) & 0x0F)) _errors++;
        }

        public void Reset()
        {
            lock (_lock)
            {
                _errors = 0; for (int i = 0; i < _lastCc.Length; i++) _lastCc[i] = -1;
                Psi.Reset();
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
                    CheckPacket(data, i);
                }
            }
        }

        /// <summary>A URL stream's input (bytes, no packets to count): its bitrate for TS Info.</summary>
        public void AddBytes(long bytes)
        {
            lock (_lock) _bytes += Math.Max(0, bytes);
        }

        /// <summary>Whole, aligned packets (from <see cref="TsInspector"/>).</summary>
        public void AddPackets(byte[] data, int offset, int packets)
        {
            lock (_lock)
            {
                _bytes += packets * 188;
                _packets += packets;
                for (int k = 0; k < packets; k++)
                {
                    int i = offset + k * 188;
                    if ((((data[i + 1] & 0x1F) << 8) | data[i + 2]) == 0x1FFF) _nulls++;
                    CheckPacket(data, i);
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
