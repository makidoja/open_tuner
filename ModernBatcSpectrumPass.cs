using System;
using System.Drawing;
using System.Reflection;
using System.Linq;
using System.Windows.Forms;
using opentuner.ExtraFeatures.BATCSpectrum;

namespace opentuner
{
    internal static class ModernBatcSpectrumPass
    {
        private static bool attached;
        private static ModernBatcSpectrumControl display;
        private static Label spectrumTitle;
        private static readonly Label[] receiverSquares = new Label[4];
        private static readonly Label[] receiverNames = new Label[4];
        private static Label scanHeader, rotateHeader, statusHeader;
        private static ToolTip stripTips;

        // Compact control strip to the right of the spectrum: one row per
        // receiver under column headers (RX | AUTO SCAN | ROTATE 30s | STATUS).
        private const int StripWidth = 300;
        private const int HeaderHeight = 16;
        private const int RowHeight = 19;
        private const int ColRx = 0;           // colour square + "RX1"
        private const int ColScan = 44;        // Auto Scan tick box column
        private const int ColumnGap = 6;
        // Tick box column widths follow their header text (DPI and font safe).
        private static int ScanColWidth = 62;
        private static int RotateColWidth = 66;
        private static int ColRotate { get { return ColScan + ScanColWidth + ColumnGap; } }
        private static int ColStatus { get { return ColRotate + RotateColWidth + ColumnGap; } }

        internal static void SetReceiverIndicatorVisibility(int receiverCount)
        {
            for (int i = 0; i < receiverSquares.Length; i++)
            {
                if (receiverSquares[i] != null && !receiverSquares[i].IsDisposed)
                    receiverSquares[i].Visible = i < receiverCount;
                if (receiverNames[i] != null && !receiverNames[i].IsDisposed)
                    receiverNames[i].Visible = i < receiverCount;
            }
        }

        private static Label MakeHeader(Panel card, string text)
        {
            Label header = new Label
            {
                Text = text,
                AutoSize = false,
                TextAlign = ContentAlignment.BottomCenter,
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

            // Below this width the top hardware controls begin to overlap and the
            // per-receiver RF/LO controls no longer fit cleanly. Keep the modern UI
            // at a practical minimum size instead of allowing controls to disappear.
            form.MinimumSize = new Size(1500, 800);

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
            // The original PictureBox is replaced above; restore Auto Scan
            // controls as children of the actual visible modern spectrum.
            FieldInfo activeField = typeof(ModernConceptForm).GetField(
                "activeQuickTuneSpectrum", BindingFlags.Instance | BindingFlags.NonPublic);
            activeField?.SetValue(form, display);
            display.SetReceiverCount(form.ModernReceiverCount);
            stripTips = new ToolTip();
            scanHeader = MakeHeader(card, "AUTO SCAN");
            rotateHeader = MakeHeader(card, "ROTATE 30s");
            statusHeader = MakeHeader(card, "STATUS");
            statusHeader.TextAlign = ContentAlignment.BottomLeft;
            CheckBox[] scanChecks = GetField<CheckBox[]>(form, "autoScanEnabled");
            if (scanChecks != null)
            {
                for (int rx = 0; rx < Math.Min(4, scanChecks.Length); rx++)
                {
                    int index = rx;
                    CheckBox check = scanChecks[rx];
                    if (check == null || check.IsDisposed)
                    {
                        // Original controls may have been disposed with the old box.
                        check = new CheckBox
                        {
                            Text = "RX" + (rx + 1) + " Auto Scan",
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
                    stripTips.SetToolTip(check, "RX" + (rx + 1) + ": Auto Scan QO-100 for a free signal");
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
                        BackColor = rx == 0 ? Color.FromArgb(40, 222, 126) :
                            rx == 1 ? Color.Gold :
                            rx == 2 ? Color.FromArgb(255, 142, 72) : Color.FromArgb(194, 128, 255)
                    };
                    receiverSquares[rx] = square;
                    card.Controls.Add(square);
                    square.BringToFront();

                    Label name = new Label
                    {
                        Name = "AutoScanReceiverNameRX" + (rx + 1),
                        Text = "RX" + (rx + 1),
                        AutoSize = false,
                        Size = new Size(28, RowHeight),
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
                        stripTips.SetToolTip(rotateChecks[rx], "RX" + (rx + 1) + ": rotate between stations every 30 s");
                        rotateChecks[rx].BringToFront();
                    }
                    form.ModernAutoScanChanged(index, check.Checked);

                    Label[] statusLabels = GetField<Label[]>(form, "autoScanStatusLabels");
                    if (statusLabels != null)
                    {
                        Label status = new Label
                        {
                            Text = "OFF",
                            Name = "AutoScanStatusRX" + (rx + 1),
                            Size = new Size(StripWidth - ColStatus, RowHeight),
                            AutoEllipsis = true,
                            TextAlign = ContentAlignment.MiddleLeft,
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
            for (int rx = 0; rx < 4; rx++)
            {
                bool visible = rx < form.ModernReceiverCount;
                if (scanChecks != null && scanChecks[rx] != null) scanChecks[rx].Visible = visible;
                if (rotatesForVisibility != null && rotatesForVisibility[rx] != null)
                    rotatesForVisibility[rx].Visible = visible;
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
            return receivers >= 4 ? 120 : receivers >= 3 ? 108 : 96;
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

            // One layout authority for one to four receiver rows.
            int usableWidth = Math.Max(300, card.ClientSize.Width - 36 - StripWidth);
            // Use the room available (up to 1600 px) so close channels keep their labels.
            int width = Math.Min(1600, usableWidth);
            int totalWidth = width + StripWidth + 12;
            int left = Math.Max(12, (card.ClientSize.Width - totalWidth) / 2);

            display.Size = new Size(width, height);
            display.Location = new Point(left, displayTop);

            if (scanHeader != null && !scanHeader.IsDisposed)
                ScanColWidth = Math.Max(40, TextRenderer.MeasureText(scanHeader.Text, scanHeader.Font).Width + 6);
            if (rotateHeader != null && !rotateHeader.IsDisposed)
                RotateColWidth = Math.Max(40, TextRenderer.MeasureText(rotateHeader.Text, rotateHeader.Font).Width + 6);

            int stripLeft = display.Right + 12;
            int headerTop = displayTop;
            if (scanHeader != null && !scanHeader.IsDisposed)
                scanHeader.SetBounds(stripLeft + ColScan, headerTop, ScanColWidth, HeaderHeight);
            if (rotateHeader != null && !rotateHeader.IsDisposed)
                rotateHeader.SetBounds(stripLeft + ColRotate, headerTop, RotateColWidth, HeaderHeight);
            if (statusHeader != null && !statusHeader.IsDisposed)
                statusHeader.SetBounds(stripLeft + ColStatus, headerTop, StripWidth - ColStatus, HeaderHeight);

            CheckBox[] checkboxes = GetField<CheckBox[]>(form, "autoScanEnabled");
            CheckBox[] rotates = GetField<CheckBox[]>(form, "rotate30Seconds");
            Label[] statuses = GetField<Label[]>(form, "autoScanStatusLabels");
            for (int rx = 0; rx < 4; rx++)
            {
                int rowTop = headerTop + HeaderHeight + 2 + rx * RowHeight;
                int boxTop = rowTop + (RowHeight - 16) / 2;

                Label square = receiverSquares[rx];
                if (square != null && !square.IsDisposed)
                    square.Location = new Point(stripLeft + ColRx, rowTop + (RowHeight - square.Height) / 2);
                Label name = receiverNames[rx];
                if (name != null && !name.IsDisposed)
                    name.Location = new Point(stripLeft + ColRx + 14, rowTop);

                CheckBox scan = checkboxes != null ? checkboxes[rx] : null;
                if (scan != null && !scan.IsDisposed)
                    scan.SetBounds(stripLeft + ColScan + (ScanColWidth - 16) / 2, boxTop, 16, 16);

                CheckBox rotate = rotates != null ? rotates[rx] : null;
                if (rotate != null && !rotate.IsDisposed)
                    rotate.SetBounds(stripLeft + ColRotate + (RotateColWidth - 16) / 2, boxTop, 16, 16);

                if (statuses != null && statuses[rx] != null && !statuses[rx].IsDisposed)
                    statuses[rx].SetBounds(stripLeft + ColStatus, rowTop, StripWidth - ColStatus, RowHeight);
            }
        }
    }
}
