using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Serilog;

namespace OpenTuner.Linux.Core
{
    /// <summary>
    /// The SDR receiver type: runs the virtual Winter Hill (sdr-winterhill.py from the SDR kit) on
    /// this PC, which DATV-OT then tunes as a Winter Hill on 127.0.0.1. Started at CONNECT,
    /// stopped at disconnect and when DATV-OT closes.
    /// </summary>
    public sealed class SdrService
    {
        public static readonly string[] Devices = { "rtl", "sdrplay", "hackrf", "pluto", "lime" };
        public static readonly string[] DeviceNames = { "RTL-SDR", "SDRplay RSP", "HackRF", "PlutoSDR", "LimeSDR" };
        public static readonly string[] RollOffs = { "0.35", "0.25", "0.20" };

        private Process _proc;
        private readonly object _lock = new object();
        private readonly LinkedList<string> _recent = new LinkedList<string>();

        /// <summary>A line from the SDR script (any thread).</summary>
        public event Action<string> Line;

        /// <summary>The script says the SDR's input reaches full scale (a clipping ADC): lower the gain or add an attenuator.</summary>
        public volatile bool Overloaded;
        public volatile string OverloadText = "";

        public bool Running { get { lock (_lock) return _proc != null && !_proc.HasExited; } }

        /// <summary>The learned LNB error (kHz), from the script's lines; NaN until it says.</summary>
        public double LnbErrorKhz = double.NaN;
        /// <summary>The last change came from the QO-100 beacon.</summary>
        public volatile bool LnbFromBeacon;

        private long _slowTicks;
        /// <summary>Samples were dropped in the last 12 s: this PC is not keeping up with the SDR.</summary>
        public bool TooSlow { get { long t = Interlocked.Read(ref _slowTicks); return t != 0 && (DateTime.UtcNow.Ticks - t) < TimeSpan.TicksPerSecond * 12; } }

        private static readonly System.Text.RegularExpressions.Regex LnbRx =
            new System.Text.RegularExpressions.Regex(@"LNB error(?: now)?:? (-?[0-9]+(?:\.[0-9]+)?) kHz");

        /// <summary>RESET: the script forgets the learned LNB error (and measures it again from the beacon).</summary>
        public void ResetLnb(LinuxSettings s)
        {
            try
            {
                using (var u = new System.Net.Sockets.UdpClient())
                {
                    byte[] b = System.Text.Encoding.ASCII.GetBytes("[to@wh] lnbreset");
                    u.Send(b, b.Length, new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, SdrBase(s) + 21));
                }
                Log.Information("SDR: LNB error reset");
            }
            catch (Exception ex) { Log.Warning(ex, "SDR: LNB reset not sent"); }
        }

        /// <summary>The last lines the script printed (for a status line or a problem report).</summary>
        public string[] Recent { get { lock (_lock) return new List<string>(_recent).ToArray(); } }

        /// <summary>The kit folder to use: the setting, else the one that comes with DATV-OT, else ~/datv-ot-sdr-kit.</summary>
        public static string FindKit(LinuxSettings s)
        {
            var tries = new List<string>();
            if (!string.IsNullOrWhiteSpace(s.SdrFolder)) tries.Add(ExpandHome(s.SdrFolder.Trim()));
            tries.Add(Path.Combine(AppContext.BaseDirectory, "sdr"));       // comes with DATV-OT (1.8.5 on)
            tries.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "datv-ot-sdr-kit"));
            foreach (var t in tries)
                if (File.Exists(Path.Combine(t, "sdr-winterhill.py"))) return t;
            return null;
        }

        public static string ExpandHome(string p)
        {
            if (p == "~" || p.StartsWith("~/", StringComparison.Ordinal))
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), p.Length > 2 ? p.Substring(2) : "");
            return p;
        }

        /// <summary>The command line for these settings (also shown in Settings).</summary>
        public static List<string> Arguments(LinuxSettings s)
        {
            int dev = Math.Max(0, Math.Min(Devices.Length - 1, s.SdrDevice));
            var a = new List<string>
            {
                "--sdr", Devices[dev],
                "--receivers", Math.Max(1, Math.Min(4, s.ThirdUnitSdr ? s.ThirdUnitSdrReceivers : s.SdrReceivers)).ToString(CultureInfo.InvariantCulture),
                "--roll-off", RollOffs[Math.Max(0, Math.Min(RollOffs.Length - 1, s.SdrRollOff))],
                "--base", SdrBase(s).ToString(CultureInfo.InvariantCulture),
            };
            if (Devices[dev] == "sdrplay") { a.Add("--lna-state"); a.Add(Math.Max(0, Math.Min(9, s.SdrLnaState)).ToString(CultureInfo.InvariantCulture)); }
            else if (s.SdrGain >= 0) { a.Add("--gain"); a.Add(s.SdrGain.ToString(CultureInfo.InvariantCulture)); }
            if (!s.ThirdUnitSdr && s.SdrDeviceIndex > 0) { a.Add("--device-index"); a.Add(s.SdrDeviceIndex.ToString(CultureInfo.InvariantCulture)); }
            return a;
        }

        /// <summary>The command line of SDR unit u (1-3: the more SDRs, each its own script and base port).</summary>
        public static List<string> MoreArguments(LinuxSettings s, int unit)
        {
            int row = s.MoreSdrsInUse[unit - 1];
            int dev = Math.Max(0, Math.Min(Devices.Length - 1, s.SdrMoreDevice[row]));
            var a = new List<string>
            {
                "--sdr", Devices[dev],
                "--receivers", s.SdrUnitReceivers(unit).ToString(CultureInfo.InvariantCulture),
                "--roll-off", RollOffs[Math.Max(0, Math.Min(RollOffs.Length - 1, s.SdrRollOff))],
                "--base", s.SdrUnitBase(unit).ToString(CultureInfo.InvariantCulture),
            };
            double g = s.SdrMoreGain[row];
            if (Devices[dev] == "sdrplay") { a.Add("--lna-state"); a.Add(Math.Max(0, Math.Min(9, g >= 0 ? (int)g : 2)).ToString(CultureInfo.InvariantCulture)); }
            else if (g >= 0) { a.Add("--gain"); a.Add(g.ToString(CultureInfo.InvariantCulture)); }
            if (s.SdrMoreIndex[row] > 0) { a.Add("--device-index"); a.Add(s.SdrMoreIndex[row].ToString(CultureInfo.InvariantCulture)); }
            return a;
        }

        /// <summary>SDR 1, 2 ...: in the log.</summary>
        public string Name { get; set; } = "SDR";

        /// <summary>Start the script; false with a reason when it cannot.</summary>
        /// <summary>The SDR's base port: its own, or the third unit's when it is receivers 5-8.</summary>
        public static int SdrBase(LinuxSettings s) { return s.ThirdUnitSdr ? s.ThirdUnitBasePort : s.SdrBasePort; }

        public bool Start(LinuxSettings s, out string error) { return Start(s, Arguments(s), out error); }

        public bool Start(LinuxSettings s, List<string> arguments, out string error)
        {
            error = null;
            Stop();
            string kit = FindKit(s);
            if (kit == null)
            {
                error = "SDR kit not found: put it in ~/datv-ot-sdr-kit or set its folder in Settings";
                return false;
            }
            var psi = new ProcessStartInfo
            {
                // setsid: its own process group, so Stop() can end it and everything it started.
                FileName = File.Exists("/usr/bin/setsid") ? "/usr/bin/setsid" : "python3",
                WorkingDirectory = kit,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            if (psi.FileName != "python3") psi.ArgumentList.Add("python3");
            psi.ArgumentList.Add("-u");
            psi.ArgumentList.Add(Path.Combine(kit, "sdr-winterhill.py"));
            foreach (var x in arguments) psi.ArgumentList.Add(x);
            try
            {
                var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
                p.OutputDataReceived += (o, e) => { if (e.Data != null) OnLine(e.Data); };
                p.ErrorDataReceived += (o, e) => { if (e.Data != null) OnLine(e.Data); };
                p.Exited += (o, e) =>
                {
                    // Give the reader a moment for the last lines, then say why it stopped
                    // (e.g. "rtl_sdr not found: sudo apt install rtl-sdr"), not only the exit code.
                    try { p.WaitForExit(500); } catch { }
                    string why = "";
                    try { if (p.ExitCode != 0 && !string.IsNullOrWhiteSpace(_lastLine)) why = ": " + _lastLine.Trim(); } catch { }
                    OnLine("SDR program ended" + SafeExit(p) + why);
                };
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                lock (_lock) { _proc = p; _recent.Clear(); }
                Log.Information("{Name}: started {Kit}/sdr-winterhill.py {Args}", Name, kit, string.Join(" ", arguments));
                return true;
            }
            catch (Exception ex)
            {
                error = "Could not start the SDR program: " + ex.Message;
                Log.Error(ex, "SDR: start failed");
                return false;
            }
        }

        private static string SafeExit(Process p)
        {
            try { return " (exit " + p.ExitCode + ")"; } catch { return ""; }
        }

        private volatile string _lastLine = "";

        private void OnLine(string text)
        {
            if (!string.IsNullOrWhiteSpace(text) && !text.StartsWith("SDR program ended", StringComparison.Ordinal)) _lastLine = text;
            lock (_lock)
            {
                _recent.AddLast(text);
                while (_recent.Count > 40) _recent.RemoveFirst();
            }
            Log.Information("{Name}: {Line}", Name, text);
            var m = LnbRx.Match(text);
            if (m.Success && double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double lnb))
            {
                LnbErrorKhz = lnb;
                LnbFromBeacon = text.Contains("beacon");
            }
            if (text.Contains("blocks dropped") || text.Contains("reader too slow") || text.Contains("not keeping up"))
                Interlocked.Exchange(ref _slowTicks, DateTime.UtcNow.Ticks);
            if (text.Contains("SDR overloaded")) { Overloaded = true; OverloadText = text; }
            else if (text.Contains("SDR input level OK again") || text.Contains("SDR program ended")) Overloaded = false;
            try { Line?.Invoke(text); } catch { }
        }

        [DllImport("libc", SetLastError = true)]
        private static extern int kill(int pid, int sig);
        private const int SIGTERM = 15, SIGKILL = 9;

        /// <summary>Stop the script and its decoders (they release the SDR properly on SIGTERM).</summary>
        public void Stop()
        {
            Process p;
            Overloaded = false;
            lock (_lock) { p = _proc; _proc = null; }
            if (p == null) return;
            try
            {
                if (!p.HasExited)
                {
                    int pid = p.Id;
                    // Only the script: it stops its decoders and then closes the SDR properly
                    // (an SDRplay RSP that is killed stays "in use" to the SDRplay service until
                    // that service is restarted). Force the whole group only if it hangs.
                    try { kill(pid, SIGTERM); } catch { }
                    if (!p.WaitForExit(10000))
                    {
                        Log.Warning("SDR: did not stop within 10 s, forcing it");
                        try { kill(-pid, SIGTERM); } catch { }
                        if (!p.WaitForExit(3000))
                        {
                            try { kill(-pid, SIGKILL); } catch { }
                            try { p.Kill(true); } catch { }
                        }
                    }
                }
                Log.Information("SDR: stopped");
            }
            catch (Exception ex) { Log.Warning(ex, "SDR: stop"); }
            finally { try { p.Dispose(); } catch { } }
        }
    }
}
