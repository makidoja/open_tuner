using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Serilog;

namespace opentuner.MediaSources.WinterHill
{
    /// <summary>
    /// Before CONNECT in PicoTuner Ethernet mode: listen to the PicoTuner broadcasts on
    /// UDP 9997 and make the settings match the units' real address and base port.
    /// A wrong base port used to connect fine but give no pictures (commands to the wrong
    /// ports, TS expected on the wrong ports). Two units on the same or overlapping base
    /// ports are reported, as their status and TS would arrive mixed on the same ports.
    /// (A BATC WinterHill on a Raspberry Pi does not broadcast, so it can't be checked here.)
    /// </summary>
    public partial class WinterHillSource
    {
        /// <summary>Returns a note for the user when something was corrected or is wrong, else null.</summary>
        public string ModernCheckPicoBroadcasts(int listenMs)
        {
            if (!ModernIsPicoTunerEthernet) return null;

            Dictionary<string, int> units = ListenForPicoTuners(listenMs);
            if (units.Count == 0)
            {
                Log.Information("[PICO-PORTS] No PicoTuner broadcast heard in {Ms} ms; using the settings as they are", listenMs);
                return null;
            }
            foreach (var u in units) Log.Information("[PICO-PORTS] Heard PicoTuner {Ip}, base port {Port}", u.Key, u.Value);

            List<string> notes = new List<string>();
            bool changed = false;
            bool dual = _settings.SecondPicoTunerEnabled;

            // ---- PicoTuner 1
            string host1 = (_settings.WinterHillUdpHost ?? "").Trim();
            if (!units.ContainsKey(host1) && !dual && units.Count == 1)
            {
                foreach (string ip in units.Keys)
                {
                    notes.Add("PicoTuner found at " + ip + " (settings had " + (host1.Length > 0 ? host1 : "no address") + "): using " + ip + ".");
                    host1 = ip;
                }
                _settings.WinterHillUdpHost = host1;
                changed = true;
            }
            int base1;
            if (units.TryGetValue(host1, out base1) && base1 > 0 && base1 != _settings.WinterHillUdpBasePort)
            {
                notes.Add("PicoTuner 1 (" + host1 + ") uses base port " + base1 + ", the settings had " +
                          _settings.WinterHillUdpBasePort + ": now " + base1 + ".");
                _settings.WinterHillUdpBasePort = base1;
                changed = true;
            }

            // ---- PicoTuner 2
            if (dual)
            {
                string host2 = (_settings.SecondPicoTunerUdpHost ?? "").Trim();
                if (!units.ContainsKey(host2))
                {
                    List<string> others = new List<string>();
                    foreach (string ip in units.Keys) if (ip != host1) others.Add(ip);
                    if (others.Count == 1)
                    {
                        notes.Add("PicoTuner 2 found at " + others[0] + (host2.Length > 0 ? " (settings had " + host2 + ")" : "") + ": using " + others[0] + ".");
                        host2 = others[0];
                        _settings.SecondPicoTunerUdpHost = host2;
                        changed = true;
                    }
                }
                int base2;
                if (units.TryGetValue(host2, out base2) && base2 > 0 && base2 != _settings.SecondPicoTunerUdpBasePort)
                {
                    notes.Add("PicoTuner 2 (" + host2 + ") uses base port " + base2 + ", the settings had " +
                              _settings.SecondPicoTunerUdpBasePort + ": now " + base2 + ".");
                    _settings.SecondPicoTunerUdpBasePort = base2;
                    changed = true;
                }
                if (Math.Abs(_settings.WinterHillUdpBasePort - _settings.SecondPicoTunerUdpBasePort) < 100)
                    notes.Add("PicoTuner 1 and 2 use base ports " + _settings.WinterHillUdpBasePort + " and " +
                              _settings.SecondPicoTunerUdpBasePort + ". They must be at least 100 apart (e.g. 9900 and 10000): " +
                              "change one with the PicoTuner (WH) Broadcast Listener.");
            }

            // ---- any other PicoTuner on the network on the same base port
            foreach (var u in units)
            {
                bool ours = u.Key == host1 || (dual && u.Key == (_settings.SecondPicoTunerUdpHost ?? "").Trim());
                if (ours || u.Value <= 0) continue;
                if (Math.Abs(u.Value - _settings.WinterHillUdpBasePort) < 100 ||
                    (dual && Math.Abs(u.Value - _settings.SecondPicoTunerUdpBasePort) < 100))
                    notes.Add("Another PicoTuner (" + u.Key + ") also uses base port " + u.Value +
                              ": if it sends to this PC, its status and pictures mix with yours. Give it its own base port.");
            }

            if (changed)
            {
                try { _settingsManager.SaveSettings(_settings); } catch (Exception ex) { Log.Warning(ex, "[PICO-PORTS] Saving settings"); }
            }
            foreach (string n in notes) Log.Warning("[PICO-PORTS] " + n);
            return notes.Count == 0 ? null : string.Join("\n\n", notes);
        }

        /// <summary>PicoTuner broadcasts heard on UDP 9997: sender address → base port (0 if not given).</summary>
        private static Dictionary<string, int> ListenForPicoTuners(int listenMs)
        {
            var units = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            UdpClient listener = null;
            try
            {
                listener = new UdpClient();
                listener.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                listener.Client.Bind(new IPEndPoint(IPAddress.Any, 9997));
                Stopwatch clock = Stopwatch.StartNew();
                // Each unit broadcasts once a second: listen long enough to hear all of them.
                while (clock.ElapsedMilliseconds < listenMs)
                {
                    int left = (int)Math.Max(50, listenMs - clock.ElapsedMilliseconds);
                    listener.Client.ReceiveTimeout = left;
                    IPEndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                    byte[] bytes;
                    try { bytes = listener.Receive(ref remote); }
                    catch (SocketException) { break; }   // timeout
                    string ip = remote.Address.ToString();
                    int basePort = ParseBasePort(Encoding.ASCII.GetString(bytes));
                    if (!units.ContainsKey(ip) || basePort > 0) units[ip] = basePort;
                }
            }
            catch (Exception ex)
            {
                Log.Information("[PICO-PORTS] Broadcast check skipped: " + ex.Message);
            }
            finally
            {
                try { listener?.Close(); } catch { }
            }
            return units;
        }

        private static int ParseBasePort(string text)
        {
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                int pos = line.IndexOf("Base IP port", StringComparison.OrdinalIgnoreCase);
                if (pos < 0) continue;
                string tail = line.Substring(pos + "Base IP port".Length).Trim().TrimStart(':', '=').Trim();
                int value;
                if (int.TryParse(tail.Split(' ', '\t')[0], out value) && value > 0 && value < 65000) return value;
            }
            return 0;
        }
    }
}
