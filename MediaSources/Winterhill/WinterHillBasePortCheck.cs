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
            // PicoTuner 2 not heard yet (still starting, or restarting after a base port change): wait for it
            // rather than connect without it and fail.
            string want2 = (_settings.SecondPicoTunerUdpHost ?? "").Trim();
            if (_settings.SecondPicoTunerEnabled && want2.Length > 0 && !units.ContainsKey(want2) && units.Count < 2)
            {
                using (WaitNotice("Waiting for PicoTuner 2 (" + want2 + ") to start…"))
                {
                    var sw = Stopwatch.StartNew();
                    while (sw.ElapsedMilliseconds < 15000 && !units.ContainsKey(want2))
                        foreach (var u in ListenForPicoTuners(1500)) units[u.Key] = u.Value;
                    Log.Information("[PICO-PORTS] Waited {Ms} ms for PicoTuner 2 ({Ip}): {Result}", sw.ElapsedMilliseconds, want2,
                        units.ContainsKey(want2) ? "heard" : "not heard");
                }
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
                // Both units start on 9900 at power-up: move PicoTuner 2 to its own base port.
                int heard1, heard2;
                bool moveFailed = false;
                if (_settings.AutoMoveSecondPicoBasePort && host2.Length > 0 && host2 != host1 &&
                    units.TryGetValue(host1, out heard1) && units.TryGetValue(host2, out heard2) &&
                    heard1 > 0 && heard2 > 0 && Math.Abs(heard1 - heard2) < 100)
                {
                    int target = ChooseSecondBasePort(heard1, host2, units);
                    if (target > 0 && MovePicoBasePort(host2, heard2, target))
                    {
                        Log.Information("[PICO-PORTS] PicoTuner 2 ({Ip}) was on base port {Old}, the same as PicoTuner 1: moved to {New}", host2, heard2, target);
                        units[host2] = target;
                    }
                    else
                    {
                        moveFailed = true;
                        notes.Add("PicoTuner 1 and 2 both use base port " + heard1 + ", and PicoTuner 2 (" + host2 + ") did not move to " +
                                  target + " automatically. Change it with the PicoTuner (WH) Broadcast Listener.");
                    }
                }

                int base2;
                // (After a move that hasn't shown yet, keep the settings on the new port: it is where the unit is going.)
                if (!moveFailed && units.TryGetValue(host2, out base2) && base2 > 0 && base2 != _settings.SecondPicoTunerUdpBasePort)
                {
                    notes.Add("PicoTuner 2 (" + host2 + ") uses base port " + base2 + ", the settings had " +
                              _settings.SecondPicoTunerUdpBasePort + ": now " + base2 + ".");
                    _settings.SecondPicoTunerUdpBasePort = base2;
                    changed = true;
                }
                if (!moveFailed && Math.Abs(_settings.WinterHillUdpBasePort - _settings.SecondPicoTunerUdpBasePort) < 100)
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

        /// <summary>PicoTuner 2's new base port: the one in the settings if it is clear of the others, else the next free hundred.</summary>
        private int ChooseSecondBasePort(int base1, string host2, Dictionary<string, int> units)
        {
            Func<int, bool> clear = port =>
            {
                if (port < 1024 || port > 65400 || port % 100 != 0) return false;
                foreach (var u in units)
                    if (u.Key != host2 && u.Value > 0 && Math.Abs(u.Value - port) < 100) return false;
                return true;
            };
            if (clear(_settings.SecondPicoTunerUdpBasePort)) return _settings.SecondPicoTunerUdpBasePort;
            int start = (base1 / 100) * 100;
            for (int step = 1; step <= 20; step++)
            {
                if (clear(start + step * 100)) return start + step * 100;
                if (clear(start - step * 100)) return start - step * 100;
            }
            return 0;
        }

        /// <summary>Send "[to@wh] bip=" to one unit (by its own address) and wait until it broadcasts the new base
        /// port. The PicoTuner restarts to change it, which takes 10-20 s: wait up to 30 s, sending again while
        /// it is still heard on the old port, with a notice so DATV-OT doesn't look stuck.</summary>
        private static bool MovePicoBasePort(string host, int currentBase, int newBase)
        {
            IPAddress address;
            if (!IPAddress.TryParse(host, out address)) return false;
            Func<bool> send = () =>
            {
                try
                {
                    using (var client = new UdpClient())
                    {
                        byte[] payload = Encoding.ASCII.GetBytes("[to@wh] bip=" + newBase);
                        client.Send(payload, payload.Length, new IPEndPoint(address, (currentBase / 100) * 100 + 20));
                    }
                    Log.Information("[PICO-PORTS] Sent bip={New} to {Ip} (control port {Port})", newBase, host, (currentBase / 100) * 100 + 20);
                    return true;
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "[PICO-PORTS] Could not send the base port change to {Ip}", host);
                    return false;
                }
            };
            if (!send()) return false;
            using (WaitNotice("Moving PicoTuner 2 (" + host + ") to base port " + newBase + ":\nit restarts, please wait…"))
            {
                var sw = Stopwatch.StartNew();
                long lastSend = 0;
                while (sw.ElapsedMilliseconds < 30000)
                {
                    int heard;
                    var units = ListenForPicoTuners(1500);
                    if (units.TryGetValue(host, out heard))
                    {
                        if (heard == newBase)
                        {
                            Log.Information("[PICO-PORTS] {Ip} on base port {New} after {Ms} ms", host, newBase, sw.ElapsedMilliseconds);
                            System.Threading.Thread.Sleep(1500);   // let it settle before its ports are used
                            return true;
                        }
                        if (heard == currentBase && sw.ElapsedMilliseconds - lastSend > 8000)
                        {
                            lastSend = sw.ElapsedMilliseconds;
                            send();   // still on the old port: the first one may have been lost
                        }
                    }
                }
            }
            Log.Warning("[PICO-PORTS] {Ip} did not report base port {New} within 30 s", host, newBase);
            return false;
        }

        /// <summary>A small notice while CONNECT waits for a PicoTuner (the window can't redraw meanwhile).</summary>
        private static IDisposable WaitNotice(string text)
        {
            System.Windows.Forms.Form f = null;
            try
            {
                var owner = System.Windows.Forms.Application.OpenForms.Count > 0 ? System.Windows.Forms.Application.OpenForms[0] : null;
                if (owner == null || owner.InvokeRequired) return new Done(null);
                f = new System.Windows.Forms.Form
                {
                    FormBorderStyle = System.Windows.Forms.FormBorderStyle.None,
                    StartPosition = System.Windows.Forms.FormStartPosition.CenterParent,
                    ShowInTaskbar = false,
                    TopMost = true,
                    BackColor = System.Drawing.Color.FromArgb(14, 30, 48),
                    Size = new System.Drawing.Size(460, 110),
                    Padding = new System.Windows.Forms.Padding(2)
                };
                var label = new System.Windows.Forms.Label
                {
                    Dock = System.Windows.Forms.DockStyle.Fill,
                    Text = text,
                    ForeColor = System.Drawing.Color.FromArgb(230, 238, 245),
                    BackColor = System.Drawing.Color.FromArgb(7, 17, 29),
                    Font = new System.Drawing.Font("Segoe UI", 11f),
                    TextAlign = System.Drawing.ContentAlignment.MiddleCenter
                };
                f.Controls.Add(label);
                f.Show(owner);
                f.Location = new System.Drawing.Point(owner.Left + (owner.Width - f.Width) / 2, owner.Top + (owner.Height - f.Height) / 2);
                f.Refresh();
            }
            catch (Exception ex) { Log.Debug(ex, "[PICO-PORTS] notice"); }
            return new Done(f);
        }

        private sealed class Done : IDisposable
        {
            private System.Windows.Forms.Form _f;
            public Done(System.Windows.Forms.Form f) { _f = f; }
            public void Dispose() { try { _f?.Close(); _f?.Dispose(); } catch { } _f = null; }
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
