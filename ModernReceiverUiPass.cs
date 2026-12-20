using System;
using System.Drawing;
using System.Windows.Forms;
using opentuner.MediaSources;

namespace opentuner
{
    internal static class ModernReceiverUiPass
    {
        // Each receiver's UDP and SNAPSHOT buttons, for the U and S keys (so a key gives the same feedback as a click).
        internal static readonly Button[] UdpButtons = new Button[GlobalDefines.MaxReceivers];
        internal static readonly Button[] SnapshotButtons = new Button[GlobalDefines.MaxReceivers];
        private static bool attached;
        private static int presetTargetTuner;
        private static Label presetTargetLabel;
        private static readonly Label[] detailLabels = new Label[GlobalDefines.MaxReceivers];
        internal static readonly Button[] RecordButtons = new Button[GlobalDefines.MaxReceivers];
        private static Button[] recordButtons => RecordButtons;
        private static readonly Panel[] merBarFill = new Panel[GlobalDefines.MaxReceivers];
        private static readonly Panel[] marginBarFill = new Panel[GlobalDefines.MaxReceivers];
        private static readonly Panel[] merBarBack = new Panel[GlobalDefines.MaxReceivers];
        private static readonly Panel[] marginBarBack = new Panel[GlobalDefines.MaxReceivers];

        public static void Attach(ModernConceptForm form)
        {
            if (attached || form == null) return;
            attached = true;

            form.Shown += delegate
            {
                HookTunerControls(form);
                BuildModernPresets(form);
                HookPresetRefresh(form);
                HookTunerSelection(form);
            };
        }

        private static MainForm Backend(ModernConceptForm form)
        {
            return form.Backend;
        }

        private static Panel[] VideoHosts(ModernConceptForm form)
        {
            return form.VideoHosts;
        }

        private static NumericUpDown[] FreqInputs(ModernConceptForm form)
        {
            return form.FreqInputs;
        }

        private static NumericUpDown[] SrInputs(ModernConceptForm form)
        {
            return form.SrInputs;
        }

        private static Label[] LiveFreqLabels(ModernConceptForm form)
        {
            return form.LiveFreq;
        }

        private static Label[] ServiceLabels(ModernConceptForm form)
        {
            return form.ServiceLabels;
        }

        private static Label[] LockLabels(ModernConceptForm form)
        {
            return form.LockLabels;
        }

        private static TrackBar[] VolumeBars(ModernConceptForm form)
        {
            return form.VolumeBars;
        }

        private static Button[] MuteButtons(ModernConceptForm form)
        {
            return form.MuteButtons;
        }

        private static FlowLayoutPanel PresetList(ModernConceptForm form)
        {
            return form.PresetList;
        }

        private static void HookTunerControls(ModernConceptForm form)
        {
            MainForm backend = Backend(form);
            Panel[] hosts = VideoHosts(form);
            Label[] liveFreq = LiveFreqLabels(form);
            Label[] service = ServiceLabels(form);
            Label[] locked = LockLabels(form);
            TrackBar[] volume = VolumeBars(form);
            Button[] mute = MuteButtons(form);
            if (backend == null || hosts == null) return;

            for (int tuner = 0; tuner < GlobalDefines.MaxReceivers && tuner < hosts.Length; tuner++)
            {
                int captured = tuner;
                Control card = hosts[tuner] == null ? null : hosts[tuner].Parent;
                if (card == null) continue;

                Button record = FindButton(card, "RECORD");
                if (record != null)
                {
                    recordButtons[tuner] = record;
                    record.Click += delegate
                    {
                        bool on = backend.BackendToggleRecording(captured);
                        ApplyRecordState(record, on);
                    };
                }

                Button udp = FindButton(card, "UDP");
                if (udp != null)
                {
                    UdpButtons[tuner] = udp;
                    ToolTip udpTip = new ToolTip();
                    Action showUdp = delegate
                    {
                        bool on = backend.BackendIsUdpStreaming(captured);
                        udp.BackColor = on ? Color.FromArgb(17, 91, 59) : Color.FromArgb(18, 38, 60);
                        udp.FlatAppearance.BorderColor = on ? Color.FromArgb(38, 140, 86) : Color.FromArgb(37, 67, 94);
                        udpTip.SetToolTip(udp, on
                            ? "Streaming this receiver's TS to udp://" + backend.BackendUdpTarget(captured) + "  (click to stop)"
                            : "Stream output: send this receiver's transport stream by UDP to " + backend.BackendUdpTarget(captured) +
                              "  (change it in Settings, UDP Streaming Settings)");
                    };
                    udp.Click += delegate { backend.BackendToggleUdpStream(captured); showUdp(); };
                    udp.MouseEnter += delegate { showUdp(); };
                    showUdp();
                }

                Button snapshot = FindButton(card, "SNAPSHOT");
                if (snapshot != null)
                {
                    SnapshotButtons[tuner] = snapshot;
                    snapshot.Click += delegate
                    {
                        string file = backend.BackendTakeSnapshot(captured);
                        if (!string.IsNullOrWhiteSpace(file))
                        {
                            string old = snapshot.Text;
                            snapshot.Text = "✓ SAVED";
                            Timer t = new Timer { Interval = 1200 };
                            t.Tick += delegate { t.Stop(); t.Dispose(); if (!snapshot.IsDisposed) snapshot.Text = old; };
                            t.Start();
                        }
                    };
                }

                Button fullscreen = FindButton(card, "⛶");
                Label detail = FindHintLabel(card);
                if (detail != null)
                {
                    detailLabels[tuner] = detail;
                    detail.Text = "Waiting for receiver details";
                    detail.AutoSize = false;
                    detail.Location = new Point(4, 149);
                    detail.Size = new Size(292, 19);
                    detail.Font = new Font("Segoe UI Semibold", 9.25f);
                    detail.ForeColor = Color.FromArgb(215, 228, 240);
                }

                LayoutReceiverControls(card, tuner,
                    liveFreq != null && tuner < liveFreq.Length ? liveFreq[tuner] : null,
                    service != null && tuner < service.Length ? service[tuner] : null,
                    locked != null && tuner < locked.Length ? locked[tuner] : null,
                    volume != null && tuner < volume.Length ? volume[tuner] : null,
                    mute != null && tuner < mute.Length ? mute[tuner] : null,
                    record, snapshot, fullscreen);

                BuildSignalBars(card, tuner);
            }

            backend.BackendSourceData += delegate(int tuner, OTSourceData data, string description)
            {
                if (data == null || tuner < 0 || tuner >= GlobalDefines.MaxReceivers || form.IsDisposed) return;
                form.BeginInvoke((MethodInvoker)delegate
                {
                    if (detailLabels[tuner] != null)
                    {
                        string mode = string.IsNullOrWhiteSpace(data.demode_state) ? (data.demod_locked ? "LOCKED" : "SEARCHING") : data.demode_state;
                        string mod = string.IsNullOrWhiteSpace(data.modcode) ? "MODCOD —" : data.modcode;
                        string sr = data.symbol_rate > 0 ? data.symbol_rate + " kS" : "SR —";
                        detailLabels[tuner].Text = mode + "   •   " + sr + "   •   " + mod + (data.streaming ? "   •   TS" : "") + (data.recording || backend.BackendIsRecording(tuner) ? "   •   REC" : "");
                    }
                    if (recordButtons[tuner] != null)
                        ApplyRecordState(recordButtons[tuner], backend.BackendIsRecording(tuner));

                    var ss = data.stream_stats;
                    if (ss != null)
                    {
                        // A stream: Input on a log scale (100 kbps .. 20 Mbps) and Buffer (5 s full;
                        // green when healthy, amber when low, red when empty).
                        double mbps = ss.InputBytesPerSec * 8 / 1e6;
                        UpdateBar(merBarBack[tuner], merBarFill[tuner], mbps <= 0.1 ? 0 : Math.Log10(mbps / 0.1), Math.Log10(200));
                        UpdateBar(marginBarBack[tuner], marginBarFill[tuner], ss.BufferSeconds, 5.0);
                        if (marginBarFill[tuner] != null)
                            marginBarFill[tuner].BackColor = ss.BufferSeconds >= 1.0 ? Color.FromArgb(34, 197, 94)
                                : ss.BufferSeconds > 0.2 ? Color.FromArgb(245, 180, 60) : Color.FromArgb(220, 70, 60);
                        return;
                    }
                    if (marginBarFill[tuner] != null) marginBarFill[tuner].BackColor = Color.FromArgb(34, 197, 94);
                    // MER and decode margin are valid only with demod lock.
                    UpdateBar(merBarBack[tuner], merBarFill[tuner], data.demod_locked && !double.IsNaN(data.mer) ? data.mer : 0, 12.0);
                    UpdateBar(marginBarBack[tuner], marginBarFill[tuner], data.demod_locked ? data.db_margin : 0, 10.0);
                });
            };
        }

        private static void LayoutReceiverControls(Control card, int tuner, Label liveFreq, Label service, Label locked,
            TrackBar volume, Button mute, Button record, Button snapshot, Button fullscreen)
        {
            Panel controls = FindBottomPanel(card);
            if (controls == null) return;

            if (liveFreq != null)
            {
                liveFreq.Location = new Point(4, 3);
                liveFreq.Size = new Size(225, 42);
                liveFreq.Font = new Font("Segoe UI Semibold", 21f);
            }

            if (locked != null)
            {
                locked.Location = new Point(4, 49);
                locked.Size = new Size(100, 28);
            }

            if (service != null)
            {
                service.Location = new Point(114, 49);
                service.Size = new Size(180, 28);
                service.Font = new Font("Segoe UI Semibold", 11.5f);
                service.ForeColor = Color.White;
                service.TextAlign = ContentAlignment.MiddleLeft;
            }

            Label volIcon = FindLabelExact(controls, "🔊");
            if (volIcon != null)
            {
                volIcon.Location = new Point(4, 84);
                volIcon.Size = new Size(24, 28);
            }

            if (volume != null)
            {
                volume.Location = new Point(28, 83);
                volume.Width = 125;
            }

            if (mute != null)
            {
                mute.Location = new Point(158, 82);
                mute.Size = new Size(72, 30);
            }

            if (record != null)
            {
                record.Location = new Point(4, 116);
                record.Size = new Size(86, 30);
            }

            if (snapshot != null)
            {
                snapshot.Location = new Point(96, 116);
                snapshot.Size = new Size(98, 30);
            }

            if (fullscreen != null)
            {
                fullscreen.Location = new Point(200, 116);
                fullscreen.Size = new Size(42, 30);
            }
        }

        private static void BuildSignalBars(Control card, int tuner)
        {
            Label mer = FindLabel(card, "MER");
            Label margin = FindLabel(card, "Margin");
            if (mer == null || margin == null || mer.Parent == null || margin.Parent == null) return;

            mer.Location = new Point(235, 4);
            mer.Size = new Size(130, 24);
            mer.Font = new Font("Segoe UI Semibold", 11.5f);
            mer.ForeColor = Color.FromArgb(242, 247, 252);

            margin.Location = new Point(375, 4);
            margin.Size = new Size(145, 24);
            margin.Font = new Font("Segoe UI Semibold", 11.5f);
            margin.ForeColor = Color.FromArgb(242, 247, 252);

            merBarBack[tuner] = new Panel
            {
                Location = new Point(235, 30),
                Size = new Size(124, 11),
                BackColor = Color.FromArgb(25, 47, 68)
            };
            merBarFill[tuner] = new Panel
            {
                Dock = DockStyle.Left,
                Width = 0,
                BackColor = Color.FromArgb(38, 148, 255)
            };
            merBarBack[tuner].Controls.Add(merBarFill[tuner]);
            mer.Parent.Controls.Add(merBarBack[tuner]);
            merBarBack[tuner].BringToFront();

            marginBarBack[tuner] = new Panel
            {
                Location = new Point(375, 30),
                Size = new Size(134, 11),
                BackColor = Color.FromArgb(25, 47, 68)
            };
            marginBarFill[tuner] = new Panel
            {
                Dock = DockStyle.Left,
                Width = 0,
                BackColor = Color.FromArgb(34, 197, 94)
            };
            marginBarBack[tuner].Controls.Add(marginBarFill[tuner]);
            margin.Parent.Controls.Add(marginBarBack[tuner]);
            marginBarBack[tuner].BringToFront();
        }

        private static void UpdateBar(Panel back, Panel fill, double value, double max)
        {
            if (back == null || fill == null || max <= 0) return;
            double clamped = Math.Max(0.0, Math.Min(max, value));
            fill.Width = (int)Math.Round(back.ClientSize.Width * (clamped / max));
        }

        private static void ApplyRecordState(Button button, bool on)
        {
            if (button == null) return;
            button.Text = on ? "■ STOP" : "● RECORD";
            button.BackColor = on ? Color.FromArgb(153, 39, 52) : Color.FromArgb(18, 38, 60);
            button.FlatAppearance.BorderColor = on ? Color.FromArgb(236, 84, 99) : Color.FromArgb(37, 67, 94);
        }

        private static void HookTunerSelection(ModernConceptForm form)
        {
            Panel[] hosts = VideoHosts(form);
            if (hosts == null) return;
            for (int tuner = 0; tuner < GlobalDefines.MaxReceivers && tuner < hosts.Length; tuner++)
            {
                int captured = tuner;
                Control card = hosts[tuner] == null ? null : hosts[tuner].Parent;
                if (card == null) continue;
                card.MouseDown += delegate { SetPresetTarget(captured); };
                hosts[tuner].MouseDown += delegate { SetPresetTarget(captured); };
            }
        }

        private static void SetPresetTarget(int tuner)
        {
            presetTargetTuner = Math.Max(0, Math.Min(3, tuner));
            if (presetTargetLabel != null)
                presetTargetLabel.Text = "Preset target: Tuner " + (presetTargetTuner + 1) + "  (click to switch)";
        }

        private static void BuildModernPresets(ModernConceptForm form)
        {
            FlowLayoutPanel list = PresetList(form);
            MainForm backend = Backend(form);
            NumericUpDown[] freq = FreqInputs(form);
            NumericUpDown[] sr = SrInputs(form);
            if (list == null || backend == null || freq == null || sr == null) return;

            list.SuspendLayout();
            list.Controls.Clear();

            presetTargetLabel = new Label
            {
                Text = "Preset target: Tuner " + (presetTargetTuner + 1) + "  (click to switch)",
                Width = 238,
                Height = 28,
                ForeColor = Color.FromArgb(142, 165, 190),
                Cursor = Cursors.Hand,
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(3, 2, 3, 8)
            };
            presetTargetLabel.Click += delegate { SetPresetTarget(presetTargetTuner == 0 ? 1 : 0); };
            list.Controls.Add(presetTargetLabel);

            foreach (StoredFrequency preset in backend.BackendPresets())
            {
                StoredFrequency p = preset;
                Button b = new Button
                {
                    Text = "★  " + p.Name + "\r\n    " + (p.Frequency / 1000M).ToString("0.000") + " MHz   •   " + p.SymbolRate + " kS",
                    Width = 238,
                    Height = 50,
                    TextAlign = ContentAlignment.MiddleLeft,
                    FlatStyle = FlatStyle.Flat,
                    BackColor = Color.FromArgb(18, 38, 60),
                    ForeColor = Color.FromArgb(242, 247, 252),
                    Cursor = Cursors.Hand,
                    Margin = new Padding(3, 0, 3, 6)
                };
                b.FlatAppearance.BorderColor = Color.FromArgb(37, 67, 94);
                b.Click += delegate
                {
                    int tuner = presetTargetTuner;
                    decimal mhz = p.Frequency / 1000M;
                    freq[tuner].Value = Math.Min(freq[tuner].Maximum, Math.Max(freq[tuner].Minimum, mhz));
                    sr[tuner].Value = Math.Min(sr[tuner].Maximum, Math.Max(sr[tuner].Minimum, p.SymbolRate));
                    backend.BackendTune(tuner, Convert.ToUInt32(Math.Round(mhz * 1000M, 0)), Convert.ToUInt32(p.SymbolRate));
                };
                list.Controls.Add(b);
            }

            if (list.Controls.Count == 1)
                list.Controls.Add(new Label { Text = "No presets saved yet", AutoSize = true, ForeColor = Color.FromArgb(142,165,190) });

            list.ResumeLayout();
        }

        private static void HookPresetRefresh(ModernConceptForm form)
        {
            foreach (Button b in FindButtons(form))
            {
                if ((b.Text ?? "").IndexOf("MANAGE PRESETS", StringComparison.OrdinalIgnoreCase) >= 0)
                    b.Click += delegate { BuildModernPresets(form); };
            }
        }

        private static Panel FindBottomPanel(Control card)
        {
            foreach (Control c in card.Controls)
            {
                Panel p = c as Panel;
                if (p != null && p.Dock == DockStyle.Bottom) return p;
            }
            return null;
        }

        private static Button FindButton(Control root, string contains)
        {
            foreach (Control c in root.Controls)
            {
                Button b = c as Button;
                if (b != null && (b.Text ?? "").IndexOf(contains, StringComparison.OrdinalIgnoreCase) >= 0)
                    return b;
                if (c.HasChildren)
                {
                    Button nested = FindButton(c, contains);
                    if (nested != null) return nested;
                }
            }
            return null;
        }

        private static Label FindLabel(Control root, string startsWith)
        {
            foreach (Control c in root.Controls)
            {
                Label l = c as Label;
                if (l != null && (l.Text ?? "").StartsWith(startsWith, StringComparison.OrdinalIgnoreCase))
                    return l;
                if (c.HasChildren)
                {
                    Label nested = FindLabel(c, startsWith);
                    if (nested != null) return nested;
                }
            }
            return null;
        }

        private static Label FindLabelExact(Control root, string text)
        {
            foreach (Control c in root.Controls)
            {
                Label l = c as Label;
                if (l != null && string.Equals((l.Text ?? string.Empty).Trim(), text, StringComparison.Ordinal))
                    return l;
                if (c.HasChildren)
                {
                    Label nested = FindLabelExact(c, text);
                    if (nested != null) return nested;
                }
            }
            return null;
        }

        private static Label FindHintLabel(Control root)
        {
            foreach (Control c in root.Controls)
            {
                Label l = c as Label;
                if (l != null && (l.Text ?? "").IndexOf("Frequency and SR", StringComparison.OrdinalIgnoreCase) >= 0)
                    return l;
                if (c.HasChildren)
                {
                    Label nested = FindHintLabel(c);
                    if (nested != null) return nested;
                }
            }
            return null;
        }

        private static System.Collections.Generic.IEnumerable<Button> FindButtons(Control root)
        {
            foreach (Control c in root.Controls)
            {
                Button b = c as Button;
                if (b != null) yield return b;
                if (c.HasChildren)
                    foreach (Button child in FindButtons(c)) yield return child;
            }
        }
    }
}
