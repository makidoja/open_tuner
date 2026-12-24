using System.Linq;
using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using opentuner.MediaSources;

namespace opentuner
{
    internal static class ModernHardwareUiPass
    {
        private static bool attached;
        private static Label hardwareLabel;
        private static ComboBox lnbA;
        private static ComboBox lnbB;
        private static ComboBox lnb2A;
        private static ComboBox lnb2B;
        private static readonly Label[] detailLabels = new Label[GlobalDefines.MaxReceivers];
        private static readonly ComboBox[] rfInputs = new ComboBox[GlobalDefines.MaxReceivers];
        private static readonly TextBox[] freqText = new TextBox[GlobalDefines.MaxReceivers];
        private static readonly TextBox[] loText = new TextBox[GlobalDefines.MaxReceivers];
        private static readonly CheckBox[] loEnabled = new CheckBox[GlobalDefines.MaxReceivers];
        private static readonly Panel[] tunerControlBoxes = new Panel[GlobalDefines.MaxReceivers];
        private static readonly decimal[] preferredLo = System.Linq.Enumerable.Repeat(9750M, GlobalDefines.MaxReceivers).ToArray();

        private static readonly Color Surface = Color.FromArgb(13, 28, 45);
        private static readonly Color Surface2 = Color.FromArgb(18, 38, 60);
        private static readonly Color Border = Color.FromArgb(37, 67, 94);
        private static readonly Color Text = Color.FromArgb(242, 247, 252);
        private static readonly Color Muted = Color.FromArgb(142, 165, 190);
        private static readonly Color Accent = Color.FromArgb(28, 139, 253);

        public static void Attach(ModernConceptForm form)
        {
            if (attached || form == null) return;
            attached = true;

            form.Shown += delegate
            {
                MainForm backend = GetBackend(form);
                if (backend == null) return;

                AddHardwareControls(form, backend);
                AddPerReceiverControls(form, backend);
                HookReceiverDetails(form, backend);
            };
        }

        private static MainForm GetBackend(ModernConceptForm form)
        {
            return form.Backend;
        }

        private static Panel[] GetVideoHosts(ModernConceptForm form)
        {
            return form.VideoHosts;
        }

        private static NumericUpDown[] GetFreqInputs(ModernConceptForm form)
        {
            return form.FreqInputs;
        }

        private static NumericUpDown[] GetSrInputs(ModernConceptForm form)
        {
            return form.SrInputs;
        }

        private static void AddHardwareControls(ModernConceptForm form, MainForm backend)
        {
            FlowLayoutPanel bar = FindControl<FlowLayoutPanel>(form, "ModernTopToolbar");
            if (bar == null || bar.Controls["ModernLnbA"] != null) return;

            hardwareLabel = new Label
            {
                Name = "ModernHardwareLabel",
                Text = "HW: —",
                AutoSize = true,
                ForeColor = Muted,
                BackColor = Color.Transparent,
                Font = new Font("Segoe UI Semibold", 8.5f),
                Margin = new Padding(12, 8, 4, 0)
            };
            bar.Controls.Add(hardwareLabel);

            lnbA = BuildLnbCombo("ModernLnbA", "LNB A", 0, backend);
            lnbB = BuildLnbCombo("ModernLnbB", "LNB B", 1, backend);
            lnb2A = BuildLnbCombo("ModernLnb2A", "2 LNB A", 2, backend);
            lnb2B = BuildLnbCombo("ModernLnb2B", "2 LNB B", 3, backend);
            bar.Controls.Add(lnbA);
            bar.Controls.Add(lnbB);
            bar.Controls.Add(lnb2A);
            bar.Controls.Add(lnb2B);
            lnb2A.Visible = false;
            lnb2B.Visible = false;

            Color hardwareNormalColour = hardwareLabel.ForeColor;
            ToolTip hardwareTips = new ToolTip();
            Timer refresh = new Timer { Interval = 500 };
            refresh.Tick += delegate
            {
                if (form.IsDisposed) { refresh.Stop(); refresh.Dispose(); return; }

                string hardware = backend.BackendHardwareName;
                string hwText = string.IsNullOrWhiteSpace(hardware) ? "HW: —" : "HW: " + hardware;
                if (hardwareLabel.Text != hwText) hardwareLabel.Text = hwText;
                // SDR on this PC: an overloaded input is shown in amber, with what to do.
                bool overload = hwText.Contains("OVERLOAD");
                Color hwColour = overload ? Color.FromArgb(255, 190, 60) : hardwareNormalColour;
                if (hardwareLabel.ForeColor != hwColour)
                {
                    hardwareLabel.ForeColor = hwColour;
                    hardwareTips.SetToolTip(hardwareLabel, overload ?
                        "The SDR's input reaches full scale even at its lowest gain: the picture breaks up.\r\n" +
                        "Add an attenuator (about 10 dB) between the LNB and the SDR, or lower the gain in Source Settings." : "");
                }

                bool enabled = backend.BackendSupportsLnbPower;
                bool dual = enabled && backend.BackendDualPicoTunerEnabled;
                lnbA.Enabled = enabled;
                lnbB.Enabled = enabled;
                lnb2A.Enabled = dual;
                lnb2B.Enabled = dual;

                // The native combos are replaced by dark themed buttons.
                // Show/hide their proxy buttons too when changing source.
                // LNB supply only for hardware tuners that have one (not streams, not the SDR).
                SetLnbControlVisibility(bar, lnbA, enabled);
                SetLnbControlVisibility(bar, lnbB, enabled);
                SetLnbControlVisibility(bar, lnb2A, dual);
                SetLnbControlVisibility(bar, lnb2B, dual);
                SetLnbLabels(dual);
                if (enabled)
                {
                    SetComboVoltage(lnbA, backend.BackendGetLnbVoltage(0));
                    SetComboVoltage(lnbB, backend.BackendGetLnbVoltage(1));
                    if (dual)
                    {
                        SetComboVoltage(lnb2A, backend.BackendGetLnbVoltage(2));
                        SetComboVoltage(lnb2B, backend.BackendGetLnbVoltage(3));
                    }
                }

                (form as ModernConceptForm)?.RefreshStreamTuneBoxes();

                NumericUpDown[] hiddenFreq = GetFreqInputs(form);

                for (int tuner = 0; tuner < GlobalDefines.MaxReceivers; tuner++)
                {
                    if (rfInputs[tuner] != null && !rfInputs[tuner].DroppedDown)
                    {
                        string rf = backend.BackendGetRfInput(tuner);
                        int index = string.Equals(rf, "B", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                        if (rfInputs[tuner].SelectedIndex != index)
                            rfInputs[tuner].SelectedIndex = index;
                    }

                    if (hiddenFreq != null && tuner < hiddenFreq.Length && hiddenFreq[tuner] != null &&
                        freqText[tuner] != null && !freqText[tuner].Focused)
                    {
                        string wanted = hiddenFreq[tuner].Value.ToString("0.000", CultureInfo.InvariantCulture);
                        if (!string.Equals(freqText[tuner].Text, wanted, StringComparison.Ordinal))
                            freqText[tuner].Text = wanted;
                    }

                    long backendOffset = backend.BackendGetOffset(tuner);
                    decimal backendLo = backendOffset / 1000M;
                    if (backendOffset > 0)
                    {
                        preferredLo[tuner] = backendLo;
                        if (loText[tuner] != null && !loText[tuner].Focused)
                        {
                            string wantedLo = preferredLo[tuner].ToString("0.###", CultureInfo.InvariantCulture);
                            if (!string.Equals(loText[tuner].Text, wantedLo, StringComparison.Ordinal))
                                loText[tuner].Text = wantedLo;
                        }
                    }
                    else if (loText[tuner] != null && !loText[tuner].Focused && loText[tuner].Text != "0")
                    {
                        // No LO offset in use: the LO box shows 0 (there is no separate tick box).
                        loText[tuner].Text = "0";
                    }
                }
            };
            refresh.Start();
        }

        /// <summary>Narrow windows: "1A: 18V" in place of "1 LNB A: 18V H" (ModernCompactUiPass).</summary>
        internal static bool CompactLnb;
        private static bool lastDual;

        internal static void RelabelLnb() { SetLnbLabels(lastDual); }

        private static void SetLnbLabels(bool dual)
        {
            lastDual = dual;
            // Preserve familiar labels for single-PicoTuner users.
            string[] prefixes = CompactLnb
                ? (dual ? new string[] { "1A", "1B", "2A", "2B" } : new string[] { "A", "B", "2A", "2B" })
                : dual ?
                new string[] { "1 LNB A", "1 LNB B", "2 LNB A", "2 LNB B" } :
                new string[] { "LNB A", "LNB B", "2 LNB A", "2 LNB B" };
            ComboBox[] combos = { lnbA, lnbB, lnb2A, lnb2B };
            for (int i = 0; i < combos.Length; i++)
            {
                ComboBox combo = combos[i];
                if (combo == null || combo.Items.Count != 3) continue;
                string[] values = CompactLnb ? new[] { ": OFF", ": 13V", ": 18V" } : new[] { ": OFF", ": 13V V", ": 18V H" };
                bool rename = false;
                for (int j = 0; j < 3; j++)
                    if (!string.Equals(combo.GetItemText(combo.Items[j]),
                        prefixes[i] + values[j], StringComparison.Ordinal)) rename = true;
                if (!rename) continue;
                int selected = combo.SelectedIndex;
                combo.Items.Clear();
                foreach (string value in values) combo.Items.Add(prefixes[i] + value);
                combo.SelectedIndex = selected < 0 ? 0 : selected;
            }
        }

        private static void SetLnbControlVisibility(FlowLayoutPanel bar, ComboBox combo, bool visible)
        {
            if (combo == null || bar == null) return;
            Control proxy = bar.Controls[combo.Name + "Button"];
            if (proxy != null)
            {
                proxy.Visible = visible;
                combo.Visible = false;
            }
            else combo.Visible = visible;
        }

        private static ComboBox BuildLnbCombo(string name, string prefix, int output, MainForm backend)
        {
            ComboBox combo = new ComboBox
            {
                Name = name,
                DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat,
                BackColor = Surface2,
                ForeColor = Text,
                Font = new Font("Segoe UI Semibold", 8.5f),
                Width = 112,
                Height = 28,
                Margin = new Padding(3, 4, 3, 0)
            };

            combo.Items.Add(prefix + ": OFF");
            combo.Items.Add(prefix + ": 13V V");
            combo.Items.Add(prefix + ": 18V H");
            combo.SelectedIndex = 0;
            combo.Enabled = false;

            combo.SelectionChangeCommitted += delegate
            {
                int volts = combo.SelectedIndex == 1 ? 13 : combo.SelectedIndex == 2 ? 18 : 0;
                backend.BackendSetLnbVoltage(output, volts);
            };

            return combo;
        }

        private static void SetComboVoltage(ComboBox combo, int volts)
        {
            if (combo == null || combo.DroppedDown) return;
            int index = volts == 13 ? 1 : volts == 18 ? 2 : 0;
            if (combo.SelectedIndex != index) combo.SelectedIndex = index;
        }

        private static void AddPerReceiverControls(ModernConceptForm form, MainForm backend)
        {
            Panel[] hosts = GetVideoHosts(form);
            NumericUpDown[] freq = GetFreqInputs(form);
            NumericUpDown[] sr = GetSrInputs(form);
            if (hosts == null) return;

            if (freq != null)
            {
                for (int i = 0; i < GlobalDefines.MaxReceivers && i < freq.Length; i++)
                {
                    if (freq[i] == null) continue;
                    freq[i].Minimum = 400;
                    freq[i].Maximum = 15000;
                    freq[i].DecimalPlaces = 3;
                    freq[i].Increment = 0.001M;
                }
            }

            for (int tuner = 0; tuner < GlobalDefines.MaxReceivers && tuner < hosts.Length; tuner++)
            {
                int captured = tuner;
                Control card = hosts[tuner] == null ? null : hosts[tuner].Parent;
                if (card == null) continue;

                Panel controls = FindBottomControlsPanel(card);
                if (controls == null || FindControl<Panel>(controls, "ModernTunerControlBox" + tuner) != null) continue;

                foreach (Control c in controls.Controls)
                {
                    Label oldHint = c as Label;
                    if (oldHint != null && (oldHint.Text ?? "").IndexOf("Frequency and SR", StringComparison.OrdinalIgnoreCase) >= 0)
                        oldHint.Visible = false;
                }

                Panel tunerBox = new Panel
                {
                    Name = "ModernTunerControlBox" + tuner,
                    Size = new Size(360, 118),
                    BackColor = Color.FromArgb(10, 24, 39),
                    Anchor = AnchorStyles.Right | AnchorStyles.Bottom
                };
                // Rounded frame drawn by ModernRoundedStyle (name ModernTunerControlBox*).
                controls.Controls.Add(tunerBox);
                tunerControlBoxes[tuner] = tunerBox;

                Label title = MakeLabel("TUNER CONTROL", 8, 3, 120, 18, 8f, Muted);
                tunerBox.Controls.Add(title);

                Label freqLabel = MakeLabel("FREQ", 8, 25, 38, 28, 8f, Muted);
                tunerBox.Controls.Add(freqLabel);

                if (freq != null && captured < freq.Length && freq[captured] != null)
                {
                    NumericUpDown hidden = freq[captured];
                    Panel field = CreateEntryField("ModernFrequencyBorder" + captured, 48, 24, 120, 30, out TextBox entry);
                    freqText[captured] = entry;
                    entry.Name = "ModernFrequencyText" + captured;
                    entry.Text = hidden.Value.ToString("0.000", CultureInfo.InvariantCulture);
                    entry.Font = new Font("Segoe UI", 9f);
                    tunerBox.Controls.Add(field);
                    hidden.Visible = false;

                    entry.Leave += delegate { CommitFrequency(captured, hidden); };
                    entry.KeyDown += delegate(object sender, KeyEventArgs e)
                    {
                        if (e.KeyCode == Keys.Enter)
                        {
                            CommitFrequency(captured, hidden);
                            Button tuneButton = FindTuneButton(tunerBox);
                            if (tuneButton != null) tuneButton.PerformClick();
                            e.SuppressKeyPress = true;
                        }
                    };
                }

                Label srLabel = MakeLabel("SR", 178, 25, 24, 28, 8f, Muted);
                tunerBox.Controls.Add(srLabel);
                ComboBox srCombo = FindControl<ComboBox>(controls, "ModernSrCombo" + tuner);
                if (srCombo != null)
                {
                    srCombo.Parent = tunerBox;
                    srCombo.Location = new Point(202, 24);
                    srCombo.Size = new Size(90, 30);
                    srCombo.BringToFront();
                }

                Label tunerLabel = MakeLabel("TUNER", 8, 59, 48, 28, 8f, Muted);
                tunerBox.Controls.Add(tunerLabel);
                rfInputs[tuner] = new ComboBox
                {
                    Name = "ModernRfInput" + tuner,
                    DropDownStyle = ComboBoxStyle.DropDownList,
                    FlatStyle = FlatStyle.Flat,
                    BackColor = Surface2,
                    ForeColor = Text,
                    Font = new Font("Segoe UI Semibold", 8.5f),
                    Location = new Point(58, 58),
                    Size = new Size(110, 30)
                };
                rfInputs[tuner].Items.Add("RF A");
                rfInputs[tuner].Items.Add("RF B");
                rfInputs[tuner].SelectedIndex = string.Equals(backend.BackendGetRfInput(tuner), "B", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                rfInputs[tuner].SelectionChangeCommitted += delegate
                {
                    int physicalPort = rfInputs[captured].SelectedIndex == 1 ? 1 : 0;
                    Serilog.Log.Information("OpenTuner receiver {Receiver}: select physical RF input {Input}",
                        captured + 1, physicalPort == 0 ? "A" : "B");
                    backend.BackendSetRfInput(captured, physicalPort);
                };
                tunerBox.Controls.Add(rfInputs[tuner]);

                long initialOffset = backend.BackendGetOffset(tuner);
                if (initialOffset > 0)
                    preferredLo[tuner] = initialOffset / 1000M;

                Label loLabel = MakeLabel("LO FREQ", 178, 59, 54, 28, 8f, Muted);
                tunerBox.Controls.Add(loLabel);
                Panel loField = CreateEntryField("ModernLoBorder" + tuner, 235, 58, 82, 30, out TextBox loEntry);
                loText[tuner] = loEntry;
                loEntry.Name = "ModernLoText" + tuner;
                // LO 0 = no offset (frequencies are entered as IF). Replaces the old "LO" tick box.
                loEntry.Text = initialOffset > 0 ? preferredLo[tuner].ToString("0.###", CultureInfo.InvariantCulture) : "0";
                loEntry.Font = new Font("Segoe UI", 9f);
                tunerBox.Controls.Add(loField);

                loEnabled[tuner] = new CheckBox
                {
                    Name = "ModernLoEnabled" + tuner,
                    Text = "LO",
                    Checked = initialOffset > 0,
                    Visible = false,   // kept for compatibility; LO 0 now means no offset
                    Location = new Point(322, 61),
                    Size = new Size(36, 24),
                    ForeColor = Text,
                    BackColor = Color.Transparent,
                    Font = new Font("Segoe UI Semibold", 8f),
                    AutoSize = false
                };
                tunerBox.Controls.Add(loEnabled[tuner]);

                Button tune = FindTuneButton(controls);
                if (tune != null)
                {
                    tune.Parent = tunerBox;
                    tune.Location = new Point(260, 88);
                    tune.Size = new Size(92, 26);
                    tune.Text = "TUNE";
                    tune.FlatStyle = FlatStyle.Flat;
                    tune.BackColor = Accent;
                    tune.ForeColor = Color.White;
                    tune.FlatAppearance.BorderColor = Accent;
                    tune.Font = new Font("Segoe UI Semibold", 8.5f);
                    tune.BringToFront();
                }

                // SCAN: step through this receiver's scan list (right-click: edit it).
                Button scan = new Button
                {
                    Name = "ModernScanButton" + tuner,
                    Text = "SCAN",
                    FlatStyle = FlatStyle.Flat,
                    BackColor = Surface2,
                    ForeColor = Text,
                    Font = new Font("Segoe UI Semibold", 8.5f),
                    Location = new Point(164, 88),
                    Size = new Size(92, 26),
                    TabStop = false
                };
                scan.FlatAppearance.BorderColor = Border;
                scan.MouseUp += delegate(object sender, MouseEventArgs e)
                {
                    if (e.Button == MouseButtons.Right) form.EditScanList(captured);
                    else if (e.Button == MouseButtons.Left) form.ToggleChannelScan(captured);
                };
                new ToolTip().SetToolTip(scan, "Scan this receiver's channel list (TUNE stops it). Right-click to edit the list.");
                tunerBox.Controls.Add(scan);
                scan.BringToFront();

                loEnabled[tuner].CheckedChanged += delegate
                {
                    if (loEnabled[captured].Checked)
                        CommitLoText(captured, backend, true);
                    else
                        backend.BackendSetOffset(captured, 0);
                };

                ToolTip loTip = new ToolTip();
                loTip.SetToolTip(loEntry, "LNB local oscillator in MHz (9750 for QO-100). Enter 0 for no offset.");
                loText[tuner].Leave += delegate { CommitLoText(captured, backend, true); };
                loText[tuner].KeyDown += delegate(object sender, KeyEventArgs e)
                {
                    if (e.KeyCode == Keys.Enter)
                    {
                        CommitLoText(captured, backend, true);
                        e.SuppressKeyPress = true;
                    }
                };

                // This pass constructs the controls only. The bottom/sidebar
                // layout pass is the sole owner of their bounds and positioning,
                // preventing two Resize handlers fighting over the same box.
                tunerBox.BringToFront();
            }
        }

        private static Panel FindBottomControlsPanel(Control card)
        {
            foreach (Control c in card.Controls)
            {
                Panel p = c as Panel;
                if (p != null && p.Dock == DockStyle.Bottom)
                    return p;
            }
            return null;
        }

        private static void LayoutTunerBox(Panel controls, Panel box)
        {
            if (controls == null || box == null) return;
            // Sideways 4-RX sidebar: maintain the tuner block inside the
            // narrow parent, never at the old 300px minimum X position.
            int x = controls.Dock == DockStyle.Left ? 4 :
                Math.Max(300, controls.ClientSize.Width - box.Width - 4);
            int y = Math.Max(4, controls.ClientSize.Height - box.Height - 4);
            box.Location = new Point(x, y);
        }

        private static Label MakeLabel(string text, int x, int y, int width, int height, float fontSize, Color colour)
        {
            return new Label
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(width, height),
                ForeColor = colour,
                BackColor = Color.Transparent,
                Font = new Font("Segoe UI Semibold", fontSize),
                TextAlign = ContentAlignment.MiddleLeft
            };
        }

        private static Panel CreateEntryField(string name, int x, int y, int width, int height, out TextBox textBox)
        {
            Panel border = new Panel
            {
                Name = name,
                Location = new Point(x, y),
                Size = new Size(width, height),
                BackColor = Border
            };
            textBox = new TextBox
            {
                Location = new Point(1, 1),
                Size = new Size(width - 2, height - 2),
                BackColor = Surface2,
                ForeColor = Text,
                BorderStyle = BorderStyle.None,
                TextAlign = HorizontalAlignment.Left,
                Padding = new Padding(4, 0, 2, 0)
            };
            border.Controls.Add(textBox);
            textBox.BringToFront();
            return border;
        }

        private static Button FindTuneButton(Control root)
        {
            if (root == null) return null;
            foreach (Control c in root.Controls)
            {
                Button b = c as Button;
                if (b != null && string.Equals((b.Text ?? string.Empty).Trim(), "TUNE", StringComparison.OrdinalIgnoreCase))
                    return b;
                if (c.HasChildren)
                {
                    Button nested = FindTuneButton(c);
                    if (nested != null) return nested;
                }
            }
            return null;
        }

        private static void CommitFrequency(int tuner, NumericUpDown hidden)
        {
            if (hidden == null || freqText[tuner] == null) return;
            decimal value;
            if (!TryParseMHz(freqText[tuner].Text, out value) || value < hidden.Minimum || value > hidden.Maximum)
            {
                freqText[tuner].Text = hidden.Value.ToString("0.000", CultureInfo.InvariantCulture);
                return;
            }

            hidden.Value = value;
            freqText[tuner].Text = value.ToString("0.000", CultureInfo.InvariantCulture);
        }

        private static void CommitLoText(int tuner, MainForm backend, bool apply)
        {
            if (loText[tuner] == null) return;
            decimal value;
            if (!TryParseMHz(loText[tuner].Text, out value) || value < 0 || value > 15000)
            {
                loText[tuner].Text = preferredLo[tuner].ToString("0.###", CultureInfo.InvariantCulture);
                return;
            }

            preferredLo[tuner] = value;
            loText[tuner].Text = value.ToString("0.###", CultureInfo.InvariantCulture);
            if (apply)
                backend.BackendSetOffset(tuner, (long)Math.Round(value * 1000M));
        }

        private static bool TryParseMHz(string text, out decimal value)
        {
            string s = (text ?? string.Empty).Trim().Replace(',', '.');
            return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
        }

        private static void HookReceiverDetails(ModernConceptForm form, MainForm backend)
        {
            Panel[] hosts = GetVideoHosts(form);
            if (hosts == null) return;

            for (int tuner = 0; tuner < GlobalDefines.MaxReceivers && tuner < hosts.Length; tuner++)
            {
                Control card = hosts[tuner] == null ? null : hosts[tuner].Parent;
                if (card != null) detailLabels[tuner] = FindDetailLabel(card);
            }

            backend.BackendSourceData += delegate(int tuner, OTSourceData data, string description)
            {
                if (data == null || tuner < 0 || tuner >= GlobalDefines.MaxReceivers || form.IsDisposed) return;

                form.BeginInvoke((MethodInvoker)delegate
                {
                    Label label = detailLabels[tuner];
                    if (label == null) return;

                    string mode = string.IsNullOrWhiteSpace(data.demode_state)
                        ? (data.demod_locked ? "LOCKED" : "SEARCHING")
                        : data.demode_state;
                    string mod = string.IsNullOrWhiteSpace(data.modcode) ? "MODCOD —" : data.modcode;
                    string symbolRate = data.symbol_rate > 0 ? data.symbol_rate + " kS" : "SR —";
                    string rf = backend.BackendGetRfInput(tuner);
                    long offset = backend.BackendGetOffset(tuner);
                    string lo = offset > 0 ? (offset / 1000.0).ToString("0.###") + " MHz LO" : "DIRECT";

                    label.Text = mode + "   •   " + symbolRate + "   •   " + mod +
                                 "   •   Tuner " + rf + "   •   " + lo +
                                 (data.streaming ? "   •   TS" : "") +
                                 (data.recording || backend.BackendIsRecording(tuner) ? "   •   REC" : "");
                });
            };
        }

        private static Label FindDetailLabel(Control root)
        {
            foreach (Control c in root.Controls)
            {
                Label l = c as Label;
                if (l != null && ((l.Text ?? "").IndexOf("receiver details", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                  (l.Text ?? "").IndexOf("MODCOD", StringComparison.OrdinalIgnoreCase) >= 0))
                    return l;

                if (c.HasChildren)
                {
                    Label nested = FindDetailLabel(c);
                    if (nested != null) return nested;
                }
            }
            return null;
        }

        private static T FindControl<T>(Control root, string name) where T : Control
        {
            if (root == null) return null;
            if (root.Name == name) return root as T;

            foreach (Control c in root.Controls)
            {
                T found = FindControl<T>(c, name);
                if (found != null) return found;
            }
            return null;
        }
    }
}
