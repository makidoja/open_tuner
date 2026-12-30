using System;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using opentuner.MediaSources.Network;
using opentuner.Utilities;

namespace opentuner
{
    /// <summary>The saved default setup: what DATV-OT starts with (SOURCE SETTINGS ▼ → Save this setup as the default).</summary>
    public class StartupSetupSettings
    {
        public bool Saved;
        public DateTime SavedUtc;
        public string SourceName = "";
        public int SourceIndex = -1;
        public bool Connect;                                     // it was connected: connect at start
        public ScanChannel[] Tuning = new ScanChannel[GlobalDefines.MaxReceivers];      // receiver windows (null: a stream window or unused)
        public StreamEntry[] Streams = new StreamEntry[GlobalDefines.MaxReceivers];     // what each stream window plays
    }

    /// <summary>
    /// Save the current setup as the default and start with it: the source, connected or not, each
    /// receiver's frequency / LO / SR / RF input, and the stream in each stream window. Streams are
    /// otherwise cleared at every start; a saved default brings its own back.
    /// </summary>
    public sealed partial class ModernConceptForm
    {
        private static readonly SettingsManager<StartupSetupSettings> StartupSetupStore = new SettingsManager<StartupSetupSettings>("startup_setup");
        private StartupSetupSettings startupSetup;
        private Timer startupSetupTimer;
        private DateTime startupSetupBegan;
        private bool startupSetupConnecting;

        internal bool HasSavedSetup => LoadStartupSetup().Saved;

        /// <summary>The stream source playing the stream windows: beside a receiver (StreamMix), or Network streams itself.</summary>
        private static NetworkStreamSource StreamNet()
        {
            return StreamMix.Active && StreamMix.Net != null ? StreamMix.Net : NetworkStreamSource.Current;
        }

        private StartupSetupSettings LoadStartupSetup()
        {
            StartupSetupSettings s;
            try { s = StartupSetupStore.LoadSettings(new StartupSetupSettings()); } catch { s = new StartupSetupSettings(); }
            if (s.Tuning == null || s.Tuning.Length != GlobalDefines.MaxReceivers) s.Tuning = Grow(s.Tuning);
            if (s.Streams == null || s.Streams.Length != GlobalDefines.MaxReceivers) s.Streams = Grow(s.Streams);
            return s;
        }

        private static T[] Grow<T>(T[] a) where T : class
        {
            var r = new T[GlobalDefines.MaxReceivers];
            for (int i = 0; a != null && i < a.Length && i < r.Length; i++) r[i] = a[i];
            return r;
        }

        /// <summary>SOURCE SETTINGS ▼ → Save this setup as the default.</summary>
        internal void SaveStartupSetup()
        {
            var s = new StartupSetupSettings
            {
                Saved = true,
                SavedUtc = DateTime.UtcNow,
                SourceIndex = sourceCombo.SelectedIndex,
                SourceName = Convert.ToString(sourceCombo.SelectedItem) ?? "",
                Connect = backend.BackendSourceInitialised
            };
            var lines = new System.Collections.Generic.List<string>();
            var net = StreamNet();
            for (int rx = 0; rx < MaxRx; rx++)
            {
                if (!s.Connect || rx >= visibleTuners) continue;
                char l = (char)('A' + rx);
                if (StreamOnly(rx))
                {
                    StreamEntry e = net != null ? net.Assigned(rx) : null;
                    if (e != null && !string.IsNullOrWhiteSpace(e.Url))
                    {
                        s.Streams[rx] = new StreamEntry(e.Title, e.Url);
                        lines.Add("RX " + l + ": stream " + (string.IsNullOrWhiteSpace(e.Title) ? e.Url : e.Title));
                    }
                    continue;
                }
                ScanChannel ch = CurrentTuning(rx);
                if (ch == null) continue;
                s.Tuning[rx] = ch;
                lines.Add("RX " + l + ": " + ch.FreqMHz.ToString("0.000", CultureInfo.InvariantCulture) + " MHz, " + ch.SrKs + " kS" +
                          (ch.LoMHz > 0 ? ", LO " + ch.LoMHz.ToString("0.###", CultureInfo.InvariantCulture) : "") + ", RF " + (ch.Rf == 1 ? "B" : "A"));
            }
            try { StartupSetupStore.SaveSettings(s); }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Saving the default setup"); MessageBox.Show(this, "The setup could not be saved:\n" + ex.Message, "Default setup"); return; }
            Serilog.Log.Information("Default setup saved: {Source}, connect {Connect}; {Lines}", s.SourceName, s.Connect, string.Join("; ", lines));
            MessageBox.Show(this,
                "DATV-OT will start with this setup:\n\n" + s.SourceName + (s.Connect ? ", connected" : ", not connected") +
                (lines.Count > 0 ? "\n" + string.Join("\n", lines) : "") +
                "\n\nSave again at any time to change it, or SOURCE SETTINGS ▼ → Clear the saved default.",
                "Default setup saved", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        internal void ClearStartupSetup()
        {
            try { StartupSetupStore.SaveSettings(new StartupSetupSettings()); } catch { }
            Serilog.Log.Information("Default setup cleared");
            MessageBox.Show(this, "The saved default is cleared: DATV-OT starts as before (last source, no streams).", "Default setup");
        }

        /// <summary>What the window is tuned to now (the tune box, which follows the receiver's status).</summary>
        private ScanChannel CurrentTuning(int rx)
        {
            var inv = CultureInfo.InvariantCulture;
            decimal f = 0, lo = 0;
            Control[] ft = Controls.Find("ModernFrequencyText" + rx, true);
            if (ft.Length == 0 || !decimal.TryParse(ft[0].Text.Trim(), NumberStyles.Float, inv, out f) || f <= 0)
                f = freqInputs[rx] != null ? freqInputs[rx].Value : 0;
            if (f <= 0) return null;
            Control[] lt = Controls.Find("ModernLoText" + rx, true);
            if (lt.Length > 0) decimal.TryParse(lt[0].Text.Trim(), NumberStyles.Float, inv, out lo);
            int sr = srInputs[rx] != null ? (int)srInputs[rx].Value : 0;
            Control[] sc = Controls.Find("ModernSrCombo" + rx, true);
            int v;
            if (sc.Length > 0 && int.TryParse(sc[0].Text.Trim(), NumberStyles.Integer, inv, out v) && v > 0) sr = v;
            if (sr <= 0) return null;
            int rf = 0;
            Control[] rc = Controls.Find("ModernRfInput" + rx, true);
            if (rc.Length > 0 && rc[0] is ComboBox rcb && rcb.SelectedIndex >= 0) rf = rcb.SelectedIndex;
            return new ScanChannel { FreqMHz = f, LoMHz = lo, SrKs = sr, Rf = rf };
        }

        /// <summary>At start: select the saved source and, if it was connected, connect once the hardware is ready.</summary>
        private void BeginStartupSetup()
        {
            if (ModernScreenshotMode.Active) return;
            startupSetup = LoadStartupSetup();
            if (!startupSetup.Saved) { startupSetup = null; return; }
            int idx = startupSetup.SourceIndex;
            // The source list can change between versions: find it by name first.
            for (int i = 0; i < sourceCombo.Items.Count; i++)
                if (string.Equals(Convert.ToString(sourceCombo.Items[i]), startupSetup.SourceName, StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
            if (idx >= 0 && idx < sourceCombo.Items.Count && sourceCombo.SelectedIndex != idx)
            {
                backend.BackendSelectedSourceIndex = idx;
                sourceCombo.SelectedIndex = idx;
            }
            Serilog.Log.Information("Default setup: {Source}, connect {Connect}", sourceCombo.SelectedItem, startupSetup.Connect);
            if (!startupSetup.Connect) { startupSetup = null; return; }
            startupSetupBegan = DateTime.UtcNow;
            startupSetupTimer = new Timer { Interval = 500 };
            startupSetupTimer.Tick += delegate { StartupSetupTick(); };
            startupSetupTimer.Start();
        }

        private void StartupSetupTick()
        {
            try
            {
                if (startupSetup == null) { startupSetupTimer.Stop(); return; }
                double waited = (DateTime.UtcNow - startupSetupBegan).TotalSeconds;
                if (!startupSetupConnecting)
                {
                    if (backend.BackendSourceInitialised) { startupSetupConnecting = true; startupSetupBegan = DateTime.UtcNow; return; }   // connected by hand meanwhile
                    if (connectButtonAllowed && renderedButtonState == ReceiverButtonState.Ready && waited > 1.0)
                    {
                        Serilog.Log.Information("Default setup: connecting {Source}", sourceCombo.SelectedItem);
                        startupSetupConnecting = true;
                        startupSetupBegan = DateTime.UtcNow;
                        Connect();
                        if (!backend.BackendSourceInitialised && !connectRequested) EndStartupSetup("the connect failed");
                        return;
                    }
                    if (waited > 45) EndStartupSetup("the receiver was not ready in 45 s");
                    return;
                }
                // Connected: let the source settle, then tune and start the streams.
                if (!backend.BackendSourceInitialised) { if (waited > 20) EndStartupSetup("not connected"); return; }
                if (waited < 2.5) return;
                ApplyStartupSetup(startupSetup);
                EndStartupSetup(null);
            }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Default setup"); EndStartupSetup("error"); }
        }

        private void EndStartupSetup(string why)
        {
            if (why != null) Serilog.Log.Warning("Default setup: stopped, {Why}", why);
            startupSetup = null;
            if (startupSetupTimer != null) { startupSetupTimer.Stop(); startupSetupTimer.Dispose(); startupSetupTimer = null; }
        }

        private void ApplyStartupSetup(StartupSetupSettings s)
        {
            var net = StreamNet();
            for (int rx = 0; rx < MaxRx; rx++)
            {
                char l = (char)('A' + rx);
                StreamEntry e = s.Streams[rx];
                if (e != null && !string.IsNullOrWhiteSpace(e.Url) && net != null && rx < visibleTuners)
                {
                    string err = StreamMix.Active ? StreamMix.PlayIn(rx, e) : net.Play(rx, e);
                    Serilog.Log.Information("Default setup RX {Rx}: stream {Url} {Result}", l, e.Url, string.IsNullOrEmpty(err) ? "started" : err);
                    continue;
                }
                ScanChannel ch = s.Tuning[rx];
                if (ch == null || !CanScan(rx) || channelScanner.IsScanning(rx)) continue;
                Serilog.Log.Information("Default setup RX {Rx}: {Channel}, LO {Lo} MHz", l, ch, ch.LoMHz);
                TuneChannel(rx, ch);
            }
            RefreshStreamTuneBoxes();
            ModernReceiverBottomLayoutPass.Relayout(this);
        }
    }
}
