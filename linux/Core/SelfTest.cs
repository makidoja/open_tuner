using System.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;

namespace OpenTuner.Linux.Core
{
    /// <summary>
    /// Protocol self-test run by CI (opentuner --selftest): status parsing,
    /// tune command format, discovery parsing and the TS pipe. No hardware.
    /// </summary>
    public static class SelfTest
    {
        private static StringBuilder _log;
        private static int _fail;

        public static int Run(string logPath)
        {
            _log = new StringBuilder();
            _fail = 0;
            Line("DATV-OT Linux self-test");

            // ---- status: two receivers in one packet, base port 9900 (ids 1 and 2)
            string packet =
                "$0,1\n$1,DVB-S2\n$6,10494.750\n$9,333\n$12,14.4\n$13,GB3VL.LINCOLN\n$14,BATC\n$18,QPSK 2/3\n$30,9.6\n$33,TOP\n$92,192.168.1.20:9941\n" +
                "$0,2\n$1,SEARCH\n$6,10499.250\n$9,333\n";
            var st = new[] { new ReceiverStatus(), new ReceiverStatus() };
            foreach (var u in StatusParser.Parse(packet, 9900, 2)) u.Value(st[u.Key]);
            Check("RX A locked DVB-S2", st[0].ScanState == 2 && st[0].Locked);
            Check("RX A frequency", st[0].FrequencyKHz == 10494750);
            Check("RX A SR", st[0].SymbolRate == 333);
            Check("RX A MER / margin", st[0].Mer == "14.4" && st[0].Margin == "9.6");
            Check("RX A service / provider", st[0].Service == "GB3VL.LINCOLN" && st[0].Provider == "BATC");
            Check("RX A modcod", st[0].Modcod == "QPSK 2/3");
            Check("RX A RF port top", st[0].RfPort == 0);
            Check("RX A TS target", st[0].TsAddress == "192.168.1.20" && st[0].TsPort == "9941");
            Check("RX B searching", st[1].ScanState == 0 && !st[1].Locked);
            Check("RX B frequency", st[1].FrequencyKHz == 10499250);

            // ---- partial batch must not clear earlier fields
            foreach (var u in StatusParser.Parse("$0,1\n$12,15.0\n", 9900, 2)) u.Value(st[u.Key]);
            Check("Partial packet keeps state", st[0].ScanState == 2 && st[0].Mer == "15.0" && st[0].Service == "GB3VL.LINCOLN");

            // ---- ids outside the configured receivers are ignored
            Check("Unknown receiver id ignored", StatusParser.Parse("$0,7\n$1,DVB-S2\n", 9900, 2).Count == 0);
            Check("Single-receiver mode ignores RX B", StatusParser.Parse("$0,2\n$1,DVB-S2\n", 9900, 1).Count == 0);

            // ---- base port 9800 -> receiver ids 1 and 2 still (9800 % 100 == 0); 9910 -> ids 11/12
            int count = 0;
            foreach (var u in StatusParser.Parse("$0,11\n$1,DVB-S\n", 9910, 2)) { count++; Check("Base 9910 maps id 11 to RX A", u.Key == 0); }
            Check("Base 9910 packet parsed", count == 1);

            // ---- demod state labels (firmware variants)
            Check("State DVB-S2", StatusParser.DecodeState("DVB-S2") == 2);
            Check("State DVB_S2 QPSK", StatusParser.DecodeState("dvb_s2 qpsk") == 2);
            Check("State DVB-S", StatusParser.DecodeState("DVB-S") == 3);
            Check("State DVB-S1 LOCK", StatusParser.DecodeState("DVB-S1 LOCK") == 3);
            Check("State HEADER", StatusParser.DecodeState("HEADER") == 1);
            Check("State LOST", StatusParser.DecodeState("lost") == 0);

            // ---- tune command identical to the Windows UDPSetFrequency format
            var s = new LinuxSettings();
            string cmd = PicoTunerIp.TuneCommand(s, 0, 10491500, 1500);
            Check("Tune command RX A", cmd == "[to@wh] rcv=1,freq=10491500,offset=9750000,srate=1500,fplug=A\n");
            s.RfPort[1] = 1;
            Check("Tune command RX B, input B", PicoTunerIp.TuneCommand(s, 1, 10499250, 333) == "[to@wh] rcv=2,freq=10499250,offset=9750000,srate=333,fplug=B\n");

            // ---- discovery broadcast parsing
            Check("Discovery uses sender address", PicoTunerIp.ParseBroadcastIp("PicoTuner", new IPEndPoint(IPAddress.Parse("192.168.1.91"), 9997)) == "192.168.1.91");
            Check("Discovery parses IP line", PicoTunerIp.ParseBroadcastIp("Name: PicoTuneWH\r\nIP address: 10.0.0.5\r\n", null) == "10.0.0.5");

            // ---- TS pipe
            var pipe = new TsPipe(1000);
            var data = new byte[700];
            for (int i = 0; i < data.Length; i++) data[i] = (byte)i;
            pipe.Write(data, 0, 700);
            pipe.Write(data, 0, 700);            // overflows: oldest 400 bytes dropped
            Check("TS pipe keeps newest data on overflow", pipe.Count == 1000);
            var outb = new byte[2000];
            int n = pipe.Read(outb, 0, 2000, 10);
            Check("TS pipe read", n == 1000 && outb[999] == data[699]);
            Check("TS pipe empty read times out", pipe.Read(outb, 0, 10, 20) == 0);
            pipe.Close();
            Check("TS pipe closed", pipe.Read(outb, 0, 10, 20) == -1);

            // ---- settings round trip with an atomic save into a temp HOME
            Check("Band plan has 3 segments", QoBandPlan.Segments.Length == 3);

            // ---- enhanced PicoTuneWH meters, constellation and TS statistics
            string enh = "$0,1\n$1,DVB-S2\n$12,12.0\n$30,7.5\n$40,232\n$41,120\n$42,1800\n$43,12000\n$44,300\n$7,3CC43CC4\n$8,3C3CC4C4\n$86,OFF\n";
            var e = new ReceiverStatus();
            foreach (var u in StatusParser.Parse(enh, 9900, 2)) if (u.Key == 0) u.Value(e);
            Check("Enhanced fields parsed", e.Enhanced && e.Ldi == 120 && e.Tmg == 1800 && e.Agc2 == 300 && e.Lnb == "OFF");
            Check("Lock LEDs from DSTATUS", e.CarrierLock && e.TimingLock && e.FullLock);
            Check("Constellation 4 points", e.Constellation != null && e.Constellation.GetLength(0) == 4 && (sbyte)e.Constellation[1, 0] == -60);
            Check("RF level in range", e.RfDbm <= -20 && e.RfDbm >= -110);
            Check("Standard firmware is IP mode", !st[0].Enhanced && st[0].CarrierLock && st[0].FullLock);
            // ---- two PicoTuners (Winter Hill mode): RX C/D on the second unit's ports
            var dual = new LinuxSettings { BasePort = 9900, SecondPicoTuner = true, SecondBasePort = 10000, Receivers = 2 };
            Check("Dual: 4 receivers", dual.ActiveReceivers == 4);
            Check("Dual: RX C is unit 2 local RX 1", PicoTunerIp.UnitOf(dual, 2) == 1 && PicoTunerIp.LocalOf(dual, 2) == 0 && PicoTunerIp.LocalOf(dual, 3) == 1);
            Check("Dual: RX B stays on unit 1", PicoTunerIp.UnitOf(dual, 1) == 0 && PicoTunerIp.LocalOf(dual, 1) == 1);
            Check("Dual: RX D tune command", PicoTunerIp.TuneCommand(dual, 3, 10499250, 333).StartsWith("[to@wh] rcv=2,freq=10499250,"));
            Check("Dual: RX A tune command", PicoTunerIp.TuneCommand(dual, 0, 10494750, 333).StartsWith("[to@wh] rcv=1,"));
            Check("Dual: base ports 100 apart", LinuxSettings.BasePortsCompatible(9900, 10000) && !LinuxSettings.BasePortsCompatible(9900, 9950));
            Check("Dual: LNB command", PicoTunerIp.LnbCommand(1, 18) == "[to@wh] vgy=HI");
            var unit2 = StatusParser.Parse("$0,2\n$1,DVB-S2\n$6,10499.250\n$9,333\n", 10000, 2);
            Check("Dual: unit 2 status id 2 -> local RX 2", unit2.Count > 0 && unit2.TrueForAll(u => u.Key == 1));

            // ---- BATC WinterHill (Raspberry Pi): one unit, receivers 1-4, own address / base port
            var whs = new LinuxSettings { ReceiverType = 2, WinterHillHost = "192.168.1.50", WinterHillBasePort = 9900,
                Host = "192.168.1.91", BasePort = 9800, SecondPicoTuner = true, SecondBasePort = 10000 };
            Check("WinterHill: 4 receivers, no second PicoTuner", whs.ActiveReceivers == 4 && !whs.DualPico);
            Check("WinterHill: its own address and base port", whs.IpHost == "192.168.1.50" && whs.IpBasePort == 9900);
            Check("WinterHill: RX D is receiver 4 on the one unit",
                PicoTunerIp.UnitOf(whs, 3) == 0 && PicoTunerIp.LocalOf(whs, 3) == 3 && PicoTunerIp.BasePortOf(whs, 0) == 9900);
            Check("WinterHill: RX D tune command rcv=4", PicoTunerIp.TuneCommand(whs, 3, 10499250, 333).StartsWith("[to@wh] rcv=4,freq=10499250,"));
            Check("WinterHill: RX D TS on 9944", PicoTunerIp.BasePortOf(whs, PicoTunerIp.UnitOf(whs, 3)) + 41 + PicoTunerIp.LocalOf(whs, 3) == 9944);
            var whStatus = StatusParser.Parse("$0,4\n$1,DVB-S2\n$6,10499.250\n$9,333\n", 9900, 4);
            Check("WinterHill: status id 4 -> RX D", whStatus.Count > 0 && whStatus.TrueForAll(u => u.Key == 3));
            Check("PicoTuner mode unaffected", new LinuxSettings { Host = "192.168.1.91", BasePort = 9800 }.IpBasePort == 9800);

            // ---- USB (RX A/B) + network receiver (RX C/D)
            var cs = new LinuxSettings { ReceiverType = 3, CombinedNetType = 0, Host = "192.168.1.91", BasePort = 9800,
                SecondPicoTuner = true, WinterHillHost = "192.168.1.50", WinterHillBasePort = 9900 };
            cs.FrequencyKHz[2] = 10497750; cs.SymbolRate[2] = 333; cs.RfPort[3] = 1; cs.LnbVoltage[2] = 18; cs.OffsetKHz[3] = 0;
            Check("Combined: 4 receivers, not two PicoTuners", cs.ActiveReceivers == 4 && !cs.DualPico && !cs.UsbMode && !cs.WinterHillMode);
            var net = CombinedSource.NetworkSettings(cs);
            Check("Combined: network side is a 2-RX PicoTuner on its own port", net.ReceiverType == 0 && !net.DualPico && net.ActiveReceivers == 2 &&
                net.IpHost == "192.168.1.91" && net.IpBasePort == 9800);
            Check("Combined: RX C/D tuning, LO, RF input, LNB are the network receiver's 1/2",
                net.FrequencyKHz[0] == 10497750 && net.SymbolRate[0] == 333 && net.RfPort[1] == 1 && net.LnbVoltage[0] == 18 && net.OffsetKHz[1] == 0);
            Check("Combined: RX C tunes the network receiver's rcv=1", PicoTunerIp.TuneCommand(net, 0, 10497750, 333).StartsWith("[to@wh] rcv=1,freq=10497750,"));
            Check("Combined: settings copy is separate", !ReferenceEquals(net.FrequencyKHz, cs.FrequencyKHz));
            cs.CombinedNetType = 2;
            var netWh = CombinedSource.NetworkSettings(cs);
            // ---- USB + USB: RX C / D from a second USB device, with its own meters
            var cu = new LinuxSettings { ReceiverType = 3, CombinedNetType = 1, UsbInterface = 2 };
            cu.FrequencyKHz[3] = 10499000; cu.LnbVoltage[3] = 13;
            var usb2 = CombinedSource.NetworkSettings(cu);
            Check("USB + USB: second device runs as a 2-RX USB receiver with RX C/D's settings",
                usb2.UsbMode && !usb2.CombinedMode && usb2.ActiveReceivers <= 2 && usb2.FrequencyKHz[1] == 10499000 && usb2.LnbVoltage[1] == 13);
            opentuner.ModernTunerDiagnostics.Unit = 1;
            opentuner.ModernTunerDiagnostics.UpdateSignalMeters(0, 4, 77, 66, -40, 95);
            opentuner.ModernTunerDiagnostics.Unit = 0;
            Check("USB + USB: second device's meters kept apart (RX C)",
                opentuner.ModernTunerDiagnostics.Get(2).Carrier == 77 && opentuner.ModernTunerDiagnostics.Get(0).Carrier != 77);
            opentuner.ModernTunerDiagnostics.Reset(1);

            // ---- The bundled libmpv (FFmpeg 9.1) loads and decodes H.266
            if (System.IO.File.Exists(OpenTuner.Linux.Player.Mpv.BundledPath))
            {
                string detail; bool vvc;
                try { vvc = OpenTuner.Linux.Player.Mpv.ProbeVvc(out detail); }
                catch (Exception ex) { vvc = false; detail = ex.GetType().Name + ": " + ex.Message; }
                Check("Bundled MPV loads and has the H.266 decoder (" + detail + ")",
                    vvc && OpenTuner.Linux.Player.Mpv.Source == "bundled");
            }

            {
                // Two PicoTuners both on 9900 at power-up: the second gets "bip=10000"
                var ds = new LinuxSettings { ReceiverType = 0, SecondPicoTuner = true, BasePort = 9900, SecondBasePort = 10000, SecondHost = "192.168.1.92" };
                var dp = new PicoTunerIp();
                dp.UseSettingsForTest(ds);
                var sent = new List<string>();
                dp.ControlSent += (addr, cmd) => sent.Add(addr + " " + cmd);
                dp.InjectBroadcast("192.168.1.91", "PicoTuner WH\nBase IP port 9900\n");
                dp.InjectBroadcast("192.168.1.92", "PicoTuner WH\nBase IP port 9900\n");
                Check("Two PicoTuners on 9900: the second is moved to 10000", sent.Count == 1 && sent[0] == "192.168.1.92 [to@wh] bip=10000");
                dp.InjectBroadcast("192.168.1.92", "PicoTuner WH\nBase IP port 10000\n");
                dp.InjectBroadcast("192.168.1.91", "PicoTuner WH\nBase IP port 9900\n");
                Check("Once moved, nothing more is sent", sent.Count == 1);
            }

            {
                // ---- Network streams: BATC list parsing and the window state
                string json = "{\"members\":[{\"stream_title\":\"G8GKQ\",\"stream_output_url\":\"g8gkq\",\"stream_listed\":\"1\",\"stream_description\":\"Portsdown\"}," +
                              "{\"stream_title\":\"NoUrl\",\"stream_listed\":\"1\"}]," +
                              "\"repeaters\":[{\"stream_title\":\"GB3FV\",\"stream_output_url\":\"gb3fv\",\"active\":\"1234\",\"stream_listed\":\"1\"," +
                              "\"stream_description\":\"<h1><span>GB3FV &amp; friends</span></h1><p>second line</p>\"}],\"events\":[]}";
                var parsed = BatcDirectory.Parse(json);
                Check("BATC list: streams without a URL are left out", parsed.Count == 2);
                Check("BATC list: live first, RTMP URL", parsed[0].Title == "GB3FV" && parsed[0].Live && parsed[0].Url == "rtmp://rtmp.batc.org.uk/live/gb3fv");
                Check("BATC list: HTML description shown as text", parsed[0].ShortDescription == "GB3FV & friends");
                Check("BATC list: member group", parsed[1].Group == "Member" && !parsed[1].Live);

                var mix = new LinuxSettings { ReceiverType = 1, UsbDetectedReceivers = 2, StreamExtraWindows = 2 };
                Check("Mixed: 2 receivers + 2 stream windows = 4 on screen, C/D streams",
                    mix.ActiveReceivers == 2 && mix.ScreenWindows == 4 && !mix.IsStreamWindow(0) && !mix.IsStreamWindow(1) && mix.IsStreamWindow(2) && mix.IsStreamWindow(3));
                mix.StreamOverride[1] = true;
                Check("Mixed: a receiver window switched to a stream", mix.IsStreamWindow(1) && !mix.IsStreamWindow(0));
                var mix1 = new LinuxSettings { ReceiverType = 1, UsbDetectedReceivers = 1, StreamExtraWindows = 1 };
                Check("Mixed: 1 receiver + 1 stream = 2 windows", mix1.ScreenWindows == 2 && mix1.IsStreamWindow(1));
                var wh4 = new LinuxSettings { ReceiverType = 2, StreamExtraWindows = 2 };
                Check("Mixed: 4 receivers leave no room for extra stream windows", wh4.ScreenWindows == 4 && !wh4.IsStreamWindow(3));
                var ns = new LinuxSettings { ReceiverType = 4, StreamWindows = 2 };
                Check("Network streams: windows from the setting", ns.StreamMode && ns.ActiveReceivers == 2);
                var streams = new NetworkStreamSource { SaveSettings = () => { } };
                var locks = new List<string>();
                streams.LockChanged += (rx, on) => locks.Add(rx + (on ? "+" : "-"));
                streams.Start(ns);
                streams.Play(1, new StreamEntry("GB3FV", "rtmp://rtmp.batc.org.uk/live/gb3fv"), true);
                Check("Network streams: play starts the window", locks.LastOrDefault() == "1+" && streams.State(1) == "Connecting" && ns.StreamRecent.Count == 1);
                streams.MarkPlaying(1, "h264", "1280 x 720", "");
                Check("Network streams: picture up = playing", streams.State(1) == "Playing" && streams.GetStatus(1).StreamState == "Playing");
                streams.Ended(1);
                Check("Network streams: a dropped stream waits to reconnect", streams.State(1).StartsWith("Offline") && locks.LastOrDefault() == "1-");
                int saves = 0;
                var favSettings = new LinuxSettings();
                var fav = new NetworkStreamSource { SaveSettings = () => saves++ };
                fav.Bind(favSettings);
                fav.ToggleFavourite("rtmp://rtmp.batc.org.uk/live/gb3fv");
                bool added = fav.IsFavourite("RTMP://rtmp.batc.org.uk/live/GB3FV");
                fav.ToggleFavourite("rtmp://rtmp.batc.org.uk/live/gb3fv");
                Check("Network streams: favourite on and off, saved each time", added && !fav.IsFavourite("rtmp://rtmp.batc.org.uk/live/gb3fv") && saves == 2);
                streams.StopWindow(1);
                Check("Network streams: stop clears the window", streams.Assigned(1) == null && streams.State(1) == "Idle");
                streams.Stop();
            }

            var sdrS = new LinuxSettings { ReceiverType = 5, SdrReceivers = 3, WinterHillHost = "192.168.1.50", SdrDevice = 1, SdrRollOff = 2 };
            Check("SDR: a Winter Hill on this PC with its own receivers", sdrS.SdrMode && sdrS.WinterHillMode && sdrS.UsesWinterHill &&
                sdrS.IpHost == "127.0.0.1" && sdrS.IpBasePort == 9900 && sdrS.ActiveReceivers == 3 && sdrS.WinterHillHost == "192.168.1.50");
            var sdrArgs = string.Join(" ", SdrService.Arguments(sdrS));
            Check("SDR: command line", sdrArgs == "--sdr sdrplay --receivers 3 --roll-off 0.20 --base 9900 --lna-state 2");
            Check("SDR: gain for other SDRs", string.Join(" ", SdrService.Arguments(new LinuxSettings { ReceiverType = 5, SdrDevice = 2, SdrGain = 30 }))
                .EndsWith("--gain 30"));
            {
                string tmp = Path.Combine(Path.GetTempPath(), "datvot-sdr-settings-test.json");
                var keep = new LinuxSettings { ReceiverType = 5, SdrDevice = 1, SdrReceivers = 4 };
                File.WriteAllText(tmp, JsonSerializer.Serialize(keep));
                var back = JsonSerializer.Deserialize<LinuxSettings>(File.ReadAllText(tmp));
                back.Normalise();
                Check("SDR: receiver type survives a restart", back.ReceiverType == 5 && back.SdrReceivers == 4 && back.ActiveReceivers == 4);
                try { File.Delete(tmp); } catch { }
            }
            {
                // Stream output: odd-sized pieces leave as whole 7-packet (1316-byte) datagrams.
                var rxSock = new System.Net.Sockets.UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                int port = ((IPEndPoint)rxSock.Client.LocalEndPoint).Port;
                var outp = new UdpTsOutput();
                string err;
                bool ok = outp.Start("127.0.0.1", port, out err);
                var tsData = new byte[3000];
                for (int i = 0; i < tsData.Length; i++) tsData[i] = (byte)i;
                var tapped = new TsPipe(10000);
                tapped.Tap = (pp, d, o, n) => outp.Write(d, o, n);
                tapped.Write(tsData, 0, 1000); tapped.Write(tsData, 1000, 1700); tapped.Write(tsData, 2700, 300);
                rxSock.Client.ReceiveTimeout = 2000;
                var from = new IPEndPoint(IPAddress.Any, 0);
                byte[] d1 = null, d2 = null;
                try { d1 = rxSock.Receive(ref from); d2 = rxSock.Receive(ref from); } catch { }
                Check("Stream output: TS by UDP in 1316-byte datagrams, in order", ok && d1 != null && d2 != null &&
                    d1.Length == 1316 && d2.Length == 1316 && d1[0] == 0 && d2[0] == (byte)(1316 & 0xFF) && outp.BytesSent == 2632);
                outp.Stop(); rxSock.Dispose();
                Check("Stream output: a bad address is refused", !outp.Start("not-an-ip", 5000, out err) && err != null);
            }
            Check("BATC WinterHill is not SDR", !whs.SdrMode && whs.IpHost == "192.168.1.50");
            // ---- up to 8 receivers: two PicoTuners and a third unit (as the Windows 2.0.0)
            var eight = new LinuxSettings { ReceiverType = 0, SecondPicoTuner = true, ThirdUnitKind = 2, ThirdUnitSdrReceivers = 4 };
            eight.Normalise();
            Check("8 RX: two PicoTuners + SDR are 8 receivers in 4 x 2 tiles", eight.ActiveReceivers == 8 && eight.ScreenWindows == 8 &&
                eight.FrequencyKHz.Length == 8 && eight.Volume.Length == 8 && eight.UdpOutPort[7] == 5007);
            Check("8 RX: RX E-H are the third unit at base 10100", PicoTunerIp.UnitCount(eight) == 3 && PicoTunerIp.UnitOf(eight, 4) == 2 &&
                PicoTunerIp.LocalOf(eight, 5) == 1 && PicoTunerIp.UnitOf(eight, 3) == 1 && PicoTunerIp.LocalOf(eight, 3) == 1 &&
                PicoTunerIp.BasePortOf(eight, 2) == 10100 && PicoTunerIp.FirstOf(eight, 2) == 4 && SdrService.SdrBase(eight) == 10100);
            Check("8 RX: RX G tunes the third unit's receiver 3",
                PicoTunerIp.TuneCommand(eight, 6, 10493250, 333).StartsWith("[to@wh] rcv=3,", StringComparison.Ordinal));
            var six = new LinuxSettings { ReceiverType = 0, ThirdUnitKind = 1, ThirdUnitHost = "192.168.1.60" };
            six.Normalise();
            Check("8 RX: one PicoTuner + Winter Hill are RX A-F", six.ActiveReceivers == 6 && PicoTunerIp.FirstOf(six, 1) == 2 &&
                PicoTunerIp.UnitOf(six, 2) == 1 && PicoTunerIp.LocalOf(six, 2) == 0 && PicoTunerIp.UnitOf(six, 1) == 0 && !six.ThirdUnitSdr);
            // ---- up to 4 SDRs, each its own band (as Windows 2.0.21)
            var sdrs = new LinuxSettings { ReceiverType = 5, SdrReceivers = 2, SdrBasePort = 9900,
                SdrMoreEnabled = new[] { true, false, true }, SdrMoreReceivers = new[] { 1, 4, 3 }, SdrMoreDevice = new[] { 0, 0, 0 }, SdrMoreIndex = new[] { 0, 0, 1 } };
            sdrs.Normalise();
            Check("SDRs: SDR 1 (2 RX) + SDR 2 (1) + SDR 4 (3) are 6 receivers in 3 units", sdrs.ActiveReceivers == 6 && PicoTunerIp.UnitCount(sdrs) == 3 &&
                PicoTunerIp.FirstOf(sdrs, 1) == 2 && PicoTunerIp.FirstOf(sdrs, 2) == 3 && PicoTunerIp.UnitOf(sdrs, 4) == 2 && PicoTunerIp.LocalOf(sdrs, 4) == 1);
            Check("SDRs: each its own base port (row 3 is base + 300)", PicoTunerIp.BasePortOf(sdrs, 0) == 9900 && PicoTunerIp.BasePortOf(sdrs, 1) == 10000 &&
                PicoTunerIp.BasePortOf(sdrs, 2) == 10200 && PicoTunerIp.TuneCommand(sdrs, 5, 437000, 333).StartsWith("[to@wh] rcv=3,", StringComparison.Ordinal));
            var moreArgs = string.Join(" ", SdrService.MoreArguments(sdrs, 2));
            Check("SDRs: SDR 4's script is the 2nd RTL-SDR, 3 RX, base 10200", moreArgs.Contains("--sdr rtl") && moreArgs.Contains("--receivers 3") &&
                moreArgs.Contains("--base 10200") && moreArgs.Contains("--device-index 1"));
            var sdrCap = new LinuxSettings { ReceiverType = 5, SdrReceivers = 4, SdrMoreEnabled = new[] { true, true, true }, SdrMoreReceivers = new[] { 4, 4, 4 } };
            sdrCap.Normalise();
            Check("SDRs: 8 receivers at most", sdrCap.ActiveReceivers == 8 && sdrCap.SdrUnitReceivers(3) == 0);
            var noThird = new LinuxSettings { ReceiverType = 2, ThirdUnitKind = 1 };
            noThird.Normalise();
            Check("8 RX: the third unit only goes with the PicoTuner type", !noThird.ThirdUnit && noThird.ActiveReceivers == 4);
            Check("Combined: network side can be a BATC WinterHill", cs.UsesWinterHill && netWh.WinterHillMode &&
                netWh.IpHost == "192.168.1.50" && netWh.IpBasePort == 9900 && netWh.ActiveReceivers == 2);

            Check("Broadcast base port", PicoTunerIp.ParseBroadcastBasePort("PicoTuner WH\nBase IP port 10000\n") == 10000
                && PicoTunerIp.ParseBroadcastBasePort("Base IP port: 9900") == 9900 && PicoTunerIp.ParseBroadcastBasePort("IP address: 1.2.3.4") == 0);
            Check("Valid PicoTuner base ports", PicoTunerIp.ValidPicoBasePort(9900) && PicoTunerIp.ValidPicoBasePort(10014)
                && !PicoTunerIp.ValidPicoBasePort(9950) && !PicoTunerIp.ValidPicoBasePort(9901));
            var probe = new PicoTunerIp();
            probe.InjectBroadcast("192.168.1.92", "Base IP port 10000");
            Check("Broadcast recorded with base port", probe.DetectedDevices().Count == 1 && probe.DetectedDevices()[0].BasePort == 10000);

            // ---- Quick Tune auto scan / rotate (Windows rules)
            {
                var scan = new AutoScan();
                var tuned = new List<KeyValuePair<int, long>>();
                scan.TuneRequested += (r, khz, sr) => tuned.Add(new KeyValuePair<int, long>(r, khz));
                var sigs = new List<ScanSignal> { new ScanSignal(10491.5, 1.5), new ScanSignal(10494.75, 0.333), new ScanSignal(10497.0, 0.333) };
                var stat = new ReceiverStatus[4];
                var khzNow = new long[] { 10491500, 10491500, 10491500, 10491500 };
                var t0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
                scan.SetEnabled(0, true);
                scan.SetEnabled(1, true);
                scan.Tick(t0, true, 2, sigs, stat, khzNow);
                Check("Auto scan waits first", tuned.Count == 0 && scan.State[0] == "WAIT");
                scan.Tick(t0.AddSeconds(11), true, 2, sigs, stat, khzNow);
                Check("Auto scan tunes RX A and B to different signals, never the beacon",
                    tuned.Count == 2 && tuned[0].Value == 10494750 && tuned[1].Value == 10497000);
                stat[0] = new ReceiverStatus { ScanState = 2, FrequencyKHz = 10494750, SymbolRate = 333 };
                scan.Tick(t0.AddSeconds(14), true, 2, sigs, stat, khzNow);
                Check("Auto scan keeps a lock", scan.State[0] == "LOCKED");
                scan.Tick(t0.AddSeconds(16), false, 2, sigs, stat, khzNow);
                Check("Auto scan waits for receiver", scan.State[0] == "WAITING FOR RX");

                var rot = new AutoScan();
                var rt = new List<long>();
                rot.TuneRequested += (r, khz, sr) => rt.Add(khz);
                rot.SetRotate(0, true);
                Check("Rotate turns Auto Scan on", rot.Enabled[0]);
                var at = new long[] { 10494750, 0, 0, 0 };
                rot.Tick(t0, true, 1, sigs, new ReceiverStatus[4], at);
                Check("Rotate counts down", rot.State[0].StartsWith("ROTATE ", StringComparison.Ordinal) && rt.Count == 0);
                rot.Tick(t0.AddSeconds(31), true, 1, sigs, new ReceiverStatus[4], at);
                Check("Rotate moves on after 30 s", rt.Count == 1 && rt[0] == 10497000);

                // A station changes its symbol rate on the same frequency (SrFollow): sr = the rate it now has.
                Func<int[], double, bool, int, string, int, List<string>> follow = (tunedSr, sr, rotate, seconds, demod, band) =>
                {
                    var f = new AutoScan();
                    f.Band[0] = band;
                    var got = new List<string>();
                    f.TuneRequested += (r, khz, ks) => { got.Add(khz + "/" + ks); tunedSr[r] = ks; };
                    if (rotate) f.SetRotate(0, true); else f.SetEnabled(0, true);
                    var seen = new List<ScanSignal> { new ScanSignal(10494.76, sr), new ScanSignal(10497.0, 0.333) };
                    var fs = new ReceiverStatus[4];
                    if (demod == "locked") fs[0] = new ReceiverStatus { ScanState = 2, FrequencyKHz = 10494750, SymbolRate = 333 };
                    for (int t = 0; t <= seconds; t++) f.Tick(t0.AddSeconds(t), true, 1, seen, fs, at, tunedSr);
                    return got;
                };
                var fo = follow(new[] { 333, 0, 0, 0 }, 0.5, false, 7, "", 0);
                Check("Auto scan follows a changed symbol rate", fo.Count == 1 && fo[0] == "10494760/500");
                fo = follow(new[] { 333, 0, 0, 0 }, 0.5, true, 20, "", 0);
                Check("Rotate follows a changed symbol rate, once", fo.Count == 1 && fo[0] == "10494760/500");
                Check("A lock is never retuned for another rate", follow(new[] { 333, 0, 0, 0 }, 0.5, false, 30, "locked", 0).Count == 0);
                Check("The same rate, or a typed one near it, is not a change",
                    follow(new[] { 333, 0, 0, 0 }, 0.333, true, 20, "", 0).Count == 0 && follow(new[] { 360, 0, 0, 0 }, 0.333, true, 20, "", 0).Count == 0);
                fo = follow(new[] { 333, 0, 0, 0 }, 1.5, false, 12, "", 2);
                Check("NARROW does not follow to a wide rate", fo.Count == 1 && fo[0] == "10497000/333");
                Check("A wide neighbour is not the station", !opentuner.SrFollow.SameStation(10495.3, 1.5, 10494.75));
            }
            {
                Check("Signal reports recognised for HIDE REPORTS", OpenTuner.Linux.UI.ChatWindow.IsSignalReport("SigReport: PA3ETK/PA3ETK - D4,2 - (8,3 dB)")
                    && OpenTuner.Linux.UI.ChatWindow.IsSignalReport("@M0CKE sigreport: 5.2") && !OpenTuner.Linux.UI.ChatWindow.IsSignalReport("Thanks for report Ohan"));
            }

            var rep = new ReceiverStatus { ScanState = 2, Service = "A71A", Provider = "QARS", Margin = "5.2", Mer = "9.9", SymbolRate = 1500, FrequencyKHz = 10491500 };
            Check("Signal report (old template)", OpenTuner.Linux.UI.ChatWindow.BuildReport(LinuxSettings.OldDefaultSigReport, rep, "1.2")
                == "SigReport: A71A/QARS - D5.2 - (9.9 dB) - 1500 - 10491.500 - Dish: 1.2m");
            rep.Modcod = "QPSK 2/3"; rep.VideoType = "H.265"; rep.TsErrors = 3;
            Check("Signal report with MODCOD, video type and TS errors", OpenTuner.Linux.UI.ChatWindow.BuildReport(LinuxSettings.DefaultSigReport, rep, "1.2")
                == "SigReport: A71A/QARS - D5.2 - (9.9 dB) - QPSK 2/3 - H.265 - 1500 - 10491.500 - TS err: 3 - Dish: 1.2m");
            Check("Old default signal report template is upgraded",
                new Func<bool>(() => { var ls = new LinuxSettings { ChatSigReport = LinuxSettings.OldDefaultSigReport }; ls.Normalise(); return ls.ChatSigReport == LinuxSettings.DefaultSigReport; })());
            {
                // TS errors: a lost packet (CC jump) and a TEI packet; duplicates and null packets don't count
                var errStats = new TsStats();
                byte[] pk = new byte[188 * 6];
                int[] ccs = { 0, 1, 1, 3, 4 };   // 1 repeated (duplicate, OK), 2 missing (error)
                for (int k = 0; k < 5; k++) { int i = k * 188; pk[i] = 0x47; pk[i + 1] = 0x01; pk[i + 2] = 0x00; pk[i + 3] = (byte)(0x10 | ccs[k]); }
                pk[5 * 188] = 0x47; pk[5 * 188 + 1] = 0x81; pk[5 * 188 + 2] = 0x00; pk[5 * 188 + 3] = 0x15;   // TEI set
                errStats.AddPackets(pk, 0, 6);
                Check("TS errors: CC jump and TEI counted, duplicate not", errStats.Errors == 2);
                errStats.ResetErrors();
                Check("TS errors reset at tune", errStats.Errors == 0);
            }

            // ---- MiniTiouner USB: TS alignment, SDT / PMT, default RF inputs
            {
                var insp = new TsInspector();
                var st2 = new TsStats();
                var pkts = new List<byte>();
                pkts.AddRange(new byte[] { 0x11, 0x22, 0x33 });                       // junk before the first sync
                pkts.AddRange(Packet(0x0000, new byte[] { 0x00, 0xB0, 0x0D, 0x00, 0x01, 0xC1, 0x00, 0x00, 0x00, 0x01, 0xE1, 0x00, 0, 0, 0, 0 }));
                pkts.AddRange(Packet(0x0100, new byte[] { 0x02, 0xB0, 0x17, 0x00, 0x01, 0xC1, 0x00, 0x00, 0xE1, 0x01, 0xF0, 0x00,
                    0x24, 0xE1, 0x01, 0xF0, 0x00, 0x0F, 0xE1, 0x02, 0xF0, 0x00, 0, 0, 0, 0 }));
                var sdt = new List<byte> { 0x42, 0xF0, 0x00, 0x00, 0x01, 0xC1, 0x00, 0x00, 0x00, 0x01, 0xFF, 0x00, 0x01, 0xFC, 0x80, 0x00 };
                byte[] prov = Encoding.ASCII.GetBytes("BATC"), name = Encoding.ASCII.GetBytes("GB3HV");
                var desc = new List<byte> { 0x48, (byte)(3 + prov.Length + name.Length), 0x01, (byte)prov.Length };
                desc.AddRange(prov); desc.Add((byte)name.Length); desc.AddRange(name);
                sdt[15] = (byte)desc.Count; sdt.AddRange(desc); sdt.AddRange(new byte[] { 0, 0, 0, 0 });
                sdt[2] = (byte)(sdt.Count - 3);
                pkts.AddRange(Packet(0x0011, sdt.ToArray()));
                pkts.AddRange(Packet(0x1FFF, new byte[0]));
                var bytes = pkts.ToArray();
                insp.Feed(bytes, 100, st2);                                            // split across two reads
                var rest = new byte[bytes.Length - 100];
                Array.Copy(bytes, 100, rest, 0, rest.Length);
                insp.Feed(rest, rest.Length, st2);
                Check("TS inspector: SDT service / provider", insp.Service == "GB3HV" && insp.Provider == "BATC");
                Check("TS inspector: PMT H.265 / AAC", insp.Video == "H.265" && insp.Audio == "AAC");
                System.Threading.Thread.Sleep(600);
                st2.Tick();
                Check("TS inspector: unaligned packets counted (1 null of 4)", Math.Abs(st2.NullPercent - 25) < 0.1);
                var us = new LinuxSettings { UsbDefaultRfInput = 2 };
                Check("Default RF inputs (RX A on B, RX B on A)", us.DefaultRfPort(0) == 1 && us.DefaultRfPort(1) == 0);
                us.ReceiverType = 1; us.UsbDetectedReceivers = 2;
                Check("USB mode receiver count", us.ActiveReceivers == 2);
                Check("USB access rule lists FTDI and PicoTuner",
                    OpenTuner.Linux.Core.Usb.UsbAccess.RuleText(null).Contains("0403") && OpenTuner.Linux.Core.Usb.UsbAccess.RuleText(null).Contains("PicoTuner"));
            }

            {
                string release = "{\"name\":\"OpenTuner M0CKE for Linux 0.2.1-beta (beta build 42)\",\"published_at\":\"2026-12-01T18:00:00Z\"," +
                    "\"body\":\"Latest build.\\n\\nCommit: 0123456789abcdef0123456789abcdef01234567\\nBuild: 42\"," +
                    "\"assets\":[{\"name\":\"OpenTuner-M0CKE-0.2.1-beta-x86_64.AppImage\",\"browser_download_url\":\"https://x/a\"}," +
                    "{\"name\":\"OpenTuner-M0CKE-0.2.1-beta-Linux-Install.run\",\"browser_download_url\":\"https://x/run\"}]}";
                var u = Updater.Parse(release);
                Check("Update release parsed (commit, installer)", u != null && u.Commit.StartsWith("0123456") && u.InstallerUrl == "https://x/run");
                // CI builds must carry their commit, or the updater treats them as local builds.
                string sha = Environment.GetEnvironmentVariable("GITHUB_SHA");
                if (!string.IsNullOrEmpty(sha))
                    Check("Build carries its commit (" + Updater.Version + "+" + Updater.Short(Updater.Commit) + ")",
                        Updater.Commit.Length > 0 && sha.StartsWith(Updater.Commit, StringComparison.OrdinalIgnoreCase));
            }

            var ts = new TsStats();
            var pkt = new byte[188 * 7];
            for (int i = 0; i < 7; i++) { pkt[i * 188] = 0x47; if (i < 2) { pkt[i * 188 + 1] = 0x1F; pkt[i * 188 + 2] = 0xFF; } }
            ts.Add(pkt, pkt.Length);
            System.Threading.Thread.Sleep(600);
            ts.Tick();
            Check("TS stats null % (2 of 7)", Math.Abs(ts.NullPercent - 200.0 / 7) < 0.1 && ts.Kbps > 0 && ts.UsefulKbps < ts.Kbps);

            // ---- EIT present/following (programme guide, as DATV-TX sends it): now with a UTF-8 title
            // in a short event descriptor, next with its text in an extended event descriptor.
            {
                byte[] Eit(int section, string title, string text, bool extended, int hh, int mm)
                {
                    var t = new System.Collections.Generic.List<byte> { 0x15 };
                    t.AddRange(Encoding.UTF8.GetBytes(title));
                    byte[] tx = Encoding.ASCII.GetBytes(text);
                    var d = new System.Collections.Generic.List<byte> { 0x4D, 0, (byte)'e', (byte)'n', (byte)'g', (byte)t.Count };
                    d.AddRange(t);
                    if (extended) d.Add(0);
                    else { d.Add((byte)tx.Length); d.AddRange(tx); }
                    d[1] = (byte)(d.Count - 2);
                    if (extended)
                    {
                        var x = new System.Collections.Generic.List<byte> { 0x4E, 0, 0x00, (byte)'e', (byte)'n', (byte)'g', 0, (byte)tx.Length };
                        x.AddRange(tx);
                        x[1] = (byte)(x.Count - 2);
                        d.AddRange(x);
                    }
                    int mjd = (int)(new DateTime(2026, 12, 24) - new DateTime(1858, 11, 17)).TotalDays;
                    var sec = new System.Collections.Generic.List<byte> { 0x4E, 0, 0, 0x00, 0x01, 0xC1, (byte)section, 1, 0x0F, 0xFF, 0x00, 0x01, 1, 0x4E,
                        0x00, (byte)(section + 1), (byte)(mjd >> 8), (byte)mjd, (byte)(((hh / 10) << 4) | (hh % 10)), (byte)(((mm / 10) << 4) | (mm % 10)), 0x00,
                        0x00, 0x30, 0x00, (byte)(0x80 | (d.Count >> 8)), (byte)d.Count };
                    sec.AddRange(d);
                    sec.AddRange(new byte[4]);                       // CRC (not checked here)
                    int len = sec.Count - 3;
                    sec[1] = (byte)(0xF0 | (len >> 8)); sec[2] = (byte)len;
                    return Packet(0x12, sec.ToArray());
                }
                var psi = new TsPsi();
                psi.Feed(Eit(0, "Shack tour – 10 GHz", "Live from the shack", false, 23, 45), 0);
                psi.Feed(Eit(1, "Test card", "Back soon with more from the shack", true, 0, 15), 0);
                Check("EIT now title (UTF-8)", psi.Now.Title == "Shack tour – 10 GHz");
                Check("EIT now text", psi.Now.Text == "Live from the shack");
                Check("EIT now start / length", psi.Now.StartUtc == new DateTime(2026, 12, 24, 23, 45, 0, DateTimeKind.Utc) && psi.Now.Duration == TimeSpan.FromMinutes(30));
                Check("EIT next title / extended text", psi.Next.Title == "Test card" && psi.Next.Text == "Back soon with more from the shack");
            }

            Line(_fail == 0 ? "ALL PASSED" : _fail + " FAILED");
            try { File.WriteAllText(logPath, _log.ToString()); } catch { }
            Console.Write(_log.ToString());
            return _fail == 0 ? 0 : 1;
        }

        private static void Check(string name, bool ok)
        {
            if (!ok) _fail++;
            Line((ok ? "PASS  " : "FAIL  ") + name);
        }

        private static void Line(string s) { _log.AppendLine(s); }

        /// <summary>A 188-byte TS packet with payload unit start and a zero pointer field.</summary>
        private static byte[] Packet(int pid, byte[] section)
        {
            var p = new byte[188];
            for (int i = 0; i < 188; i++) p[i] = 0xFF;
            p[0] = 0x47; p[1] = (byte)(0x40 | (pid >> 8)); p[2] = (byte)pid; p[3] = 0x10; p[4] = 0x00;
            Array.Copy(section, 0, p, 5, section.Length);
            return p;
        }

        /// <summary>
        /// CI: feed a TS file through the receiver path (TsPipe -> Av1PipeReader), write what the
        /// player would get, then play that with libmpv. AV1 must come out as Matroska and decode.
        /// </summary>
        public static int Av1File(string tsPath, string outPath, bool expectTs = false, string expectAudio = "aac")
        {
            byte[] ts = System.IO.File.ReadAllBytes(tsPath);
            var pipe = new TsPipe(64 * 1024 * 1024);
            var reader = new Av1PipeReader(pipe);
            var writer = new System.Threading.Thread(() =>
            {
                for (int i = 0; i < ts.Length; i += 188 * 7)
                {
                    pipe.Write(ts, i, Math.Min(188 * 7, ts.Length - i));
                    if ((i / (188 * 7)) % 50 == 0) System.Threading.Thread.Sleep(1);
                }
            });
            writer.Start();
            var output = new System.IO.MemoryStream();
            var buf = new byte[65536];
            int idle = 0;
            while (idle < 10)
            {
                int n = reader.Read(buf, 0, buf.Length, 200);
                if (n > 0) { output.Write(buf, 0, n); idle = 0; }
                else if (!writer.IsAlive && pipe.Count == 0) idle++;
            }
            System.IO.File.WriteAllBytes(outPath, output.ToArray());
            byte[] head = output.ToArray();
            bool mkv = head.Length > 4 && head[0] == 0x1A && head[1] == 0x45 && head[2] == 0xDF && head[3] == 0xA3;
            Console.WriteLine("AV1 detected: " + reader.IsAv1 + ", output " + head.Length + " bytes, Matroska: " + mkv);
            string play = "";
            try { play = OpenTuner.Linux.Player.Mpv.PlayFileProbe(outPath, 4); }
            catch (Exception ex) { play = "mpv: " + ex.Message; }
            Console.WriteLine("mpv: " + play);
            bool decoded = play.Contains("codec=") && play.IndexOf("av1", StringComparison.OrdinalIgnoreCase) >= 0
                           && !play.Contains("frames= ") && !play.EndsWith("frames=");
            int frames = 0;
            var m = System.Text.RegularExpressions.Regex.Match(play, @"frames=(\d+)");
            if (m.Success) frames = int.Parse(m.Groups[1].Value);
            // A decoded picture has a pixel format, and playback time moves.
            var pf = System.Text.RegularExpressions.Regex.Match(play, @"pixfmt=(\S+)");
            var tm = System.Text.RegularExpressions.Regex.Match(play, @"time=([0-9.]+)");
            double t = tm.Success ? double.Parse(tm.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
            bool ok = reader.IsAv1 && mkv && decoded && (frames > 10 || (pf.Success && t > 1.0));
            if (expectTs)
            {
                // Not AV1: the receiver TS must reach the player byte for byte, and play.
                bool same = head.Length == ts.Length && head.AsSpan().SequenceEqual(ts);
                Console.WriteLine("pass-through unchanged: " + same);
                ok = !reader.IsAv1 && same && pf.Success && t > 1.0;
            }
            // The PIDs tab reads the same stream: FFmpeg's defaults are PMT 0x1000, video 0x100,
            // audio 0x101, TS ID 1, original network ID 0xFF01, service 1.
            var psi = new TsPsi();
            for (int i = 0; i + 188 <= ts.Length; i += 188) if (ts[i] == 0x47) psi.Feed(ts, i);
            Console.WriteLine("PIDs: video " + TsPsi.Pid(psi.VideoPid) + " " + psi.VideoType + ", audio " + TsPsi.Pid(psi.AudioPid) + " " + psi.AudioType +
                ", PMT " + TsPsi.Pid(psi.PmtPid) + ", PCR " + TsPsi.Pid(psi.PcrPid) + ", TS ID " + psi.TransportStreamId +
                ", ONID " + psi.OriginalNetworkId + ", NID " + psi.NetworkId + ", service " + psi.ProgramNumber + " '" + psi.ServiceName + "' / '" + psi.Provider + "'");
            bool pidsOk = psi.PmtPid == 0x1000 && psi.VideoPid == 0x100 && psi.AudioPid == 0x101 && psi.TransportStreamId == 1 &&
                          psi.OriginalNetworkId == 0xFF01 && psi.ProgramNumber == 1 &&
                          string.Equals(psi.AudioType, expectAudio, StringComparison.OrdinalIgnoreCase) &&
                          (expectTs ? psi.VideoType == "H.264" || psi.VideoType == "H.265" : psi.VideoType == "AV1" || psi.VideoType.StartsWith("0x06"));
            Console.WriteLine("PIDs: " + (pidsOk ? "OK" : "WRONG"));
            ok &= pidsOk;
            // The sound reaches the player too (Opus with AV1 needs the #312 converter from DH1RK).
            var am = System.Text.RegularExpressions.Regex.Match(play, @"audio=(\S*)");
            bool audioOk = am.Success && am.Groups[1].Value.IndexOf(expectAudio, StringComparison.OrdinalIgnoreCase) >= 0;
            Console.WriteLine("Audio: " + (am.Success ? am.Groups[1].Value : "none") + " (" + (audioOk ? "OK" : "expected " + expectAudio) + ")");
            ok &= audioOk;
            bool netOk = play.Contains("https=yes") && play.Contains("srt=yes");
            Console.WriteLine("Bundled MPV network: " + (netOk ? "https and SRT OK" : "https or SRT MISSING"));
            ok &= netOk;
            bool pagesOk = WebStream.IsWebPage("https://www.twitch.tv/g8koe") && WebStream.IsWebPage("https://www.youtube.com/watch?v=abc") &&
                           !WebStream.IsWebPage("https://example.com/live/index.m3u8") && !WebStream.IsWebPage("srt://g8koe.ddns.net:8890?streamid=read:qo100") &&
                           !WebStream.IsWebPage("rtmp://rtmp.batc.org.uk/live/gb3fv");
            Console.WriteLine("Web pages recognised: " + (pagesOk ? "OK" : "WRONG"));
            ok &= pagesOk;
            Console.WriteLine(ok ? "AV1 TEST PASSED" : "AV1 TEST FAILED");
            return ok ? 0 : 1;
        }

    }
}
