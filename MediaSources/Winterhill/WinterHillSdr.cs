using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Serilog;

namespace opentuner.MediaSources.WinterHill
{
    // SDR on this PC: sdrwh.exe makes one SDR (SDRplay RSP, RTL-SDR, Pluto, HackRF, LimeSDR, Airspy) into
    // a Winter Hill with up to four receivers on 127.0.0.1, decoding with OnAir's DVB-S/S2 receiver.
    // Based on OnAir by Kristijonas Adomaitis - https://on-air.dev
    // OnAir contributors: https://github.com/adswill/OnAir/blob/main/CONTRIBUTORS.md
    public partial class WinterHillSource
    {
        public const string OnAirCredit = "Based on OnAir by Kristijonas Adomaitis - https://on-air.dev\r\n" +
            "OnAir contributors: https://github.com/adswill/OnAir/blob/main/CONTRIBUTORS.md\r\n" +
            "SDR drivers and receiver from SDR-Tiouner by HB9IIU";

        private Process _sdrProcess;
        private bool _sdrStartedHere;
        // The SDR's base port and receivers for this connection: its own settings, or the third unit's (RX 5-8).
        private int _sdrBase = -1, _sdrReceivers = -1;
        private int SdrBaseInUse => _sdrBase > 0 ? _sdrBase : _settings.SdrBasePort;
        private int SdrReceiversInUse => _sdrReceivers > 0 ? Math.Min(4, _sdrReceivers) : SdrReceiverCount;

        public bool IsSdrOnThisPc
        {
            get { return _settings != null && _settings.DefaultInterface == 4; }
        }

        // The Winter Hill's address and base port for the UDP interfaces (PicoTuner, BATC Winter Hill, SDR).
        private string UdpHostSetting
        {
            get { return IsSdrOnThisPc ? "127.0.0.1" : _settings.WinterHillUdpHost; }
        }

        private int UdpBasePortSetting
        {
            get { return IsSdrOnThisPc ? _settings.SdrBasePort : _settings.WinterHillUdpBasePort; }
        }

        public int SdrReceiverCount
        {
            get { return Math.Max(1, Math.Min(4, _settings.SdrReceivers)); }
        }

        // Quick switch between the receiver types (SOURCE SETTINGS menu), each keeping its own address and port.
        public byte SelectedInterface { get { return _settings.DefaultInterface; } }

        public string InterfaceMenuText(byte iface)
        {
            if (iface == 4)
                return "SDR on this PC (" + (string.IsNullOrWhiteSpace(_settings.SdrRadio) ? "first SDR found" : _settings.SdrRadio) + ")";
            string host = _settings.WinterHillUdpHost;
            int port = _settings.WinterHillUdpBasePort;
            string savedHost; int savedPort;
            if (iface != _settings.DefaultInterface && _settings.SavedUdpProfile(iface, out savedHost, out savedPort))
            {
                host = savedHost; port = savedPort;
            }
            string name = iface == 2 ? "PicoTuner Ethernet" : iface == 3 ? "Winter Hill UDP (BATC 4 RX)" : "Interface " + iface;
            return name + " — " + host + ":" + port;
        }

        public void QuickSwitchInterface(byte iface)
        {
            if (iface == _settings.DefaultInterface) return;
            byte from = _settings.DefaultInterface;
            _settings.SwitchInterface(iface);
            _settingsManager.SaveSettings(_settings);
            Log.Information("WinterHill receiver type {From} -> {To}: {Host}:{Port}", from, iface,
                _settings.WinterHillUdpHost, _settings.WinterHillUdpBasePort);
        }

        public static string DefaultSdrExe
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sdr", "sdrwh.exe"); }
        }

        private string SdrExe
        {
            get
            {
                string p = (_settings.SdrExePath ?? "").Trim();
                return p.Length > 0 ? p : DefaultSdrExe;
            }
        }

        private static bool UdpPortFree(int port)
        {
            try
            {
                using (var u = new UdpClient(new IPEndPoint(IPAddress.Loopback, port))) { }
                using (var u = new UdpClient(new IPEndPoint(IPAddress.Any, port))) { }
                return true;
            }
            catch (SocketException) { return false; }
        }

        private string SdrArguments()
        {
            var a = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(_settings.SdrRadio)) a.Append(" --radio ").Append(_settings.SdrRadio.Trim());
            if (_settings.SdrRadioIndex > 0) a.Append(" --radio-index ").Append(_settings.SdrRadioIndex);
            a.Append(" --receivers ").Append(SdrReceiversInUse);
            a.Append(" --base ").Append(SdrBaseInUse);
            if (_settings.SdrGainDb >= 0) a.Append(" --gain ").Append(_settings.SdrGainDb);
            if (_settings.SdrRateKsps > 0) a.Append(" --rate ").Append(_settings.SdrRateKsps * 1000);
            return a.ToString().Trim();
        }

        // Starts sdrwh.exe and waits until it listens. False (with the reason) when it cannot.
        public bool StartSdr(out string error)
        {
            int controlPort = SdrBaseInUse + 21;
            s_controlPort = controlPort;
            s_sdrSource = this;
            Process p; bool here;
            bool ok = StartSdrProcess("SDR", SdrBaseInUse, SdrArguments(), true, out p, out here, out error);
            _sdrProcess = p;
            _sdrStartedHere = here;
            return ok;
        }

        private bool StartSdrProcess(string name, int basePort, string arguments, bool primary, out Process process, out bool startedHere, out string error)
        {
            error = "";
            process = null;
            startedHere = false;
            int controlPort = basePort + 21;
            if (!UdpPortFree(controlPort))
            {
                // Started by hand, or left over from a previous run: use it.
                Log.Information("{Name}: UDP {Port} is in use: using the sdrwh that is already running", name, controlPort);
                return true;
            }
            string exe = SdrExe;
            if (!File.Exists(exe))
            {
                error = "SDR receiver not found: " + exe;
                Log.Error(error);
                return false;
            }
            Process proc;
            try
            {
                var psi = new ProcessStartInfo(exe, arguments)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = Path.GetDirectoryName(exe)
                };
                Log.Information("{Name}: starting {Exe} {Args}", name, exe, psi.Arguments);
                proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
                string tag = name + ": ";
                proc.OutputDataReceived += (s, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) { Log.Information(tag + e.Data); NoteSdrLine(e.Data, primary); } };
                proc.ErrorDataReceived += (s, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) Log.Information(tag + e.Data); };
                proc.Exited += (s, e) =>
                {
                    try { Log.Information("{Name}: sdrwh stopped (exit code {Code})", name, proc.ExitCode); } catch { }
                };
                proc.Start();
                ProcessCleanup.EndWithDatvOt(proc);   // ends with DATV-OT, even after a crash
                // Above the video players: on a busy PC a picture may stutter, but the SDR must not
                // lose samples (that stops every SDR receiver at once).
                try { proc.PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();
            }
            catch (Exception ex)
            {
                error = "SDR receiver could not start: " + ex.Message;
                Log.Error(ex, "{Name}: start failed", name);
                return false;
            }
            process = proc;
            startedHere = true;
            // Its receivers listen within a second; the radio opens on the first tune.
            for (int i = 0; i < 50; i++)
            {
                if (proc.HasExited)
                {
                    error = name + " stopped at start (exit code " + proc.ExitCode + "): see the log";
                    Log.Error(error);
                    process = null;
                    startedHere = false;
                    return false;
                }
                if (!UdpPortFree(controlPort)) return true;
                Thread.Sleep(100);
            }
            Log.Warning("{Name}: sdrwh is not listening on UDP {Port} after 5 s", name, controlPort);
            return true;
        }

        // ---- More SDRs on this PC (SDR 2-4): each its own sdrwh on base + 100 x n, one more Winter Hill unit.
        private sealed class MoreSdr { public string Name; public int BasePort; public Process Process; public bool StartedHere; }
        private readonly System.Collections.Generic.List<MoreSdr> _moreSdrs = new System.Collections.Generic.List<MoreSdr>();

        /// <summary>The more SDRs ticked in the settings (index into the SdrMore arrays).</summary>
        private System.Collections.Generic.List<int> MoreSdrsWanted()
        {
            var r = new System.Collections.Generic.List<int>();
            if (_settings.SdrMoreEnabled == null) return r;
            for (int i = 0; i < WinterHillSettings.MoreSdrs && i < _settings.SdrMoreEnabled.Length; i++)
                if (_settings.SdrMoreEnabled[i]) r.Add(i);
            return r;
        }

        /// <summary>SDR on this PC with more than one SDR: start each and make it a unit (SDR 1 is RX A.., then SDR 2 ...).</summary>
        private bool StartAllSdrs(out int receivers, out string error)
        {
            receivers = 0;
            if (!StartSdr(out error)) return false;
            int first = SdrReceiverCount;
            AddUnit("SDR 1 (" + SdrName(_settings.SdrRadio, _settings.SdrRadioIndex) + ")", "127.0.0.1", _settings.SdrBasePort, first, false, true);
            receivers = first;
            int n = 2;
            foreach (int i in MoreSdrsWanted())
            {
                int count = Math.Min(Math.Max(1, Math.Min(4, _settings.SdrMoreReceivers[i])), MaxRx - receivers);
                if (count <= 0) { Log.Warning("SDR {N}: no receivers left (8 in all)", n); break; }
                int basePort = _settings.SdrBasePort + 100 * (i + 1);
                string radio = (_settings.SdrMoreRadio[i] ?? "").Trim();
                var a = new StringBuilder();
                if (radio.Length > 0) a.Append(" --radio ").Append(radio);
                if (_settings.SdrMoreIndex[i] > 0) a.Append(" --radio-index ").Append(_settings.SdrMoreIndex[i]);
                a.Append(" --receivers ").Append(count).Append(" --base ").Append(basePort);
                if (_settings.SdrMoreGainDb[i] >= 0) a.Append(" --gain ").Append(_settings.SdrMoreGainDb[i]);
                string name = "SDR " + n + " (" + SdrName(radio, _settings.SdrMoreIndex[i]) + ")";
                Process p; bool here; string err;
                if (!StartSdrProcess(name, basePort, a.ToString().Trim(), false, out p, out here, out err))
                {
                    Log.Error("{Name}: {Error}", name, err);
                    MessageBox.Show(name + ": " + err + "\n\nConnecting without it.", "SDR on this PC", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    n++;
                    continue;
                }
                _moreSdrs.Add(new MoreSdr { Name = name, BasePort = basePort, Process = p, StartedHere = here });
                AddUnit(name, "127.0.0.1", basePort, count, false, true);
                receivers += count;
                n++;
            }
            return true;
        }

        private static string SdrName(string radio, int index)
        {
            string r = string.IsNullOrWhiteSpace(radio) ? "first SDR" : radio.Trim();
            return index > 0 ? r + " #" + (index + 1) : r;
        }

        private static void StopSdrProcess(string name, Process p, int basePort)
        {
            try
            {
                if (!p.HasExited)
                {
                    using (var u = new UdpClient())
                    {
                        byte[] quit = Encoding.ASCII.GetBytes("quit");
                        u.Send(quit, quit.Length, new IPEndPoint(IPAddress.Loopback, basePort + 21));
                    }
                    if (!p.WaitForExit(6000))
                    {
                        Log.Warning("{Name}: sdrwh did not stop: ending it", name);
                        p.Kill();
                        p.WaitForExit(2000);
                    }
                }
            }
            catch (Exception ex) { Log.Warning(ex, "{Name}: stop", name); }
            finally { try { p.Dispose(); } catch { } }
        }

        // sdrwh reports an overloaded input (full scale even at its lowest gain): shown on the top bar.
        public bool SdrOverloaded { get; private set; }

        // ---- for the spectrum strip and the receivers (static: one SDR per PC)
        /// <summary>The learned LNB error (kHz) from sdrwh's lines; NaN until it says.</summary>
        public static double SdrLnbErrorKhz = double.NaN;
        public static volatile bool SdrLnbFromBeacon;
        private static long s_slowTicks;
        private static int s_controlPort;
        private static WinterHillSource s_sdrSource;
        /// <summary>sdrwh dropped samples in the last 12 s: this PC is not keeping up.</summary>
        public static bool SdrTooSlow { get { long t = Interlocked.Read(ref s_slowTicks); return t != 0 && DateTime.UtcNow.Ticks - t < TimeSpan.TicksPerSecond * 12; } }
        /// <summary>sdrwh is running (started here or found running).</summary>
        public static bool SdrRunning => s_sdrSource != null && s_controlPort > 0;

        /// <summary>The receiver (0-based) is one of the SDR's: SDR on this PC, or RX E-H from it.</summary>
        public static bool IsSdrReceiver(int rx)
        {
            var src = s_sdrSource;
            if (src == null) return false;
            if (src.IsSdrOnThisPc) return true;
            foreach (var u in src._units) if (u.Local && src.ThirdUnitIsSdr && rx >= u.First && rx < u.First + u.Count) return true;
            return false;
        }

        /// <summary>RESET: sdrwh forgets the learned LNB error and measures it again from the beacon.</summary>
        public static void ResetSdrLnb()
        {
            if (s_controlPort <= 0) return;
            try
            {
                using (var u = new UdpClient())
                {
                    byte[] b = Encoding.ASCII.GetBytes("[to@wh] lnbreset");
                    u.Send(b, b.Length, new IPEndPoint(IPAddress.Loopback, s_controlPort));
                }
                Log.Information("SDR: LNB error reset");
            }
            catch (Exception ex) { Log.Warning(ex, "SDR: LNB reset not sent"); }
        }

        private static readonly System.Text.RegularExpressions.Regex LnbLine =
            new System.Text.RegularExpressions.Regex(@"LNB error(?: now)?:? (-?[0-9]+(?:\.[0-9]+)?) kHz");

        private void NoteSdrLine(string line, bool primary)
        {
            var m = LnbLine.Match(line);
            double lnb;
            if (primary && m.Success && double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out lnb))
            {
                SdrLnbErrorKhz = lnb;
                SdrLnbFromBeacon = line.Contains("beacon");
            }
            if (line.Contains("dropped") && (line.Contains("not keeping up") || line.Contains("blocks dropped")))
                Interlocked.Exchange(ref s_slowTicks, DateTime.UtcNow.Ticks);
            if (line.Contains("SDR overloaded")) SdrOverloaded = true;
            else if (line.Contains("SDR input level OK again")) SdrOverloaded = false;
        }

        // A clean stop ("quit"), so the radio is released; forced after 6 s.
        public void StopSdr()
        {
            Process p = _sdrProcess;
            _sdrProcess = null;
            SdrOverloaded = false;
            int basePort = SdrBaseInUse;
            s_controlPort = 0;
            s_sdrSource = null;
            SdrLnbErrorKhz = double.NaN;
            var more = _moreSdrs.ToArray();
            _moreSdrs.Clear();
            var stops = new System.Collections.Generic.List<Thread>();
            foreach (var m in more)
            {
                if (m.Process == null || !m.StartedHere) continue;
                var mm = m;
                var t = new Thread(() => StopSdrProcess(mm.Name, mm.Process, mm.BasePort)) { IsBackground = true };
                t.Start(); stops.Add(t);
            }
            if (p != null && _sdrStartedHere) StopSdrProcess("SDR", p, basePort);
            foreach (var t in stops) t.Join(9000);
        }
    }
}
