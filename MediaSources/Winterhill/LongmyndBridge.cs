using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using opentuner.Utilities;
using Serilog;
using WebSocketSharp;

namespace opentuner.MediaSources.WinterHill
{
    /// <summary>
    /// A Longmynd (one receiver, its websocket interface) as a unit beside the PicoTuners: it speaks
    /// the Winter Hill protocol on this PC, as the SDR does, so the PicoTuner source joins it like any
    /// other unit. Tune commands (base+21) become Longmynd "C" commands, Longmynd's monitor status
    /// becomes Winter Hill status (base+1), and its TS, sent to this PC, is passed on to base+41.
    /// </summary>
    internal sealed class LongmyndBridge : IDisposable
    {
        private readonly string _host;
        private readonly int _wsPort, _tsPort, _base;
        private UdpClient _cmd, _ts, _out;
        private WebSocket _monitor, _control;
        private Timer _watch;
        private volatile bool _closing;
        private long _lastMonitor;
        private string _localIp;
        private bool _tsChecked;
        private long _freqKHz, _offsetKHz;
        private int _srKs;
        private static IPEndPoint StatusTo(int port) => new IPEndPoint(IPAddress.Loopback, port);

        public LongmyndBridge(string host, int wsPort, int tsPort, int basePort)
        {
            _host = host; _wsPort = wsPort; _tsPort = tsPort; _base = basePort;
        }

        public bool Start(out string error)
        {
            error = "";
            try
            {
                _out = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                _cmd = new UdpClient(new IPEndPoint(IPAddress.Loopback, _base + 21));
                _ts = new UdpClient(AddressFamily.InterNetwork);
                _ts.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _ts.Client.ReceiveBufferSize = 4 * 1024 * 1024;
                _ts.Client.Bind(new IPEndPoint(IPAddress.Any, _tsPort));
            }
            catch (Exception ex)
            {
                error = "The Longmynd bridge can't open its UDP ports (" + (_base + 21) + ", TS " + _tsPort + "): " + ex.Message +
                        ". Another program (or a Longmynd source in another copy of DATV-OT) may be using them.";
                Dispose();
                return false;
            }
            _localIp = CommonFunctions.PickLocalIp(CommonFunctions.determineIP(), _host) ?? "";
            new Thread(CommandLoop) { IsBackground = true, Name = "Longmynd bridge commands" }.Start();
            new Thread(TsLoop) { IsBackground = true, Name = "Longmynd bridge TS" }.Start();
            _monitor = NewSocket(true); _monitor.ConnectAsync();
            _control = NewSocket(false); _control.ConnectAsync();
            Interlocked.Exchange(ref _lastMonitor, Environment.TickCount);
            _watch = new Timer(Watch, null, 1000, 1000);
            Log.Information("Longmynd bridge: {Host}:{Ws} as a unit on base {Base}, TS from UDP {Ts} (this PC {Ip})", _host, _wsPort, _base, _tsPort, _localIp);
            return true;
        }

        private WebSocket NewSocket(bool monitor)
        {
            var ws = new WebSocket("ws://" + _host + ":" + _wsPort + "/ ", monitor ? "monitor" : "control");
            if (monitor)
            {
                ws.OnOpen += (s, e) => { _tsChecked = false; Interlocked.Exchange(ref _lastMonitor, Environment.TickCount); Log.Information("Longmynd bridge: monitor connected"); };
                ws.OnMessage += (s, e) => { Interlocked.Exchange(ref _lastMonitor, Environment.TickCount); try { OnMonitor(e.Data); } catch (Exception ex) { Log.Debug(ex, "Longmynd bridge: status"); } };
            }
            else ws.OnOpen += (s, e) => { Log.Information("Longmynd bridge: control connected"); Resend(); };
            return ws;
        }

        /// <summary>Every second: reconnect a closed socket, and report Search while Longmynd is silent.</summary>
        private void Watch(object state)
        {
            if (_closing) return;
            try
            {
                if (_control == null || _control.ReadyState == WebSocketState.Closed)
                { var old = _control; _control = NewSocket(false); try { old?.Close(); } catch { } _control.ConnectAsync(); }
                bool silent = unchecked(Environment.TickCount - Interlocked.Read(ref _lastMonitor)) > 5000;
                if (_monitor == null || _monitor.ReadyState == WebSocketState.Closed || silent)
                {
                    if (silent) Interlocked.Exchange(ref _lastMonitor, Environment.TickCount);
                    var old = _monitor; _monitor = NewSocket(true); try { old?.Close(); } catch { } _monitor.ConnectAsync();
                    SendStatus("Search", null);
                }
            }
            catch (Exception ex) { Log.Debug(ex, "Longmynd bridge: watch"); }
        }

        private void CommandLoop()
        {
            var from = new IPEndPoint(IPAddress.Any, 0);
            while (!_closing)
            {
                try
                {
                    string cmd = Encoding.ASCII.GetString(_cmd.Receive(ref from));
                    long freq = Field(cmd, "freq="), off = Field(cmd, "offset="), sr = Field(cmd, "srate=");
                    if (freq <= 0 || sr <= 0) continue;          // LNB supply etc.: not for a Longmynd
                    _freqKHz = freq; _offsetKHz = off < 0 ? 0 : off; _srKs = (int)sr;
                    Resend();
                }
                catch (Exception ex) { if (!_closing) { Log.Debug(ex, "Longmynd bridge: command"); Thread.Sleep(200); } }
            }
        }

        private static long Field(string s, string key)
        {
            int i = s.IndexOf(key, StringComparison.Ordinal);
            if (i < 0) return -1;
            i += key.Length;
            int j = i;
            while (j < s.Length && (char.IsDigit(s[j]) || s[j] == '-')) j++;
            long v;
            return long.TryParse(s.Substring(i, j - i), out v) ? v : -1;
        }

        /// <summary>Tune the Longmynd to the last frequency asked for (also when control reconnects).</summary>
        private void Resend()
        {
            if (_freqKHz <= 0 || _srKs <= 0) return;
            long ifKHz = _freqKHz > _offsetKHz ? _freqKHz - _offsetKHz : _freqKHz;
            var ws = _control;
            if (ws == null || ws.ReadyState != WebSocketState.Open) return;
            Log.Information("Longmynd bridge: tune {Freq} kHz (IF {If} kHz), {Sr} kS", _freqKHz, ifKHz, _srKs);
            ws.Send("C" + ifKHz + "," + _srKs);
        }

        private void OnMonitor(string data)
        {
            var mm = JsonConvert.DeserializeObject<opentuner.monitorMessage>(data);
            var rx = mm?.packet?.rx;
            if (rx == null) return;
            // Longmynd sends the TS to the address set last: tell it this PC, once per connection.
            if (!_tsChecked && _localIp.Length > 0 && (rx.ts_ip_addr != _localIp || rx.ts_ip_port != _tsPort))
            {
                var ws = _control;
                if (ws != null && ws.ReadyState == WebSocketState.Open)
                {
                    _tsChecked = true;
                    Log.Information("Longmynd bridge: TS went to {Addr}:{Port}, setting {Ip}:{Ts}", rx.ts_ip_addr, rx.ts_ip_port, _localIp, _tsPort);
                    ws.Send("U" + _localIp + ":" + _tsPort);
                }
            }
            else if (!_tsChecked) _tsChecked = rx.ts_ip_addr == _localIp && rx.ts_ip_port == _tsPort;

            string state = rx.demod_state >= 4 ? "DVB-S2" : rx.demod_state == 3 ? "DVB-S" : rx.demod_state >= 1 ? "Header" : "Search";
            SendStatus(state, mm);
        }

        private void SendStatus(string state, opentuner.monitorMessage mm)
        {
            if (_closing || _out == null) return;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.Append("$0,").Append(_base % 100 + 1).Append('\n');
            sb.Append("$1,").Append(state).Append('\n');
            var rx = mm?.packet?.rx;
            // Longmynd reports its IF: the downlink is the IF plus the LO (when the LO is below the band).
            long downKHz = rx != null && rx.frequency > 0 ? rx.frequency + (_freqKHz > _offsetKHz ? _offsetKHz : 0) : _freqKHz;
            if (downKHz > 0) sb.Append("$6,").Append((downKHz / 1000.0).ToString("0.000", inv)).Append('\n');
            int sr = rx != null && rx.symbolrate > 0 ? rx.symbolrate / 1000 : _srKs;
            if (sr > 0) sb.Append("$9,").Append(sr).Append('\n');
            if (rx != null)
            {
                sb.Append("$33,").Append(rx.rfport == 0 ? "TOP" : "BOTTOM").Append('\n');
                if (state != "Search")
                {
                    double mer = rx.mer / 10.0;
                    sb.Append("$12,").Append(mer.ToString("0.0", inv)).Append('\n');
                    uint mc = (uint)Math.Max(0, rx.modcod);
                    string name; double threshold;
                    if (state == "DVB-S2" && lookups.modcod_lookup_dvbs2.TryGetValue(mc, out name))
                    {
                        sb.Append("$18,").Append(name).Append('\n');
                        sb.Append("$19,").Append(rx.short_frame ? "Short" : "Long").Append('\n');
                        sb.Append("$20,").Append(rx.pilot_symbols ? "On" : "Off").Append('\n');
                        if (lookups.modcod_lookup_dvbs2_threshold.TryGetValue(mc, out threshold))
                            sb.Append("$30,").Append((mer - threshold).ToString("0.0", inv)).Append('\n');
                    }
                    else if (state == "DVB-S" && lookups.modcod_lookup_dvbs.TryGetValue(mc, out name))
                    {
                        sb.Append("$18,").Append(name).Append('\n');
                        if (lookups.modcod_lookup_dvbs_threshold.TryGetValue(mc, out threshold))
                            sb.Append("$30,").Append((mer - threshold).ToString("0.0", inv)).Append('\n');
                    }
                }
                var ts = mm.packet.ts;
                if (ts != null && (state == "DVB-S2" || state == "DVB-S"))
                {
                    if (!string.IsNullOrEmpty(ts.service_name)) sb.Append("$13,").Append(ts.service_name).Append('\n');
                    if (!string.IsNullOrEmpty(ts.service_provider_name)) sb.Append("$14,").Append(ts.service_provider_name).Append('\n');
                    sb.Append("$15,").Append(ts.null_ratio).Append('\n');
                }
            }
            try { byte[] b = Encoding.UTF8.GetBytes(sb.ToString()); _out.Send(b, b.Length, StatusTo(_base + 1)); }
            catch (Exception ex) { Log.Debug(ex, "Longmynd bridge: status send"); }
        }

        private void TsLoop()
        {
            var from = new IPEndPoint(IPAddress.Any, 0);
            var to = StatusTo(_base + 41);
            while (!_closing)
            {
                try
                {
                    byte[] b = _ts.Receive(ref from);
                    if (b.Length > 0) _out.Send(b, b.Length, to);
                }
                catch (Exception ex) { if (!_closing) { Log.Debug(ex, "Longmynd bridge: TS"); Thread.Sleep(100); } }
            }
        }

        public void Dispose()
        {
            _closing = true;
            try { _watch?.Dispose(); } catch { }
            foreach (var c in new[] { _cmd, _ts }) { try { c?.Close(); } catch { } }
            // Closing a websocket can wait for a connect still in flight: not on the caller's thread.
            var m = _monitor; var ctl = _control;
            ThreadPool.QueueUserWorkItem(_ => { try { m?.Close(); } catch { } try { ctl?.Close(); } catch { } });
            try { _out?.Close(); } catch { }
            Log.Information("Longmynd bridge stopped");
        }
    }
}
