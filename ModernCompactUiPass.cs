using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace opentuner
{
    internal static class ModernCompactUiPass
    {
        private static bool attached;
        // Terrestrial DATV uses higher rates (e.g. 4000 kS repeaters in VK); any rate can also be typed.
        private static readonly int[] SymbolRates = { 33, 66, 125, 250, 333, 500, 1000, 1500, 2000, 3000, 4000 };
        private static Panel spectrumCard;
        private static PictureBox spectrumProxy;
        private static Button connectButton;
        private static Button sourceSettingsButton;

        public static void Attach(ModernConceptForm form)
        {
            if (attached || form == null) return;
            attached = true;
            form.Shown += delegate { Apply(form); };
        }

        private static void Apply(ModernConceptForm form)
        {
            MainForm backend = form.Backend;
            ComboBox sourceCombo = form.SourceCombo;
            FlowLayoutPanel presetList = form.PresetList;
            PictureBox nativeSpectrum = form.BatcSpectrumBox;
            NumericUpDown[] srInputs = form.SrInputs;
            Panel[] videoHosts = form.VideoHosts;

            if (backend == null || sourceCombo == null) return;

            HideLeftNavigation(form);
            HidePresetSidebar(presetList);

            Panel header = sourceCombo.Parent as Panel;
            if (header != null)
            {
                CompactHeader(header, sourceCombo);
                BuildSingleTopBar(header, backend, sourceCombo);
            }

            if (srInputs != null) ReplaceSymbolRateControls(srInputs);
            if (videoHosts != null) TightenTunerCards(videoHosts);

            ConfigureSpectrum(nativeSpectrum);

            // Restore the QO-100 spectrum as it was when OpenTuner was closed.
            if (backend.BackendShowQo100Spectrum && header != null)
            {
                Control[] found = header.Controls.Find("ModernQo100Check", true);
                CheckBox qo100 = found.Length > 0 ? found[0] as CheckBox : null;
                if (qo100 != null && !qo100.Checked) qo100.Checked = true;
            }
        }

        private static void HideLeftNavigation(Form form)
        {
            foreach (Control c in form.Controls) HideLeftNavigationRecursive(c);
        }

        private static void HideLeftNavigationRecursive(Control root)
        {
            foreach (Control c in root.Controls)
            {
                Panel p = c as Panel;
                if (p != null && p.Dock == DockStyle.Left && p.Width >= 130 && p.Width <= 180 && ContainsText(p, "DATV-OT"))
                {
                    p.Visible = false;
                    p.Width = 0;
                    return;
                }
                if (c.HasChildren) HideLeftNavigationRecursive(c);
            }
        }

        private static void HidePresetSidebar(FlowLayoutPanel presetList)
        {
            if (presetList == null || presetList.Parent == null) return;
            Control side = presetList.Parent;
            side.Visible = false;
            side.Width = 0;
        }

        private static void CompactHeader(Panel header, ComboBox sourceCombo)
        {
            header.Height = 48;
            sourceCombo.Visible = false;

            foreach (Control c in header.Controls)
            {
                Label l = c as Label;
                if (l != null)
                {
                    if ((l.Text ?? "").IndexOf("MODERN RECEIVER", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        l.Text = "DATV-OT";
                        l.Font = new Font("Segoe UI Semibold", 11f);
                    }
                    else if (string.Equals((l.Text ?? "").Trim(), "READY", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals((l.Text ?? "").Trim(), "CONNECTED", StringComparison.OrdinalIgnoreCase))
                    {
                        l.Visible = false;
                    }
                }

                Button b = c as Button;
                if (b != null)
                {
                    string text = (b.Text ?? "").Trim();
                    if (string.Equals(text, "SETTINGS", StringComparison.OrdinalIgnoreCase) ||
                        text.IndexOf("SOURCE SETTINGS", StringComparison.OrdinalIgnoreCase) >= 0)
                        b.Visible = false;
                    else if (string.Equals(text, "CONNECT", StringComparison.OrdinalIgnoreCase))
                        connectButton = b;
                }
            }
        }

        private static void BuildSingleTopBar(Panel header, MainForm backend, ComboBox sourceCombo)
        {
            if (header.Controls["ModernSingleTopBar"] != null) return;

            Panel bar = new Panel
            {
                Name = "ModernSingleTopBar",
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(13, 28, 45),
                Padding = new Padding(12, 7, 12, 7)
            };

            FlowLayoutPanel left = new FlowLayoutPanel
            {
                Name = "ModernTopToolbar",
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                BackColor = Color.Transparent,
                Padding = new Padding(0),
                Margin = new Padding(0)
            };

            Label brand = new Label
            {
                Text = "DATV-OT",
                AutoSize = false,
                Width = 92,
                Height = 30,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Color.FromArgb(242, 247, 252),
                Font = new Font("Segoe UI Semibold", 11f),
                Margin = new Padding(0, 0, 12, 0)
            };
            left.Controls.Add(brand);
            new ToolTip().SetToolTip(brand, "DATV-OT V" + GlobalDefines.DisplayVersion + " by M0CKE, based on OpenTuner by ZR6TG");

            left.Controls.Add(ToolButton("PRESETS", delegate { backend.BackendShowPresets(); }));
            left.Controls.Add(ToolButton("RECORDINGS", delegate { backend.BackendOpenRecordingsFolder(); }));
            left.Controls.Add(ToolButton("SNAPSHOTS", delegate { backend.BackendOpenSnapshotsFolder(); }));
            Control chatButton = ToolButton("BATC CHAT", delegate { backend.BackendShowBatcChat(); });
            new ToolTip().SetToolTip(chatButton, "BATC Chat (key: C)");
            left.Controls.Add(chatButton);
            left.Controls.Add(ToolButton("STREAMS", delegate { backend.BackendOpenStreams(header.FindForm()); }));
            Control fullButton = ToolButton("FULL SCREEN", delegate { ModernFullscreenSupport.ToggleQuad(header.FindForm() as ModernConceptForm); });
            new ToolTip().SetToolTip(fullButton, "All receivers full screen (key: F)");
            left.Controls.Add(fullButton);
            left.Controls.Add(ToolButton("MEDIA SETTINGS", delegate { backend.BackendShowGeneralSettings(); }));

            sourceSettingsButton = ToolButton("SOURCE SETTINGS ▼", delegate { ShowSourceMenu(backend, sourceCombo); });
            left.Controls.Add(sourceSettingsButton);

            // A toggle button rather than a tick box: green when the spectrum is open, red when closed.
            CheckBox qo100 = new CheckBox
            {
                Text = "SPECTRUM",
                Appearance = Appearance.Button,
                FlatStyle = FlatStyle.Flat,
                // Same height, top and spacing as the other toolbar buttons.
                AutoSize = false,
                Height = 30,
                Padding = new Padding(0),
                Checked = false,
                ForeColor = Color.White,
                BackColor = Color.Transparent,
                Font = new Font("Segoe UI Semibold", 8.25f),
                Margin = new Padding(0, 0, 5, 0),
                Cursor = Cursors.Hand
            };
            Action fitQo100 = delegate
            {
                qo100.Width = TextRenderer.MeasureText(qo100.Text, qo100.Font).Width + 18;
            };
            fitQo100();
            qo100.TextChanged += delegate { fitQo100(); };   // "QO-100" on narrow windows
            qo100.FlatAppearance.BorderSize = 0;
            qo100.Paint += (s, e) =>
            {
                bool on = qo100.Checked;
                Color fill = on ? Color.FromArgb(17, 91, 59) : Color.FromArgb(112, 30, 38);
                Color edge = on ? Color.FromArgb(38, 140, 86) : Color.FromArgb(168, 52, 62);
                ModernRoundedStyle.PaintPill(e.Graphics, qo100, fill, edge, qo100.Text, Color.White, qo100.Font);
            };
            qo100.CheckedChanged += delegate
            {
                qo100.Invalidate();
                SetSpectrumVisible(qo100.Checked);
                backend.BackendShowQo100Spectrum = qo100.Checked;   // remembered for next start
            };
            left.Controls.Add(qo100);

            // Keep HELP adjacent to CONNECTED, independent of left toolbar content.
            Panel right = topRight = new Panel { Name = "ModernTopRight", Dock = DockStyle.Right, Width = RightFull, BackColor = Color.Transparent };
            Button help = ToolButton("HELP", delegate { OpenUserManual(); });
            help.Name = "ModernCompactHelpButton";
            help.Dock = DockStyle.Left;
            help.Width = 64;
            help.Margin = new Padding(0);
            right.Controls.Add(help);
            right.Controls.Add(new Panel { Dock = DockStyle.Left, Width = 6, BackColor = Color.Transparent });

            // Support the project (Ko-fi), left of HELP.
            // Drawn by hand on one line: as Button text the heart (a fallback-font glyph)
            // made "\u2665 DONATE" wrap, leaving only a small heart visible.
            Button donate = ToolButton("", delegate { OpenUrl(DonateUrl); });
            donate.Name = "ModernCompactDonateButton";
            donate.AccessibleName = "Donate";
            donate.AutoSize = false;
            donate.Dock = DockStyle.Left;
            donate.Width = 92;
            donate.Margin = new Padding(0);
            donate.ForeColor = Color.FromArgb(255, 120, 130);
            donate.Paint += PaintDonate;
            new ToolTip().SetToolTip(donate, "Support DATV-OT development: ko-fi.com/m0cke");
            right.Controls.Add(donate);

            if (connectButton == null)
                connectButton = ToolButton("CONNECT", delegate { });
            else
            {
                connectButton.Visible = true;
                connectButton.AutoSize = false;
            }

            connectButton.Dock = DockStyle.Right;
            connectButton.Width = 118;
            connectButton.Margin = new Padding(0);
            connectButton.Font = new Font("Segoe UI Semibold", 9f);
            connectButton.FlatStyle = FlatStyle.Flat;
            connectButton.BackColor = Color.FromArgb(28, 139, 253);
            connectButton.ForeColor = Color.White;
            connectButton.FlatAppearance.BorderColor = Color.FromArgb(28, 139, 253);
            right.Controls.Add(connectButton);

            bar.Controls.Add(left);
            bar.Controls.Add(right);
            header.Controls.Add(bar);
            bar.BringToFront();

            brand.Name = "ModernBrandLabel";
            qo100.Name = "ModernQo100Check";
            new ToolTip().SetToolTip(qo100, "Show or hide the QO-100 wideband spectrum (key: Q)");
            HookTopBarFit(left);
        }

        // ---- Narrow windows (high display scaling on small screens) ----------
        // The toolbar is one row. When it does not fit, step down: hide the
        // "HW:" label, then use short labels, then hide the OpenTuner name.
        private static readonly string[,] ShortLabels =
        {
            { "MEDIA SETTINGS", "MEDIA" },
            { "SOURCE SETTINGS ▼", "SOURCE ▼" },
            { "BATC CHAT", "CHAT" },
            { "FULL SCREEN", "FULL" },
            { "RECORDINGS", "RECORDS" },
        };
        private static int topBarStage = -1;
        // Stage 4: narrow LNB buttons ("1A: 18V") and tighter buttons. Stage 5: DONATE as a heart,
        // HELP as "?", a narrower CONNECT (the right-hand group).
        private const int MaxStage = 5, LnbFull = 122, LnbCompact = 84, RightFull = 282, RightCompact = 176;
        private static Panel topRight;
        private static bool fittingTopBar;

        private static void HookTopBarFit(FlowLayoutPanel left)
        {
            left.SizeChanged += delegate { FitTopBar(left); };
            left.ControlAdded += delegate { topBarStage = -1; FitTopBar(left); };
            // LNB buttons appear/disappear with the hardware, so re-check now and then.
            Timer recheck = new Timer { Interval = 1000 };
            recheck.Tick += delegate
            {
                if (left.IsDisposed) { recheck.Stop(); recheck.Dispose(); return; }
                FitTopBar(left);
            };
            recheck.Start();
        }

        // Works out which stage fits by measuring, without changing the bar, and changes it only when the
        // stage changes. (It used to try each stage on the bar itself, once a second and on every resize:
        // on a narrow window the buttons visibly jumped between full and short labels, i.e. flickered.)
        private static void FitTopBar(FlowLayoutPanel left)
        {
            if (fittingTopBar || left.IsDisposed || left.ClientSize.Width <= 0) return;
            fittingTopBar = true;
            try
            {
                int chosen = MaxStage;
                int rightNow = topRight != null && !topRight.IsDisposed ? topRight.Width : RightFull;
                for (int stage = 0; stage <= MaxStage; stage++)
                {
                    // The room the left group gets at this stage (the right group is narrower at stage 5).
                    int room = left.ClientSize.Width + rightNow - (stage >= 5 ? RightCompact : RightFull);
                    if (TopBarRequiredWidth(left, stage) <= room) { chosen = stage; break; }
                }
                if (chosen != topBarStage)
                {
                    ApplyTopBarStage(left, chosen);
                    topBarStage = chosen;
                    Serilog.Log.Information("Top bar fit: width {Width}, compact stage {Stage}", left.ClientSize.Width, chosen);
                }
            }
            finally { fittingTopBar = false; }
        }

        private static bool IsLnbButton(Control c) { return c.Name != null && c.Name.StartsWith("ModernLnb", StringComparison.Ordinal) && c is Button; }

        private static void ApplyTopBarStage(FlowLayoutPanel left, int stage)
        {
            bool compactLnb = stage >= 4;
            if (ModernHardwareUiPass.CompactLnb != compactLnb)
            {
                ModernHardwareUiPass.CompactLnb = compactLnb;
                ModernHardwareUiPass.RelabelLnb();
            }
            ApplyRightStage(stage >= 5);
            left.SuspendLayout();
            foreach (Control c in left.Controls)
            {
                if (c.Name == "ModernHardwareLabel")
                {
                    // Hidden from stage 1. Its text is still updated by the hardware pass.
                    if (c.Visible != (stage < 1)) c.Visible = stage < 1;
                    continue;
                }
                if (c.Name == "ModernBrandLabel")
                {
                    if (c.Visible != (stage < 3)) c.Visible = stage < 3;
                    continue;
                }
                if (!(c is Button) && !(c is CheckBox)) continue;
                if (IsLnbButton(c))
                {
                    int w = compactLnb ? LnbCompact : LnbFull;
                    if (c.Width != w) c.Width = w;
                }
                else if (c is Button)
                {
                    var pad = compactLnb ? new Padding(3, 0, 3, 0) : new Padding(6, 0, 6, 0);
                    if (c.Padding != pad) c.Padding = pad;
                }
                Padding margin = new Padding(0, 0, compactLnb ? 3 : 5, 0);
                if (c.Margin != margin) c.Margin = margin;
                string wanted = LabelForStage(c.Text, stage);
                if (wanted != null && c.Text != wanted)
                    c.Text = wanted;
            }
            left.ResumeLayout(true);
        }

        /// <summary>Stage 5: ♥ (DONATE), ? (HELP) and a narrower CONNECT.</summary>
        private static void ApplyRightStage(bool compact)
        {
            if (topRight == null || topRight.IsDisposed) return;
            int want = compact ? RightCompact : RightFull;
            if (topRight.Width == want) return;
            topRight.SuspendLayout();
            Control help = topRight.Controls["ModernCompactHelpButton"];
            Control donate = topRight.Controls["ModernCompactDonateButton"];
            if (help != null) { help.Width = compact ? 36 : 64; help.Text = compact ? "?" : "HELP"; }
            if (donate != null) { donate.Width = compact ? 34 : 92; donate.Invalidate(); }
            if (connectButton != null) connectButton.Width = compact ? 94 : 118;
            topRight.Width = want;
            topRight.ResumeLayout(true);
        }

        // The label a top-bar button has at this stage (null: not one of the shortened buttons).
        private static string LabelForStage(string text, int stage)
        {
            for (int i = 0; i < ShortLabels.GetLength(0); i++)
            {
                string full = ShortLabels[i, 0], shortText = ShortLabels[i, 1];
                if (text == full || text == shortText) return stage >= 2 ? shortText : full;
            }
            return null;
        }

        // The width the bar would need at this stage, measured without changing it.
        private static int TopBarRequiredWidth(FlowLayoutPanel left, int stage)
        {
            int total = left.Padding.Horizontal;
            foreach (Control c in left.Controls)
            {
                bool visible = c.Name == "ModernHardwareLabel" ? stage < 1 :
                               c.Name == "ModernBrandLabel" ? stage < 3 : c.Visible;
                if (!visible) continue;
                int width = c.AutoSize ? c.GetPreferredSize(Size.Empty).Width : c.Width;
                string wanted = (c is Button || c is CheckBox) ? LabelForStage(c.Text, stage) : null;
                if (wanted != null && wanted != c.Text)
                    width += TextRenderer.MeasureText(wanted, c.Font).Width - TextRenderer.MeasureText(c.Text, c.Font).Width;
                bool compact = stage >= 4;
                if (IsLnbButton(c)) width = compact ? LnbCompact : LnbFull;
                else if (c is Button && c.AutoSize) width += (compact ? 6 : 12) - c.Padding.Horizontal;
                int margin = (c is Button || c is CheckBox) ? (compact ? 3 : 5) : c.Margin.Horizontal;
                total += width + margin;
            }
            return total;
        }

        public const string DonateUrl = "https://ko-fi.com/m0cke";

        private static void OpenUrl(string url)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = url, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Unable to open {Url}", url);
                MessageBox.Show("Could not open " + url, "DATV-OT", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private static void OpenUserManual()
        {
            try
            {
                string local = System.IO.Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory, "Help", "OpenTuner-User-Manual.html");
                string destination = System.IO.File.Exists(local) ? local :
                    "https://github.com/makidoja/open_tuner/blob/connect-state-test/docs/OpenTuner-User-Manual.html";
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = destination,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Unable to open OpenTuner manual");
                MessageBox.Show("The manual could not be opened. Visit github.com/makidoja/open_tuner.",
                    "DATV-OT Help", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static void ShowSourceMenu(MainForm backend, ComboBox hiddenSourceCombo)
        {
            string[] names = backend.BackendSourceNames();
            if (names == null || names.Length == 0) return;

            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Font = new Font("Segoe UI", 9f);
            menu.ShowImageMargin = false;
            menu.BackColor = Color.FromArgb(13, 28, 45);
            menu.ForeColor = Color.FromArgb(242, 247, 252);

            for (int i = 0; i < names.Length; i++)
            {
                int index = i;
                ToolStripMenuItem item = new ToolStripMenuItem(names[i]);
                item.ForeColor = Color.FromArgb(242, 247, 252);
                item.BackColor = Color.FromArgb(13, 28, 45);
                item.Checked = backend.BackendSelectedSourceIndex == i;
                item.Click += delegate
                {
                    backend.BackendSelectedSourceIndex = index;
                    if (hiddenSourceCombo != null && index >= 0 && index < hiddenSourceCombo.Items.Count)
                        hiddenSourceCombo.SelectedIndex = index;
                    ModernConceptForm modern = Application.OpenForms.OfType<ModernConceptForm>().FirstOrDefault();
                    if (modern != null) modern.ShowSourceSettingsAndApply(index);
                    else backend.BackendShowSourceSettings(index);
                };
                menu.Items.Add(item);
            }

            // The SDR is a receiver type of the WinterHill source: its own entry, so it can be found.
            var selectedWh = backend.BackendSelectedSource as opentuner.MediaSources.WinterHill.WinterHillSource;
            ToolStripMenuItem sdrItem = new ToolStripMenuItem("SDR on this PC (SDRplay, RTL-SDR, HackRF, Pluto …)")
            {
                ForeColor = Color.FromArgb(242, 247, 252),
                BackColor = Color.FromArgb(13, 28, 45),
                Checked = selectedWh != null && selectedWh.SelectedInterface == 4,
                ToolTipText = "Use one to four SDRs on this PC as receivers (the WinterHill source's SDR type), and set them up."
            };
            sdrItem.Click += delegate
            {
                ModernConceptForm modern = Application.OpenForms.OfType<ModernConceptForm>().FirstOrDefault();
                if (modern != null) modern.SelectSdrSource();
            };
            menu.Items.Add(sdrItem);

            AddReceiverTypeItems(menu, backend);
            AddTsRedirectItems(menu, backend);
            AddStartupSetupItems(menu);

            ModernWindowTheme.ThemeContextMenu(menu);

            // Deliberately do not Dispose() from the Closed event. WinForms can still
            // be completing OnItemClicked at that point; disposing there causes the
            // ObjectDisposedException seen when selecting a source.
            if (sourceSettingsButton != null)
                menu.Show(sourceSettingsButton, new Point(0, sourceSettingsButton.Height));
        }

        // The default setup DATV-OT starts with: source, connected, each receiver's tuning, the streams.
        private static void AddStartupSetupItems(ContextMenuStrip menu)
        {
            ModernConceptForm modern = Application.OpenForms.OfType<ModernConceptForm>().FirstOrDefault();
            if (modern == null) return;
            menu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem save = new ToolStripMenuItem("Save this setup as the default");
            save.ToolTipText = "Start DATV-OT with this source (connected if it is now), each receiver's frequency, and the stream in each stream window.";
            save.Click += delegate { modern.SaveStartupSetup(); };
            menu.Items.Add(save);
            ToolStripMenuItem clear = new ToolStripMenuItem("Clear the saved default") { Enabled = modern.HasSavedSetup };
            clear.Click += delegate { modern.ClearStartupSetup(); };
            menu.Items.Add(clear);
            menu.ShowItemToolTips = true;
        }

        // WinterHill: switch receiver type in one click (PicoTuner for the repeater, Winter Hill for the
        // satellite, ...); each type keeps its own address and port.
        private static void AddReceiverTypeItems(ContextMenuStrip menu, MainForm backend)
        {
            var wh = backend.BackendSelectedSource as opentuner.MediaSources.WinterHill.WinterHillSource;
            if (wh == null) return;
            Color fore = Color.FromArgb(242, 247, 252);
            Color back = Color.FromArgb(13, 28, 45);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem(backend.BackendSourceInitialised ?
                "RECEIVER TYPE (switching disconnects)" : "RECEIVER TYPE") { Enabled = false, ForeColor = Color.FromArgb(140, 160, 180), BackColor = back });
            foreach (byte iface in new byte[] { 2, 3, 4 })
            {
                byte chosen = iface;
                ToolStripMenuItem item = new ToolStripMenuItem("   " + wh.InterfaceMenuText(iface))
                {
                    ForeColor = fore,
                    BackColor = back,
                    Checked = wh.SelectedInterface == iface
                };
                item.Click += delegate
                {
                    ModernConceptForm modern = Application.OpenForms.OfType<ModernConceptForm>().FirstOrDefault();
                    if (modern != null) modern.QuickSwitchWinterHill(chosen);
                };
                menu.Items.Add(item);
            }
        }

        // Winter Hill / PicoTuner over IP: send a receiver's TS to this PC, and
        // choose which of this PC's addresses to use when it has several.
        private static void AddTsRedirectItems(ContextMenuStrip menu, MainForm backend)
        {
            opentuner.MediaSources.OTSource source = backend.BackendActiveSource;
            if (source == null || !source.SupportsTsRedirect) return;

            string local = source.LocalTsAddress;
            if (string.IsNullOrEmpty(local)) return;

            Color fore = Color.FromArgb(242, 247, 252);
            Color back = Color.FromArgb(13, 28, 45);
            menu.Items.Add(new ToolStripSeparator());

            int receivers = Math.Max(1, Math.Min(4, backend.BackendTunerCount));
            for (int rx = 0; rx < receivers; rx++)
            {
                int index = rx;
                string dest = source.TsDestination(rx);
                bool here = dest == local;
                string text = "Send RX " + (char)('A' + rx) + " TS to this PC (" + local + ")";
                if (!string.IsNullOrEmpty(dest) && !here) text += "  - now going to " + dest;
                ToolStripMenuItem item = new ToolStripMenuItem(text) { ForeColor = fore, BackColor = back, Checked = here };
                item.Click += delegate { source.SendTsToThisPc(index); };
                menu.Items.Add(item);
            }

            if (receivers > 1)
            {
                ToolStripMenuItem all = new ToolStripMenuItem("Send all receivers' TS to this PC") { ForeColor = fore, BackColor = back };
                all.Click += delegate { for (int rx = 0; rx < receivers; rx++) source.SendTsToThisPc(rx); };
                menu.Items.Add(all);
            }

            System.Collections.Generic.IList<string> choices = source.LocalTsAddressChoices;
            if (choices != null && choices.Count > 1)
            {
                ToolStripMenuItem pick = new ToolStripMenuItem("This PC's address for the TS") { ForeColor = fore, BackColor = back };
                foreach (string ip in choices)
                {
                    string address = ip;
                    ToolStripMenuItem choice = new ToolStripMenuItem(address) { ForeColor = fore, BackColor = back, Checked = address == local };
                    choice.Click += delegate { source.SetLocalTsAddress(address); };
                    pick.DropDownItems.Add(choice);
                }
                menu.Items.Add(pick);
            }
        }

        private static readonly Font DonateHeartFont = new Font("Segoe UI Symbol", 11f);

        private static void PaintDonate(object sender, PaintEventArgs e)
        {
            Button b = (Button)sender;
            const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            Size heart = TextRenderer.MeasureText(e.Graphics, "\u2665", DonateHeartFont, Size.Empty, flags);
            if (b.Width < 60)
            {
                // Narrow windows: the heart alone.
                TextRenderer.DrawText(e.Graphics, "\u2665", DonateHeartFont, new Rectangle(0, 0, b.Width, b.Height), b.ForeColor,
                    flags | TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
                return;
            }
            Size word = TextRenderer.MeasureText(e.Graphics, "DONATE", b.Font, Size.Empty, flags);
            const int gap = 4;
            int x = (b.Width - heart.Width - gap - word.Width) / 2;
            TextRenderer.DrawText(e.Graphics, "\u2665", DonateHeartFont,
                new Rectangle(x, 0, heart.Width, b.Height), b.ForeColor, flags | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(e.Graphics, "DONATE", b.Font,
                new Rectangle(x + heart.Width + gap, 0, word.Width + 2, b.Height), b.ForeColor, flags | TextFormatFlags.VerticalCenter);
        }

        private static Button ToolButton(string text, Action click)
        {
            Button b = new Button
            {
                Text = text,
                AutoSize = true,
                // Shrink as well as grow, so the short labels used on narrow
                // windows actually free up space.
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(0, 30),
                Height = 30,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(18, 38, 60),
                ForeColor = Color.FromArgb(242, 247, 252),
                Font = new Font("Segoe UI Semibold", 8.25f),
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 5, 0),
                Padding = new Padding(6, 0, 6, 0)
            };
            b.FlatAppearance.BorderColor = Color.FromArgb(37, 67, 94);
            b.Click += delegate { click(); };
            return b;
        }

        private static void ReplaceSymbolRateControls(NumericUpDown[] inputs)
        {
            for (int tuner = 0; tuner < GlobalDefines.MaxReceivers && tuner < inputs.Length; tuner++)
            {
                NumericUpDown input = inputs[tuner];
                if (input == null || input.Parent == null) continue;
                if (input.Parent.Controls["ModernSrCombo" + tuner] != null) continue;

                ComboBox combo = new ComboBox
                {
                    Name = "ModernSrCombo" + tuner,
                    DropDownStyle = ComboBoxStyle.DropDown,      // pick a rate or type one (kS)
                    FlatStyle = FlatStyle.Flat,
                    BackColor = Color.FromArgb(18, 38, 60),
                    ForeColor = Color.FromArgb(242, 247, 252),
                    Font = new Font("Segoe UI", 9f),
                    Bounds = input.Bounds
                };

                foreach (int sr in SymbolRates) combo.Items.Add(sr);
                int initial = (int)input.Value;
                if (!combo.Items.Contains(initial)) combo.Items.Add(initial);
                combo.SelectedItem = initial;

                combo.SelectedIndexChanged += delegate
                {
                    if (combo.SelectedItem == null) return;
                    decimal value = Convert.ToDecimal((int)combo.SelectedItem);
                    input.Value = Math.Min(input.Maximum, Math.Max(input.Minimum, value));
                };
                // A typed rate applies on Enter or when leaving the box; anything else is put back.
                NumericUpDown target = input;
                Action applyTyped = delegate
                {
                    int typed;
                    string text = (combo.Text ?? "").Trim().Replace("kS", "").Replace("KS", "").Trim();
                    if (int.TryParse(text, out typed) && typed >= (int)target.Minimum && typed <= (int)target.Maximum)
                    {
                        if (!combo.Items.Contains(typed)) combo.Items.Add(typed);
                        combo.SelectedItem = typed;
                        target.Value = typed;
                    }
                    else combo.Text = ((int)target.Value).ToString();
                };
                combo.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { applyTyped(); e.SuppressKeyPress = true; } };
                combo.Leave += (s, e) => applyTyped();

                input.ValueChanged += delegate
                {
                    int value = (int)input.Value;
                    if (!combo.Items.Contains(value)) combo.Items.Add(value);
                    if (!Equals(combo.SelectedItem, value)) combo.SelectedItem = value;
                };

                input.Parent.Controls.Add(combo);
                combo.BringToFront();
                input.Visible = false;
            }
        }

        private static void TightenTunerCards(Panel[] hosts)
        {
            for (int tuner = 0; tuner < 2 && tuner < hosts.Length; tuner++)
            {
                Panel host = hosts[tuner];
                if (host == null || host.Parent == null) continue;
                foreach (Control c in host.Parent.Controls)
                {
                    Panel p = c as Panel;
                    if (p != null && p.Dock == DockStyle.Bottom && p.Height >= 180)
                    {
                        p.Height = 170;
                        break;
                    }
                }
            }
        }

        private static void ConfigureSpectrum(PictureBox nativeSpectrum)
        {
            if (nativeSpectrum == null || nativeSpectrum.Parent == null) return;
            spectrumCard = nativeSpectrum.Parent as Panel;
            if (spectrumCard == null) return;

            foreach (Control c in spectrumCard.Controls)
            {
                PictureBox pb = c as PictureBox;
                if (pb != null && !ReferenceEquals(pb, nativeSpectrum))
                {
                    spectrumProxy = pb;
                    break;
                }
            }

            spectrumCard.Resize += delegate { LayoutSpectrumCompact(); };
            SetSpectrumVisible(false);
        }

        private static void SetSpectrumVisible(bool visible)
        {
            if (spectrumCard == null) return;
            spectrumCard.Visible = visible;
            ModernConceptForm owner = spectrumCard.FindForm() as ModernConceptForm;
            int receivers = owner == null ? 2 : owner.ModernReceiverCount;
            spectrumCard.Height = visible ? ModernBatcSpectrumPass.CardHeight(receivers) : 0;
            if (visible) LayoutSpectrumCompact();
        }

        private static void LayoutSpectrumCompact()
        {
            if (spectrumCard == null || spectrumProxy == null || !spectrumCard.Visible) return;

            int available = Math.Max(300, spectrumCard.ClientSize.Width - 24);
            int width = Math.Min(760, available);
            int height = 126;

            spectrumProxy.SizeMode = PictureBoxSizeMode.Zoom;
            spectrumProxy.Size = new Size(width, height);
            spectrumProxy.Location = new Point(Math.Max(12, (spectrumCard.ClientSize.Width - width) / 2), 32);
            spectrumProxy.BringToFront();
        }

        private static bool ContainsText(Control root, string text)
        {
            foreach (Control c in root.Controls)
            {
                if ((c.Text ?? "").IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                if (c.HasChildren && ContainsText(c, text)) return true;
            }
            return false;
        }
    }
}
