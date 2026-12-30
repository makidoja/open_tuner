using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Linq;
using System.Windows.Forms;
using opentuner.ExtraFeatures.BATCSpectrum;
using opentuner.Utilities;

namespace opentuner
{
    internal static class ModernBatcSpectrumPass
    {
        private static bool attached;
        private static ModernBatcSpectrumControl display;
        private static Label spectrumTitle;
        private static readonly Label[] receiverSquares = new Label[GlobalDefines.MaxReceivers];
        private static readonly Label[] receiverNames = new Label[GlobalDefines.MaxReceivers];
        private static Label scanHeader, rotateHeader, recordHeader, statusHeader;
        private static readonly CheckBox[] autoRecordChecks = new CheckBox[GlobalDefines.MaxReceivers];
        private static ToolTip stripTips;

        // The spectrum's source: QO-100 (BATC wideband spectrum) or SDR (sdrwh on this PC).
        public class SpectrumSourceSettings { public bool Sdr = false; public int Unit = 0; }
        // More SDRs on this PC (SDR 2-4): a spectrum button each, beside SDR 1's.
        private static readonly Button[] sourceMoreSdr = new Button[MediaSources.WinterHill.WinterHillSettings.MoreSdrs];
        private static int spectrumUnit;                 // 0: SDR 1; n: the more SDR in settings row n - 1 (SDR n + 1)
        private static bool spectrumSdr;
        private static int[] moreSdrRows = new int[0];
        private static DateTime moreSdrRowsRead = DateTime.MinValue;

        /// <summary>The more SDRs ticked in the settings, when the SDR on this PC is the receiver (cached 3 s).</summary>
        private static int[] MoreSdrRows()
        {
            if ((DateTime.UtcNow - moreSdrRowsRead).TotalSeconds < 3) return moreSdrRows;
            moreSdrRowsRead = DateTime.UtcNow;
            try
            {
                var wh = new SettingsManager<MediaSources.WinterHill.WinterHillSettings>("winterhill_settings")
                    .LoadSettings(new MediaSources.WinterHill.WinterHillSettings());
                wh.Normalize();
                var rows = new List<int>();
                if (wh.DefaultInterface == 4)
                    for (int i = 0; i < MediaSources.WinterHill.WinterHillSettings.MoreSdrs; i++) if (wh.SdrMoreEnabled[i]) rows.Add(i);
                moreSdrRows = rows.ToArray();
            }
            catch { }
            return moreSdrRows;
        }
        private static Button sourceQo, sourceSdr, heardButton, lnbReset;
        private static Label lnbLabel;
        private static Button audioFollow;
        private static int lnbX = -1;
        private static Timer lnbTimer;
        // 5-8 receivers: tabs on the top panel, the spectrum or the selected receiver's details.
        // SIGNAL: Tuner Data and the signal meters side by side; INFO: Current, TS Info and PIDs.
        private static readonly string[] DetailTabNames = { "SPECTRUM", "SIGNAL", "INFO" };
        private static Button[] detailTabs;
        private static Panel detailsHost, spectrumCard;
        internal static Panel DetailsHost => detailsHost != null && !detailsHost.IsDisposed && detailsHost.Visible ? detailsHost : null;

        private static Font titleFont, bigTitleFont;
        private static Color titleColour;
        private static int titleHeight;

        /// <summary>The details tabs' title: the receiver and its station's callsign, large and in the
        /// receiver's colour, so it is plain whose figures these are.</summary>
        internal static void SetDetailsTitle(ModernConceptForm form)
        {
            if (spectrumTitle == null || spectrumTitle.IsDisposed || form == null || form.DetailsPage < 0 || !form.TileMode) return;
            if (bigTitleFont == null) bigTitleFont = new Font("Segoe UI Semibold", 15f);
            int rx = form.DetailsTuner;
            string call = form.ServiceName(rx);
            string text = "RX " + (char)('A' + rx) + "   " + (string.IsNullOrWhiteSpace(call) ? "—" : call.Trim()) +
                          "   ·   " + DetailTabNames[form.DetailsPage + 1];
            if (spectrumTitle.Text != text) spectrumTitle.Text = text;
            if (spectrumTitle.Font != bigTitleFont) spectrumTitle.Font = bigTitleFont;
            Color c = ModernLastHeard.RxColours[rx];
            if (spectrumTitle.ForeColor != c) spectrumTitle.ForeColor = c;
            if (spectrumTitle.Top != 0) spectrumTitle.Top = 0;
            if (spectrumTitle.Height != 28) spectrumTitle.Height = 28;
        }

        internal static void RefreshDetails(ModernConceptForm form)
        {
            if (spectrumCard != null && !spectrumCard.IsDisposed) LayoutDisplay(spectrumCard);
        }

        private static void EnsureDetailTabs(Panel card)
        {
            if (detailTabs != null) return;
            spectrumCard = card;
            detailsHost = new Panel { Name = "ModernDetailsHost", BackColor = Color.FromArgb(13, 28, 45), Visible = false };
            card.Controls.Add(detailsHost);
            detailTabs = new Button[DetailTabNames.Length];
            for (int i = 0; i < detailTabs.Length; i++)
            {
                int page = i - 1;
                Button b = MakeSourceButton(card, DetailTabNames[i]);
                b.Visible = false;
                b.Width = i == 0 ? 76 : 66;
                b.Click += delegate
                {
                    ModernConceptForm f = card.FindForm() as ModernConceptForm;
                    if (f == null) return;
                    f.DetailsPage = page;
                    LayoutDisplay(card);
                    ModernReceiverBottomLayoutPass.Relayout(f);
                };
                stripTips?.SetToolTip(b, page < 0 ? "The spectrum (click a signal to tune)"
                    : (page == 0 ? "Tuner data and the signal meters" : "Current, TS info and PIDs") +
                      " of the chosen receiver (click a receiver's header to choose it)");
                detailTabs[i] = b;
            }
            // Tiles: AUDIO FOLLOWS (latch): picking a receiver by its header gives it the sound, the rest mute.
            audioFollow = MakeSourceButton(card, "AUDIO FOLLOWS");
            audioFollow.Width = 96;
            audioFollow.Visible = false;
            stripTips?.SetToolTip(audioFollow, "On: clicking a receiver's header gives it the sound and mutes the others");
            audioFollow.Click += delegate
            {
                ModernConceptForm f = card.FindForm() as ModernConceptForm;
                if (f == null) return;
                f.AudioFollowsPick = !f.AudioFollowsPick;
                LayoutDisplay(card);
            };
        }
        private static string qoTitle;

        private static readonly Color SwitchOn = Color.FromArgb(28, 139, 253);
        private static readonly Color SwitchOff = Color.FromArgb(18, 38, 60);

        private static Button MakeSourceButton(Panel card, string text)
        {
            Button b = new Button
            {
                Text = text,
                FlatStyle = FlatStyle.Flat,
                Size = new Size(58, 20),
                Font = new Font("Segoe UI Semibold", 7.5f),
                ForeColor = Color.White,
                BackColor = SwitchOff,
                TabStop = false,
                Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderColor = Color.FromArgb(37, 67, 94);
            b.FlatAppearance.BorderSize = 1;
            card.Controls.Add(b);
            b.BringToFront();
            return b;
        }

        private static void SetSpectrumSource(bool sdr, bool save) { SetSpectrumSource(sdr, spectrumUnit, save); }

        /// <summary>QO-100 (BATC), or the spectrum of SDR 1 (unit 0) or a more SDR (unit n: settings row n - 1).</summary>
        private static void SetSpectrumSource(bool sdr, int unit, bool save)
        {
            if (display == null || display.IsDisposed) return;
            int port = 9950;
            var ports = new List<int>();
            int[] rows = MoreSdrRows();
            if (unit > 0 && Array.IndexOf(rows, unit - 1) < 0) unit = 0;     // that SDR is no longer set up
            try
            {
                var wh = new SettingsManager<MediaSources.WinterHill.WinterHillSettings>("winterhill_settings")
                    .LoadSettings(new MediaSources.WinterHill.WinterHillSettings());
                // The SDR on this PC is the receiver, or receivers 5-8 with the PicoTuners (its own base port);
                // SDR 2-4 each send theirs on base + 100 x (row + 1) + 50.
                port = (wh.DefaultInterface == 2 && wh.ThirdUnitKind == 2 ? wh.ThirdUnitBasePort : wh.SdrBasePort) + 50;
                ports.Add(port);
                foreach (int row in rows) ports.Add(wh.SdrBasePort + 100 * (row + 1) + 50);
                if (unit > 0) port = wh.SdrBasePort + 100 * unit + 50;
            }
            catch { }
            if (ports.Count == 0) ports.Add(port);
            spectrumSdr = sdr;
            spectrumUnit = unit;
            display.SetSdrSource(sdr, port, ports.ToArray());
            PaintSourceButtons();
            if (spectrumTitle != null && !spectrumTitle.IsDisposed)
            {
                if (qoTitle == null) qoTitle = spectrumTitle.Text;
                spectrumTitle.Text = !sdr ? qoTitle : rows.Length > 0 ? "SDR " + (unit + 1) + " SPECTRUM (THIS PC) — QUICK TUNE" : "SDR SPECTRUM (THIS PC) — QUICK TUNE";
            }
            if (save)
            {
                try
                {
                    new SettingsManager<SpectrumSourceSettings>("spectrum_source")
                        .SaveSettings(new SpectrumSourceSettings { Sdr = sdr, Unit = unit });
                }
                catch { }
            }
        }

        private static void PaintSourceButtons()
        {
            if (sourceQo != null) sourceQo.BackColor = spectrumSdr ? SwitchOff : SwitchOn;
            if (sourceSdr != null) sourceSdr.BackColor = spectrumSdr && spectrumUnit == 0 ? SwitchOn : SwitchOff;
            for (int i = 0; i < sourceMoreSdr.Length; i++)
                if (sourceMoreSdr[i] != null) sourceMoreSdr[i].BackColor = spectrumSdr && spectrumUnit == i + 1 ? SwitchOn : SwitchOff;
        }

        /// <summary>SDR 2-4's buttons show when they are set up; the SDR button reads SDR 1 then. True if that changed.</summary>
        private static bool RefreshMoreSdrButtons()
        {
            int[] rows = MoreSdrRows();
            bool changed = false;
            for (int i = 0; i < sourceMoreSdr.Length; i++)
            {
                Button b = sourceMoreSdr[i];
                if (b == null || b.IsDisposed) continue;
                bool want = Array.IndexOf(rows, i) >= 0;
                if (b.Visible != want) { b.Visible = want; changed = true; }
            }
            if (sourceSdr != null && !sourceSdr.IsDisposed)
            {
                string text = rows.Length > 0 ? "SDR 1" : "SDR";
                if (sourceSdr.Text != text) { sourceSdr.Text = text; changed = true; }
            }
            if (spectrumSdr && spectrumUnit > 0 && Array.IndexOf(rows, spectrumUnit - 1) < 0) { SetSpectrumSource(true, 0, false); changed = true; }
            return changed;
        }

        // Compact control strip to the right of the spectrum: one row per
        // receiver under column headers (RX | AUTO SCAN | ROTATE 30s | AUTO REC | STATUS).
        private const int StripWidth = 440;
        private const int HeaderHeight = 16;
        private const int RowHeight = 19;
        private const int ColRx = 0;           // colour square + "RX A"
        private const int ColScan = 46;        // first of three equal columns
        // AUTO SCAN, ROTATE and AUTO REC are buttons (click to step through their states); STATUS takes the rest.
        private const int ColWidth = 66;
        private const int StatusWidth = StripWidth - ColScan - 3 * ColWidth;
        private const int ScanColWidth = ColWidth;
        private const int RotateColWidth = ColWidth;
        private const int ColRotate = ColScan + ColWidth;
        private const int ColRecord = ColRotate + ColWidth;
        private const int ColBand = -1000;                      // (SCAN FOR is now in the AUTO SCAN button)
        private const int ColStatus = ColRecord + ColWidth;
        private static readonly Button[] bandButtons = new Button[GlobalDefines.MaxReceivers];
        private static readonly Button[] scanButtons = new Button[GlobalDefines.MaxReceivers];
        private static readonly Button[] rotateButtons = new Button[GlobalDefines.MaxReceivers];
        private static readonly Button[] recButtons = new Button[GlobalDefines.MaxReceivers];
        private static readonly int[] RotateSteps = { 0, 30, 60, 120 };
        private static readonly Color StateOff = Color.FromArgb(19, 40, 62);

        /// <summary>One colour per state, so each receiver's mode reads at a glance.</summary>
        private static Color ScanColour(int state)
        {
            switch (state) { case 1: return Color.FromArgb(30, 136, 229); case 2: return Color.FromArgb(126, 87, 194); case 3: return Color.FromArgb(0, 150, 136); default: return StateOff; }
        }

        private static Color RotateColour(int seconds)
        {
            switch (seconds) { case 30: return Color.FromArgb(200, 120, 20); case 60: return Color.FromArgb(230, 81, 0); case 120: return Color.FromArgb(173, 20, 87); default: return StateOff; }
        }

        private static Button StateButton(Control card, string tip)
        {
            var b = new Button
            {
                FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI Semibold", 7f), ForeColor = Color.White,
                BackColor = StateOff, TabStop = false, Cursor = Cursors.Hand, Text = "OFF", Padding = Padding.Empty
            };
            b.FlatAppearance.BorderColor = Color.FromArgb(37, 67, 94);
            stripTips.SetToolTip(b, tip);
            card.Controls.Add(b);
            b.BringToFront();
            return b;
        }

        private static void Paint(Button b, string text, Color back)
        {
            if (b == null || b.IsDisposed) return;
            b.Text = text;
            b.BackColor = back;
            b.FlatAppearance.BorderColor = back == StateOff ? Color.FromArgb(37, 67, 94) : back;
            b.Invalidate();
        }

        /// <summary>The three buttons from the (hidden) Auto Scan, Rotate and Auto Record state.</summary>
        internal static void PaintStripButtons(ModernConceptForm form, int rx)
        {
            CheckBox[] scans = GetField<CheckBox[]>(form, "autoScanEnabled");
            CheckBox[] rotates = GetField<CheckBox[]>(form, "rotate30Seconds");
            bool scanOn = scans != null && scans[rx] != null && scans[rx].Checked;
            int band = form.AutoScanBand(rx);
            int scanState = scanOn ? 1 + band : 0;
            Paint(scanButtons[rx], scanOn ? BandNames[band] : "OFF", ScanColour(scanState));
            bool rotateOn = scanOn && rotates != null && rotates[rx] != null && rotates[rx].Checked;
            int secs = rotateOn ? form.RotateSeconds(rx) : 0;
            Paint(rotateButtons[rx], rotateOn ? secs + "s" : "OFF", RotateColour(secs));
            bool rec = autoRecordChecks[rx] != null && autoRecordChecks[rx].Checked;
            Paint(recButtons[rx], rec ? "ON" : "OFF", rec ? Color.FromArgb(198, 40, 40) : StateOff);
        }
        private static Label bandHeader;
        internal static readonly string[] BandNames = { "ALL", "WIDE", "NARROW" };

        internal static void SetReceiverIndicatorVisibility(int receiverCount)
        {
            for (int i = 0; i < receiverSquares.Length; i++)
            {
                if (receiverSquares[i] != null && !receiverSquares[i].IsDisposed)
                    receiverSquares[i].Visible = i < receiverCount;
                if (receiverNames[i] != null && !receiverNames[i].IsDisposed)
                    receiverNames[i].Visible = i < receiverCount;
                if (autoRecordChecks[i] != null && !autoRecordChecks[i].IsDisposed)
                    autoRecordChecks[i].Visible = i < receiverCount;
                if (bandButtons[i] != null && !bandButtons[i].IsDisposed)
                    bandButtons[i].Visible = i < receiverCount;
                foreach (var b in new[] { scanButtons[i], rotateButtons[i], recButtons[i] })
                    if (b != null && !b.IsDisposed) b.Visible = i < receiverCount;
            }
        }

        private static Label MakeHeader(Panel card, string text)
        {
            Label header = new Label
            {
                Text = text,
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleCenter,
                AutoEllipsis = true,
                ForeColor = Color.FromArgb(155, 196, 225),
                BackColor = Color.FromArgb(13, 28, 45),
                Font = new Font("Segoe UI Semibold", 7f)
            };
            card.Controls.Add(header);
            header.BringToFront();
            return header;
        }

        public static void Attach(ModernConceptForm form)
        {
            if (attached || form == null) return;
            attached = true;

            // Minimum window size follows the number of receivers shown
            // (ModernConceptForm.MinimumSizeFor); a fixed 1500 px blocked small screens.
            form.UpdateMinimumSize();

            form.Shown += delegate { ReplaceLegacySpectrum(form); };
        }

        private static T GetField<T>(ModernConceptForm form, string name) where T : class
        {
            FieldInfo field = typeof(ModernConceptForm).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            return field == null ? null : field.GetValue(form) as T;
        }

        private static void ReplaceLegacySpectrum(ModernConceptForm form)
        {
            FieldInfo boxField = typeof(ModernConceptForm).GetField("batcSpectrumBox", BindingFlags.Instance | BindingFlags.NonPublic);
            PictureBox legacyBox = boxField == null ? null : boxField.GetValue(form) as PictureBox;
            if (legacyBox == null || legacyBox.Parent == null) return;

            Panel card = legacyBox.Parent as Panel;
            if (card == null) return;

            // Centre the BATC title across the whole section rather than leaving it
            // tucked against the left edge.
            foreach (Control control in card.Controls)
            {
                Label label = control as Label;
                if (label != null && (label.Text ?? "").IndexOf("BATC WIDEBAND QUICK TUNE", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    spectrumTitle = label;
                    spectrumTitle.AutoSize = false;
                    spectrumTitle.TextAlign = ContentAlignment.MiddleCenter;
                    spectrumTitle.Height = 20;
                    break;
                }
            }

            FieldInfo oldSpectrumField = typeof(ModernConceptForm).GetField("batcSpectrum", BindingFlags.Instance | BindingFlags.NonPublic);
            BATCSpectrum oldSpectrum = oldSpectrumField == null ? null : oldSpectrumField.GetValue(form) as BATCSpectrum;

            try { oldSpectrum?.Close(); } catch { }
            try { if (oldSpectrumField != null) oldSpectrumField.SetValue(form, null); } catch { }

            try
            {
                Image oldImage = legacyBox.Image;
                legacyBox.Image = null;
                oldImage?.Dispose();
            }
            catch { }

            try { card.Controls.Remove(legacyBox); } catch { }
            try { legacyBox.Dispose(); } catch { }

            PictureBox compatibilityBox = new PictureBox
            {
                Name = "LegacySpectrumCompatibilityPlaceholder",
                Visible = false,
                Enabled = false,
                Size = new Size(1, 1),
                Location = new Point(0, 0)
            };
            try { boxField?.SetValue(form, compatibilityBox); } catch { }

            MainForm backend = GetField<MainForm>(form, "backend");
            NumericUpDown[] freqInputs = GetField<NumericUpDown[]>(form, "freqInputs");
            NumericUpDown[] srInputs = GetField<NumericUpDown[]>(form, "srInputs");
            if (backend == null || freqInputs == null || srInputs == null) return;

            display = new ModernBatcSpectrumControl
            {
                Name = "ModernBatcSpectrum",
                BackColor = Color.FromArgb(13, 28, 45),
                Location = new Point(12, 31),
                Size = new Size(Math.Min(1140, Math.Max(300, card.ClientSize.Width - 24)), 108),
                Anchor = AnchorStyles.Top
            };

            display.OnSignalSelected += delegate(int receiver, uint freqKHz, uint srKs)
            {
                if (form.IsDisposed) return;
                form.BeginInvoke((MethodInvoker)delegate
                {
                    int tuner = receiver;
                    if (tuner < 0 || tuner >= form.ModernReceiverCount ||
                        tuner >= freqInputs.Length || tuner >= srInputs.Length) return;
                    decimal mhz = freqKHz / 1000M;
                    if (mhz >= freqInputs[tuner].Minimum && mhz <= freqInputs[tuner].Maximum)
                        freqInputs[tuner].Value = mhz;
                    if (srKs >= srInputs[tuner].Minimum && srKs <= srInputs[tuner].Maximum)
                        srInputs[tuner].Value = srKs;
                    backend.BackendTune(tuner, freqKHz, srKs);
                });
            };

            card.Controls.Add(display);

            sourceQo = MakeSourceButton(card, "QO-100");
            sourceSdr = MakeSourceButton(card, "SDR");
            for (int i = 0; i < sourceMoreSdr.Length; i++)
            {
                int unit = i + 1;
                sourceMoreSdr[i] = MakeSourceButton(card, "SDR " + (i + 2));
                sourceMoreSdr[i].Visible = false;
                sourceMoreSdr[i].Click += delegate { SetSpectrumSource(true, unit, true); };
                (stripTips = stripTips ?? new ToolTip()).SetToolTip(sourceMoreSdr[i], "Spectrum from SDR " + (i + 2) + " on this PC (click a signal to tune a receiver to it)");
            }
            heardButton = MakeSourceButton(card, "HEARD");
            heardButton.Click += delegate { ModernLastHeard.ShowWindow(card.FindForm()); };
            // The SDR's learned LNB error (from the QO-100 beacon or a lock), and RESET to forget it.
            lnbLabel = new Label
            {
                AutoSize = true, Font = new Font("Segoe UI", 8f), ForeColor = Color.FromArgb(150, 170, 190),
                BackColor = Color.Transparent, Visible = false
            };
            card.Controls.Add(lnbLabel);
            lnbReset = MakeSourceButton(card, "RESET");
            lnbReset.Visible = false;
            lnbReset.Click += delegate { MediaSources.WinterHill.WinterHillSource.ResetSdrLnb(); };
            lnbTimer = new Timer { Interval = 1000 };
            lnbTimer.Tick += delegate
            {
                if (lnbLabel == null || lnbLabel.IsDisposed) { lnbTimer.Stop(); return; }
                if (RefreshMoreSdrButtons()) LayoutDisplay(card);
                double lnb = MediaSources.WinterHill.WinterHillSource.SdrLnbErrorKhz;
                bool show = MediaSources.WinterHill.WinterHillSource.SdrRunning && !double.IsNaN(lnb);
                if (lnbLabel.Visible != show) { lnbLabel.Visible = show; lnbReset.Visible = show; }
                if (show)
                {
                    string text = "LNB " + (lnb > 0 ? "+" : lnb < 0 ? "\u2212" : "") + Math.Abs(lnb).ToString("0", System.Globalization.CultureInfo.InvariantCulture) +
                        " kHz" + (MediaSources.WinterHill.WinterHillSource.SdrLnbFromBeacon ? " (beacon)" : "");
                    if (lnbLabel.Text != text) lnbLabel.Text = text;
                    int x = lnbX > 0 ? lnbX : heardButton.Right + 10;
                    lnbLabel.Location = new Point(x, 5);
                    lnbReset.Location = new Point(lnbLabel.Right + 4, 3);
                    lnbLabel.BringToFront(); lnbReset.BringToFront();
                }
            };
            lnbTimer.Start();
            stripTips = stripTips ?? new ToolTip();
            stripTips.SetToolTip(sourceQo, "BATC wideband spectrum of QO-100");
            stripTips.SetToolTip(sourceSdr, "Spectrum from the SDR on this PC (receiver type: SDR on this PC), for use away from QO-100.\r\n" +
                MediaSources.WinterHill.WinterHillSource.OnAirCredit);
            stripTips.SetToolTip(heardButton, "Last heard stations and each receiver's MER over the last 10 minutes");
            stripTips.SetToolTip(lnbLabel, "The LNB's frequency error the SDR has found (from the QO-100 beacon, or a station it locked to): it tunes and draws its spectrum with it");
            stripTips.SetToolTip(lnbReset, "Forget the LNB error: the SDR measures it again from the QO-100 beacon");
            sourceQo.Click += delegate { SetSpectrumSource(false, true); };
            sourceSdr.Click += delegate { SetSpectrumSource(true, 0, true); };
            bool startSdr = false;
            int startUnit = 0;
            try
            {
                var ss = new SettingsManager<SpectrumSourceSettings>("spectrum_source").LoadSettings(new SpectrumSourceSettings());
                startSdr = ss.Sdr;
                startUnit = Math.Max(0, Math.Min(sourceMoreSdr.Length, ss.Unit));
            }
            catch { }
            RefreshMoreSdrButtons();
            SetSpectrumSource(startSdr, startUnit, false);
            // The original PictureBox is replaced above; restore Auto Scan
            // controls as children of the actual visible modern spectrum.
            FieldInfo activeField = typeof(ModernConceptForm).GetField(
                "activeQuickTuneSpectrum", BindingFlags.Instance | BindingFlags.NonPublic);
            activeField?.SetValue(form, display);
            display.SetReceiverCount(form.ModernReceiverCount);
            stripTips = stripTips ?? new ToolTip();
            scanHeader = MakeHeader(card, "AUTO SCAN");
            rotateHeader = MakeHeader(card, "ROTATE");
            recordHeader = MakeHeader(card, "AUTO REC");
            statusHeader = MakeHeader(card, "STATUS");
            stripTips.SetToolTip(scanHeader, "Click a receiver's button: OFF, ALL, WIDE (1 MS and above) or NARROW (500 kS and below)");
            stripTips.SetToolTip(rotateHeader, "Click a receiver's button: OFF, or move to another station every 30, 60 or 120 s");
            CheckBox[] scanChecks = GetField<CheckBox[]>(form, "autoScanEnabled");
            if (scanChecks != null)
            {
                for (int rx = 0; rx < Math.Min(GlobalDefines.MaxReceivers, scanChecks.Length); rx++)
                {
                    int index = rx;
                    CheckBox check = scanChecks[rx];
                    if (check == null || check.IsDisposed)
                    {
                        // Original controls may have been disposed with the old box.
                        check = new CheckBox
                        {
                            Text = "RX " + (char)('A' + rx) + " Auto Scan",
                            Checked = false,
                            AutoSize = false,
                            Size = new Size(110, 22),
                            BackColor = Color.FromArgb(18, 38, 60),
                            ForeColor = Color.White,
                            Font = new Font("Segoe UI Semibold", 8f)
                        };
                        scanChecks[rx] = check;
                    }
                    // The column header carries the name; the box itself is just a tick.
                    check.Text = "";
                    check.AutoSize = false;
                    check.Size = new Size(16, 16);
                    check.BackColor = Color.FromArgb(13, 28, 45);
                    stripTips.SetToolTip(check, "RX " + (char)('A' + rx) + ": Auto Scan QO-100 for a free signal");
                    // The old checkbox was disposed with the legacy PictureBox.
                    // Wire the replacement control to the scan state machine.
                    check.CheckedChanged += delegate
                    {
                        form.ModernAutoScanChanged(index, check.Checked);
                    };
                    card.Controls.Add(check);
                    check.BringToFront();

                    // Match each Auto Scan group to the receiver's spectrum
                    // marker: RX1 green, RX2 yellow.
                    Label square = new Label
                    {
                        Name = "AutoScanReceiverColourRX" + (rx + 1),
                        Text = "",
                        AutoSize = false,
                        Size = new Size(11, 11),
                        BackColor = ModernLastHeard.RxColours[rx]
                    };
                    receiverSquares[rx] = square;
                    card.Controls.Add(square);
                    square.BringToFront();

                    Label name = new Label
                    {
                        Name = "AutoScanReceiverNameRX" + (rx + 1),
                        Text = "RX " + (char)('A' + rx),
                        AutoSize = false,
                        Size = new Size(32, RowHeight),
                        TextAlign = ContentAlignment.MiddleLeft,
                        ForeColor = Color.White,
                        BackColor = Color.FromArgb(13, 28, 45),
                        Font = new Font("Segoe UI Semibold", 8f)
                    };
                    receiverNames[rx] = name;
                    card.Controls.Add(name);
                    name.BringToFront();

                    // Rotate was created by ModernConceptForm but is laid out
                    // with the scan selector here, not by competing offsets.
                    CheckBox[] rotateChecks = GetField<CheckBox[]>(form, "rotate30Seconds");
                    if (rotateChecks != null && rotateChecks[rx] != null &&
                        !rotateChecks[rx].IsDisposed)
                    {
                        rotateChecks[rx].Parent = card;
                        rotateChecks[rx].Text = "";
                        rotateChecks[rx].AutoSize = false;
                        rotateChecks[rx].Size = new Size(16, 16);
                        rotateChecks[rx].BackColor = Color.FromArgb(13, 28, 45);
                        stripTips.SetToolTip(rotateChecks[rx], "RX " + (char)('A' + rx) + ": rotate between stations every 30 s");
                        rotateChecks[rx].BringToFront();
                    }
                    form.ModernAutoScanChanged(index, check.Checked);

                    // Auto Record: each locked station recorded to its own file with its callsign.
                    CheckBox autoRec = new CheckBox
                    {
                        Name = "AutoRecordRX" + (rx + 1),
                        Text = "",
                        AutoSize = false,
                        Size = new Size(16, 16),
                        BackColor = Color.FromArgb(13, 28, 45),
                        Checked = form.Backend != null && form.Backend.BackendAutoRecord(rx)
                    };
                    stripTips.SetToolTip(autoRec, "RX " + (char)('A' + rx) + ": record every station that locks, one file each, named with its callsign, date and time");
                    autoRec.CheckedChanged += delegate { form.Backend?.BackendSetAutoRecord(index, autoRec.Checked); };
                    autoRecordChecks[rx] = autoRec;
                    card.Controls.Add(autoRec);
                    autoRec.BringToFront();

                    // AUTO SCAN, ROTATE and AUTO REC as buttons: each click steps to the next state.
                    // The tick boxes stay (out of sight) as the state the scan logic reads.
                    int bRx = rx;
                    char letter = (char)('A' + rx);
                    CheckBox rotateBox = rotateChecks != null ? rotateChecks[rx] : null;
                    Button scanB = scanButtons[rx] = StateButton(card, "RX " + letter + " Auto Scan, click: OFF, ALL, WIDE (1 MS and above) or NARROW (500 kS and below)");
                    scanB.Click += delegate
                    {
                        int state = check.Checked ? 1 + form.AutoScanBand(bRx) : 0;
                        int next = (state + 1) % 4;
                        if (next == 0)
                        {
                            if (rotateBox != null) rotateBox.Checked = false;
                            check.Checked = false;
                        }
                        else
                        {
                            form.SetAutoScanBand(bRx, next - 1);
                            check.Checked = true;
                        }
                        PaintStripButtons(form, bRx);
                    };
                    Button rotateB = rotateButtons[rx] = StateButton(card, "RX " + letter + " Rotate, click: OFF, or move to another station every 30, 60 or 120 s (turns Auto Scan on)");
                    rotateB.Click += delegate
                    {
                        if (rotateBox == null) return;
                        int now = check.Checked && rotateBox.Checked ? form.RotateSeconds(bRx) : 0;
                        int at = Array.IndexOf(RotateSteps, now);
                        int next = RotateSteps[(at + 1) % RotateSteps.Length];
                        if (next == 0) rotateBox.Checked = false;
                        else
                        {
                            form.SetRotateSeconds(bRx, next);
                            if (!check.Checked) check.Checked = true;
                            if (!rotateBox.Checked) rotateBox.Checked = true;
                        }
                        PaintStripButtons(form, bRx);
                    };
                    Button recB = recButtons[rx] = StateButton(card, "RX " + letter + " Auto Record, click: ON records every station that locks, one file each, named with its callsign, date and time");
                    recB.Click += delegate { autoRec.Checked = !autoRec.Checked; PaintStripButtons(form, bRx); };
                    check.CheckedChanged += delegate { PaintStripButtons(form, bRx); };
                    if (rotateBox != null) rotateBox.CheckedChanged += delegate { PaintStripButtons(form, bRx); };
                    autoRec.CheckedChanged += delegate { PaintStripButtons(form, bRx); };
                    PaintStripButtons(form, rx);

                    Label[] statusLabels = GetField<Label[]>(form, "autoScanStatusLabels");
                    if (statusLabels != null)
                    {
                        Label status = new Label
                        {
                            Text = "OFF",
                            Name = "AutoScanStatusRX" + (rx + 1),
                            Size = new Size(StatusWidth, RowHeight),
                            AutoEllipsis = true,
                            TextAlign = ContentAlignment.MiddleCenter,
                            ForeColor = Color.FromArgb(155, 196, 225),
                            BackColor = Color.FromArgb(13, 28, 45),
                            Font = new Font("Segoe UI", 8f)
                        };
                        statusLabels[rx] = status;
                        card.Controls.Add(status);
                        status.BringToFront();
                    }
                }
            }

            LayoutDisplay(card);
            SetReceiverIndicatorVisibility(form.ModernReceiverCount);
            display.BringToFront();
            CheckBox[] rotatesForVisibility = GetField<CheckBox[]>(form, "rotate30Seconds");
            Label[] labelsForVisibility = GetField<Label[]>(form, "autoScanStatusLabels");
            for (int rx = 0; rx < GlobalDefines.MaxReceivers; rx++)
            {
                bool visible = rx < form.ModernReceiverCount;
                if (scanChecks != null && scanChecks[rx] != null) scanChecks[rx].Visible = visible;
                if (rotatesForVisibility != null && rotatesForVisibility[rx] != null)
                    rotatesForVisibility[rx].Visible = visible;
                if (autoRecordChecks[rx] != null && !autoRecordChecks[rx].IsDisposed)
                    autoRecordChecks[rx].Visible = visible;
                if (bandButtons[rx] != null && !bandButtons[rx].IsDisposed)
                    bandButtons[rx].Visible = visible;
                if (labelsForVisibility != null && labelsForVisibility[rx] != null)
                    labelsForVisibility[rx].Visible = visible;
            }

            card.Resize += delegate { LayoutDisplay(card); };
            form.FormClosed += delegate
            {
                try { display?.Close(); } catch { }
            };
        }

        private const int DisplayTop = 26;

        // Spectrum height: one lane per receiver plus the frequency axis, and
        // room for the strip's header and receiver rows.
        private static int DisplayHeight(int receivers)
        {
            // 1-2 RX keep the original 145 px card (there is room); 3-4 RX are
            // compact so the four receiver panels get the height.
            // 5-8 RX: a little taller, so the eight auto-scan rows fit beside it.
            return receivers > 4 ? 152 : receivers >= 3 ? 120 : 113;
        }

        internal static int CardHeight(int receivers)
        {
            return DisplayTop + DisplayHeight(receivers) + 6;
        }

        private static ModernConceptForm FindOwnerForm(Control control)
        {
            return control == null ? null : control.FindForm() as ModernConceptForm;
        }

        private static void LayoutDisplay(Panel card)
        {
            if (display == null || display.IsDisposed || card == null) return;

            ModernConceptForm form = FindOwnerForm(card);
            int receivers = form == null ? 2 : form.ModernReceiverCount;
            const int displayTop = DisplayTop;
            int height = DisplayHeight(receivers);
            int targetHeight = CardHeight(receivers);
            if (card.Visible && card.Height != targetHeight)
                card.Height = targetHeight;

            if (spectrumTitle != null && !spectrumTitle.IsDisposed)
            {
                spectrumTitle.Location = new Point(12, 3);
                spectrumTitle.Width = Math.Max(100, card.ClientSize.Width - 24);
            }
            if (sourceQo != null && !sourceQo.IsDisposed)
            {
                sourceQo.Location = new Point(12, 3);
                sourceQo.BringToFront();
            }
            if (sourceSdr != null && !sourceSdr.IsDisposed)
            {
                sourceSdr.Location = new Point(12 + 58 + 2, 3);
                sourceSdr.BringToFront();
            }
            int nextX = 12 + 2 * (58 + 2);
            for (int i = 0; i < sourceMoreSdr.Length; i++)
            {
                Button b = sourceMoreSdr[i];
                if (b == null || b.IsDisposed || !b.Visible) continue;
                b.Location = new Point(nextX, 3);
                b.BringToFront();
                nextX += 58 + 2;
            }
            if (heardButton != null && !heardButton.IsDisposed)
            {
                heardButton.Location = new Point(nextX + 8, 3);
                heardButton.BringToFront();
            }

            // One layout authority for one to four receiver rows. The control
            // strip is pinned to the right edge; the spectrum takes the rest.
            const int margin = 12;
            int stripLeft = Math.Max(margin + 300 + 16, card.ClientSize.Width - margin - StripWidth);
            int width = Math.Max(300, stripLeft - 16 - margin);

            display.Size = new Size(width, height);
            display.Location = new Point(margin, displayTop);

            // 5-8 receivers: SPECTRUM | CURRENT | TS INFO | TUNER DATA | SIGNAL | PIDs on the title row; a
            // receiver's details take the spectrum's place (the auto-scan strip stays).
            EnsureDetailTabs(card);
            bool tiles = form != null && form.TileMode;
            if (!tiles && form != null) form.DetailsPage = -1;
            bool details = tiles && form.DetailsPage >= 0;
            int tabX = heardButton != null ? heardButton.Right + 18 : 220;
            for (int i = 0; i < detailTabs.Length; i++)
            {
                Button b = detailTabs[i];
                b.Visible = tiles;
                if (!tiles) continue;
                b.Location = new Point(tabX, 3);
                tabX = b.Right + 2;
                bool on = form.DetailsPage == i - 1;
                b.BackColor = on ? SwitchOn : SwitchOff;
                b.BringToFront();
            }
            if (audioFollow != null && !audioFollow.IsDisposed)
            {
                audioFollow.Visible = tiles;
                if (tiles)
                {
                    audioFollow.Location = new Point(tabX + 10, 3);
                    bool follows = form.AudioFollowsPick;
                    audioFollow.BackColor = follows ? Color.FromArgb(17, 91, 59) : SwitchOff;
                    audioFollow.FlatAppearance.BorderColor = follows ? Color.FromArgb(38, 140, 86) : Color.FromArgb(37, 67, 94);
                    audioFollow.BringToFront();
                    tabX = audioFollow.Right;
                }
            }
            lnbX = tiles ? tabX + 14 : (heardButton != null ? heardButton.Right + 10 : 220);
            if (spectrumTitle != null && !spectrumTitle.IsDisposed)
            {
                if (qoTitle == null) { qoTitle = spectrumTitle.Text; titleFont = spectrumTitle.Font; titleColour = spectrumTitle.ForeColor; titleHeight = spectrumTitle.Height; }
                if (details) SetDetailsTitle(form);
                else if (spectrumTitle.Text.StartsWith("RX "))
                {
                    spectrumTitle.Text = display.SdrMode ? "SDR SPECTRUM (THIS PC) — QUICK TUNE" : qoTitle;
                    spectrumTitle.Font = titleFont;
                    spectrumTitle.ForeColor = titleColour;
                    spectrumTitle.Height = titleHeight;
                }
                if (tiles) { spectrumTitle.Left = tabX + 12; spectrumTitle.Width = Math.Max(100, stripLeft - 16 - spectrumTitle.Left); }
            }
            display.Visible = !details;
            detailsHost.Bounds = new Rectangle(margin, displayTop, width, Math.Max(40, card.ClientSize.Height - displayTop - 4));
            detailsHost.Visible = details;
            if (details) detailsHost.BringToFront();

            // 5-8 receivers: the strip starts at the top of the card (beside the title), so all rows fit.
            int headerTop = receivers > 4 ? 4 : displayTop;
            if (scanHeader != null && !scanHeader.IsDisposed)
                scanHeader.SetBounds(stripLeft + ColScan, headerTop, ScanColWidth, HeaderHeight);
            if (rotateHeader != null && !rotateHeader.IsDisposed)
                rotateHeader.SetBounds(stripLeft + ColRotate, headerTop, RotateColWidth, HeaderHeight);
            if (recordHeader != null && !recordHeader.IsDisposed)
                recordHeader.SetBounds(stripLeft + ColRecord, headerTop, ColWidth, HeaderHeight);
            if (bandHeader != null && !bandHeader.IsDisposed)
                bandHeader.SetBounds(stripLeft + ColBand, headerTop, ColWidth, HeaderHeight);
            if (statusHeader != null && !statusHeader.IsDisposed)
                statusHeader.SetBounds(stripLeft + ColStatus, headerTop, StatusWidth, HeaderHeight);

            CheckBox[] checkboxes = GetField<CheckBox[]>(form, "autoScanEnabled");
            CheckBox[] rotates = GetField<CheckBox[]>(form, "rotate30Seconds");
            Label[] statuses = GetField<Label[]>(form, "autoScanStatusLabels");
            // Rows share the card's height: 8 receivers get slimmer rows so all of them fit.
            int rows = Math.Max(1, Math.Min(GlobalDefines.MaxReceivers, form.ModernReceiverCount));
            int rowH = Math.Max(12, Math.Min(RowHeight, (card.ClientSize.Height - (headerTop + HeaderHeight + 2) - 4) / rows));
            int box = Math.Min(16, rowH - 2);
            for (int rx = 0; rx < GlobalDefines.MaxReceivers; rx++)
            {
                int rowTop = headerTop + HeaderHeight + 2 + rx * rowH;
                int boxTop = rowTop + (rowH - box) / 2;

                Label square = receiverSquares[rx];
                if (square != null && !square.IsDisposed)
                    square.Location = new Point(stripLeft + ColRx, rowTop + (rowH - square.Height) / 2);
                Label name = receiverNames[rx];
                if (name != null && !name.IsDisposed)
                    name.Location = new Point(stripLeft + ColRx + 14, rowTop);

                // The tick boxes hold the state; the buttons show and change it.
                CheckBox scan = checkboxes != null ? checkboxes[rx] : null;
                if (scan != null && !scan.IsDisposed) scan.SetBounds(-500, -500, 1, 1);
                CheckBox rotate = rotates != null ? rotates[rx] : null;
                if (rotate != null && !rotate.IsDisposed) rotate.SetBounds(-500, -500, 1, 1);
                CheckBox autoRecord = autoRecordChecks[rx];
                if (autoRecord != null && !autoRecord.IsDisposed) autoRecord.SetBounds(-500, -500, 1, 1);
                bool rowVisible = rx < form.ModernReceiverCount;
                int bh = Math.Max(10, rowH - 2);
                Button[] cols = { scanButtons[rx], rotateButtons[rx], recButtons[rx] };
                int[] xs = { ColScan, ColRotate, ColRecord };
                for (int c = 0; c < cols.Length; c++)
                {
                    if (cols[c] == null || cols[c].IsDisposed) continue;
                    cols[c].SetBounds(stripLeft + xs[c] + 4, rowTop + 1, ColWidth - 8, bh);
                    cols[c].Visible = rowVisible;
                }

                Button band = bandButtons[rx];
                if (band != null && !band.IsDisposed)
                    band.SetBounds(stripLeft + ColBand + 4, rowTop + 1, ColWidth - 8, Math.Max(10, rowH - 2));

                if (statuses != null && statuses[rx] != null && !statuses[rx].IsDisposed)
                    statuses[rx].SetBounds(stripLeft + ColStatus, rowTop, StatusWidth, rowH);
            }
        }
    }
}
