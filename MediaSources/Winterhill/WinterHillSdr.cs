using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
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
            a.Append(" --receivers ").Append(SdrReceiversInUse);
            a.Append(" --base ").Append(SdrBaseInUse);
            if (_settings.SdrGainDb >= 0) a.Append(" --gain ").Append(_settings.SdrGainDb);
            if (_settings.SdrRateKsps > 0) a.Append(" --rate ").Append(_settings.SdrRateKsps * 1000);
            return a.ToString().Trim();
        }

        // Starts sdrwh.exe and waits until it listens. False (with the reason) when it cannot.
        public bool StartSdr(out string error)
        {
            error = "";
            int controlPort = SdrBaseInUse + 21;
            if (!UdpPortFree(controlPort))
            {
                // Started by hand, or left over from a previous run: use it.
                Log.Information("SDR: UDP {Port} is in use: using the sdrwh that is already running", controlPort);
                _sdrStartedHere = false;
                return true;
            }
            string exe = SdrExe;
            if (!File.Exists(exe))
            {
                error = "SDR receiver not found: " + exe;
                Log.Error(error);
                return false;
            }
            try
            {
                var psi = new ProcessStartInfo(exe, SdrArguments())
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = Path.GetDirectoryName(exe)
                };
                Log.Information("SDR: starting {Exe} {Args}", exe, psi.Arguments);
                _sdrProcess = new Process { StartInfo = psi, EnableRaisingEvents = true };
                _sdrProcess.OutputDataReceived += (s, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) { Log.Information("SDR: " + e.Data); NoteSdrLine(e.Data); } };
                _sdrProcess.ErrorDataReceived += (s, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) Log.Information("SDR: " + e.Data); };
                _sdrProcess.Exited += (s, e) =>
                {
                    try { Log.Information("SDR: sdrwh stopped (exit code {Code})", _sdrProcess.ExitCode); } catch { }
                };
                _sdrProcess.Start();
                ProcessCleanup.EndWithDatvOt(_sdrProcess);   // ends with DATV-OT, even after a crash
                _sdrProcess.BeginOutputReadLine();
                _sdrProcess.BeginErrorReadLine();
                _sdrStartedHere = true;
            }
            catch (Exception ex)
            {
                error = "SDR receiver could not start: " + ex.Message;
                Log.Error(ex, "SDR: start failed");
                _sdrProcess = null;
                return false;
            }
            // Its receivers listen within a second; the radio opens on the first tune.
            for (int i = 0; i < 50; i++)
            {
                if (_sdrProcess.HasExited)
                {
                    error = "SDR receiver stopped at start (exit code " + _sdrProcess.ExitCode + "): see the log";
                    Log.Error(error);
                    _sdrProcess = null;
                    return false;
                }
                if (!UdpPortFree(controlPort)) return true;
                Thread.Sleep(100);
            }
            Log.Warning("SDR: sdrwh is not listening on UDP {Port} after 5 s", controlPort);
            return true;
        }

        // sdrwh reports an overloaded input (full scale even at its lowest gain): shown on the top bar.
        public bool SdrOverloaded { get; private set; }

        private void NoteSdrLine(string line)
        {
            if (line.Contains("SDR overloaded")) SdrOverloaded = true;
            else if (line.Contains("SDR input level OK again")) SdrOverloaded = false;
        }

        // A clean stop ("quit"), so the radio is released; forced after 6 s.
        public void StopSdr()
        {
            Process p = _sdrProcess;
            _sdrProcess = null;
            SdrOverloaded = false;
            if (p == null || !_sdrStartedHere) return;
            try
            {
                if (!p.HasExited)
                {
                    using (var u = new UdpClient())
                    {
                        byte[] quit = Encoding.ASCII.GetBytes("quit");
                        u.Send(quit, quit.Length, new IPEndPoint(IPAddress.Loopback, SdrBaseInUse + 21));
                    }
                    if (!p.WaitForExit(6000))
                    {
                        Log.Warning("SDR: sdrwh did not stop: ending it");
                        p.Kill();
                        p.WaitForExit(2000);
                    }
                }
            }
            catch (Exception ex) { Log.Warning(ex, "SDR: stop"); }
            finally { try { p.Dispose(); } catch { } }
        }
    }
}
