using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using opentuner.MediaSources.WinterHill;
using opentuner.Utilities;
using System.Threading.Tasks;
using System.Windows.Forms;
using opentuner.ExtraFeatures.BATCSpectrum;
using opentuner.MediaSources;

namespace opentuner
{
    public sealed partial class ModernConceptForm : Form
    {
        private readonly MainForm backend;
        private readonly OTSourceData[] lastData = new OTSourceData[MaxRx];
        private readonly Panel[] videoHosts = new Panel[MaxRx];
        private readonly HashSet<Control> arrangedVideoControls = new HashSet<Control>();
        private readonly NumericUpDown[] freqInputs = new NumericUpDown[MaxRx];
        private readonly NumericUpDown[] srInputs = new NumericUpDown[MaxRx];
        private readonly Label[] liveFreq = new Label[MaxRx];
        private readonly Label[] serviceLabels = new Label[MaxRx];
        private readonly Label[] lockLabels = new Label[MaxRx];
        private readonly ToolTip streamTips = new ToolTip();
        private readonly Label[] merLabels = new Label[MaxRx];
        private readonly Label[] marginLabels = new Label[MaxRx];
        private readonly TrackBar[] volumeBars = new TrackBar[MaxRx];
        private readonly Button[] muteButtons = new Button[MaxRx];
        private readonly int[] savedVolume = System.Linq.Enumerable.Repeat(60, GlobalDefines.MaxReceivers).ToArray();

        private ComboBox sourceCombo;
        private ComboBox layoutCombo;
        private Button connectionPill;
        private Button connectButton;
        private bool picoProbeActive;
        private DateTime picoProbeStarted = DateTime.MinValue;
        private DateTime picoProbeLastReport = DateTime.MinValue;
        private bool picoProbeAvailable;
        private int picoProbeConsecutiveFailures;
        private int picoProbeConsecutiveSuccesses;
        private bool connectButtonAllowed;
        private enum ReceiverButtonState { Waiting, Ready, Connecting, Connected, Resetting, Offline }
        private ReceiverButtonState? renderedButtonState;
        private string picoProbeHost;
        private DateTime picoLastProbe = DateTime.MinValue;
        private int picoProbeGeneration;
        private bool allowManualConnect;
        private DateTime picoResetAt = DateTime.MinValue;
        private volatile bool picoResetPending;
        private int picoResetGeneration;
        private FlowLayoutPanel presetList;
        private PictureBox batcSpectrumBox;
        private BATCSpectrum batcSpectrum;

        // Typed access for the Modern*Pass helpers. These replace reflection lookups
        // by field name, so a rename is now a compile error instead of a silent no-op.
        internal MainForm Backend { get { return backend; } }
        internal ComboBox SourceCombo { get { return sourceCombo; } }
        internal FlowLayoutPanel PresetList { get { return presetList; } }
        internal PictureBox BatcSpectrumBox { get { return batcSpectrumBox; } }
        internal BATCSpectrum BatcSpectrum { get { return batcSpectrum; } }
        internal NumericUpDown[] FreqInputs { get { return freqInputs; } }
        internal NumericUpDown[] SrInputs { get { return srInputs; } }
        internal Panel[] VideoHosts { get { return videoHosts; } }
        internal Label[] LiveFreq { get { return liveFreq; } }
        internal Label[] ServiceLabels { get { return serviceLabels; } }
        internal Label[] LockLabels { get { return lockLabels; } }
        internal TrackBar[] VolumeBars { get { return volumeBars; } }
        internal Button[] MuteButtons { get { return muteButtons; } }
        private ModernBatcSpectrumControl activeQuickTuneSpectrum;
        private readonly CheckBox[] autoScanEnabled = new CheckBox[MaxRx];
        private readonly CheckBox[] rotate30Seconds = new CheckBox[MaxRx];
        private readonly DateTime[] rotationStartedUtc = new DateTime[MaxRx];
        private readonly double[] rotationFrequencyMHz = new double[MaxRx];
        private readonly DateTime[] noLockSince = new DateTime[MaxRx];
        private readonly DateTime[] lastAutoTune = new DateTime[MaxRx];
        private readonly DateTime[] lastSignalStatus = new DateTime[MaxRx];
        private readonly double[] lastAutoFrequency = new double[MaxRx];
        private readonly string[] autoScanState = System.Linq.Enumerable.Repeat("OFF", GlobalDefines.MaxReceivers).ToArray();
        private readonly Label[] autoScanStatusLabels = new Label[MaxRx];
        private readonly DateTime[] spectrumMissingSince = new DateTime[MaxRx];
        private DateTime lastAutoScanCheck = DateTime.MinValue;
        private Timer uiTimer;
        private Timer autoScanTimer;
        private System.Threading.Timer picoPollTimer;
        private int visibleTuners = 2;
        private TableLayoutPanel receiverGrid;
        internal const int MaxRx = GlobalDefines.MaxReceivers;
        private Panel spectrumCardPanel;
        private readonly Panel[] receiverCards = new Panel[MaxRx];
        private readonly Panel[] receiverControls = new Panel[MaxRx];
        private readonly Dictionary<Control, Rectangle> originalReceiverBounds = new Dictionary<Control, Rectangle>();
        private readonly Dictionary<Control, Font> originalReceiverFonts = new Dictionary<Control, Font>();
        private bool connectRequested;
        private string lastConnectionDiagnostic;
        private bool audioInitialised;

        private static readonly Color Bg = Color.FromArgb(7, 17, 29);
        private static readonly Color Surface = Color.FromArgb(13, 28, 45);
        private static readonly Color Surface2 = Color.FromArgb(18, 38, 60);
        private static readonly Color Border = Color.FromArgb(37, 67, 94);
        private static readonly Color Accent = Color.FromArgb(28, 139, 253);
        private static readonly Color Green = Color.FromArgb(40, 222, 126);
        private static readonly Color Text = Color.FromArgb(242, 247, 252);
        private static readonly Color Muted = Color.FromArgb(142, 165, 190);

        public ModernConceptForm(string[] args)
        {
            base.Text = ModernBranding.ProductTitle;
            StartPosition = FormStartPosition.CenterScreen;
            WindowState = FormWindowState.Maximized;
            MinimumSize = MinimumSizeFor(2);
            BackColor = Bg;
            ForeColor = Text;
            Font = new Font("Segoe UI", 9f);

            backend = new MainForm(args);
            backend.ShowInTaskbar = false;
            backend.ModernVideoDoubleClick += t =>
            {
                LastShortcutTuner = t;
                if (InvokeRequired) BeginInvoke((Action)(() => ModernFullscreenSupport.VideoDoubleClick(this, t)));
                else ModernFullscreenSupport.VideoDoubleClick(this, t);
            };
            backend.ModernWheelVolume += (t, step) =>
            {
                if (InvokeRequired) BeginInvoke((Action)(() => WheelVolume(t, step))); else WheelVolume(t, step);
            };
            backend.Opacity = 0;
            backend.BackendPrepare();
            backend.BackendSourceData += BackendSourceData;

            BuildInterface();
            ApplyReceiverCount();
            LoadSources();
            BeginStartupSetup();
            RefreshPicoProbeTarget();
            Serilog.Log.Information("[CONNECT-DIAG] Startup sources={Sources}, selected={Index}, name={Name}", sourceCombo.Items.Count, sourceCombo.SelectedIndex, sourceCombo.SelectedItem);
            LoadPresets();

            Shown += delegate { StartBatcSpectrum(); };
            Shown += delegate { if (!ModernScreenshotMode.Active) ModernUpdateChecker.CheckOnStartup(this); };

            uiTimer = new Timer { Interval = 300 };
            uiTimer.Tick += delegate
            {
                // Scan must run independently of video adoption and status UI.
                // An exception in those paths previously left Auto Scan ARMED.
                try { RefreshConnectionState(); }
                catch (Exception ex) { Serilog.Log.Warning(ex, "Connection status refresh failed"); }
            };
            uiTimer.Start();
            // Probe scheduling is independent of the video/UI refresh timer.
            // Only dispatch work to the UI thread; the Ping itself remains asynchronous.
            picoPollTimer = new System.Threading.Timer(delegate
            {
                try
                {
                    if (IsDisposed || Disposing || !IsHandleCreated) return;
                    BeginInvoke((MethodInvoker)delegate { if (!IsDisposed) UpdatePicoProbe(); });
                }
                catch (InvalidOperationException) { }
            }, null, 0, 2000);

            // Independent periodic scanner: video/control UI updates must never
            // starve the QO-100 scan state machine.
            autoScanTimer = new Timer { Interval = 1000 };
            autoScanTimer.Tick += delegate { AutoScanTick(); };
            Shown += delegate { autoScanTimer.Start(); AutoScanTick(); };
            guideTimer = new Timer { Interval = 500 };
            guideTimer.Tick += delegate { UpdateGuides(); };
            Shown += delegate { guideTimer.Start(); };
            channelScanTimer = new Timer { Interval = 250 };
            channelScanTimer.Tick += delegate { ChannelScanTick(); };
            channelScanner.TuneRequested += (rx, ch) => ScanTuneTo(rx, ch);
            channelScanner.StateChanged += (rx, state) => PaintScanButton(rx);
            Shown += delegate { channelScanTimer.Start(); };
        }

        private void BuildInterface()
        {
            Panel root = new Panel { Dock = DockStyle.Fill, BackColor = Bg };
            Controls.Add(root);

            Panel nav = BuildNav();
            nav.Dock = DockStyle.Left;
            nav.Width = 150;
            root.Controls.Add(nav);

            Panel content = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12), BackColor = Bg };
            root.Controls.Add(content);
            content.BringToFront();

            Panel header = BuildHeader();
            header.Dock = DockStyle.Top;
            header.Height = 56;
            content.Controls.Add(header);

            Panel footer = BuildFooter();
            footer.Dock = DockStyle.Bottom;
            footer.Height = 34;
            content.Controls.Add(footer);

            Panel main = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 10, 0, 8), BackColor = Bg };
            content.Controls.Add(main);
            main.BringToFront();

            Panel right = BuildRightPanel();
            right.Dock = DockStyle.Right;
            right.Width = 270;
            main.Controls.Add(right);

            Panel work = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 0, 10, 0), BackColor = Bg };
            main.Controls.Add(work);
            work.BringToFront();

            Panel spectrumCard = BuildSpectrumCard();
            spectrumCard.Dock = DockStyle.Top;
            spectrumCard.Height = 319;
            spectrumCardPanel = spectrumCard;
            work.Controls.Add(spectrumCard);

            // Up to 4 columns x 2 rows: 1, 2 and 4 receivers use the first two columns as before;
            // 5 to 8 receivers are tiles, 4 to a row (ApplyReceiverCount).
            TableLayoutPanel tunerGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 4,
                RowCount = 2,
                BackColor = Bg,
                Padding = new Padding(0, 10, 0, 0)
            };
            tunerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            tunerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            tunerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 0));
            tunerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 0));
            tunerGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            tunerGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            work.Controls.Add(tunerGrid);
            tunerGrid.BringToFront();

            for (int rx = 0; rx < MaxRx; rx++)
            {
                Point cell = CellFor(rx, 4);
                Panel card = BuildTunerCard(rx);
                tunerGrid.Controls.Add(card, cell.X, cell.Y);
                if (rx >= 4) card.Visible = false;
            }
            receiverGrid = tunerGrid;
        }

        private Panel BuildNav()
        {
            Panel p = new Panel { BackColor = Color.FromArgb(8, 22, 37), Padding = new Padding(10, 14, 10, 10) };
            Label brand = new Label { Text = "◉  DATV-OT", Dock = DockStyle.Top, Height = 46, ForeColor = Text, Font = new Font("Segoe UI Semibold", 14f), TextAlign = ContentAlignment.MiddleLeft };
            p.Controls.Add(brand);

            string[] items = { "▣  Receive", "☆  Presets", "▥  Spectrum", "⌕  Scan", "●  Recordings", "▣  Snapshots", "◉  Band Profiles", "○  Chat (BATC)", "🔧  External Tools", "⚙  Settings" };
            FlowLayoutPanel list = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 500, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Color.Transparent };
            foreach (string item in items)
            {
                Button b = FlatButton(item, item.Contains("Receive"));
                b.Width = 128; b.Height = 40; b.TextAlign = ContentAlignment.MiddleLeft;
                if (item.Contains("Settings")) b.Click += delegate { backend.BackendShowGeneralSettings(); };
                list.Controls.Add(b);
            }
            p.Controls.Add(list);
            list.BringToFront();
            return p;
        }

        private Panel BuildHeader()
        {
            Panel p = Card();
            Label title = new Label { Text = ModernBranding.ProductTitle, AutoSize = true, Location = new Point(16, 17), ForeColor = Text, Font = new Font("Segoe UI Semibold", 12f) };
            p.Controls.Add(title);

            sourceCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190, Height = 30, BackColor = Surface2, ForeColor = Text, FlatStyle = FlatStyle.Flat };
            p.Controls.Add(sourceCombo);
            sourceCombo.SelectedIndexChanged += delegate
            {
                RefreshPicoProbeTarget();
                // The LongMynd backend exposes exactly one TS. Do not offer a
                // fictitious Tuner B while it is selected but disconnected.
                if (!backend.BackendSourceInitialised)
                {
                    visibleTuners = SelectedSourceIsLongmynd() ? 1 : 2;
                    RefreshLayoutOptions();
                    ApplyReceiverCount();
                }
            };
            layoutCombo = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = 83, Height = 30, BackColor = Surface2,
                ForeColor = Text, FlatStyle = FlatStyle.Flat
            };
            layoutCombo.Items.Add("AUTO");
            layoutCombo.SelectedIndex = 0;
            layoutCombo.Enabled = false;
            layoutCombo.SelectedIndexChanged += delegate { ApplyReceiverCount(); };
            p.Controls.Add(layoutCombo);

            Button source = FlatButton("SOURCE SETTINGS", false); source.Width = 126; source.Height = 32;
            source.Click += delegate { if (sourceCombo.SelectedIndex >= 0) ShowSourceSettingsAndApply(sourceCombo.SelectedIndex); };
            p.Controls.Add(source);

            Button connect = FlatButton("CONNECT", true); connect.Width = 86; connect.Height = 32; connect.Click += delegate { ToggleConnection(); };
            connectButton = connect;
            // Owner-paint only this button. WinForms visual styles can otherwise
            // draw the hover fill grey despite FlatAppearance.MouseOverBackColor.
            connect.Paint += delegate(object sender, PaintEventArgs e)
            {
                if (!renderedButtonState.HasValue) return;
                ReceiverButtonState state = renderedButtonState.Value;
                Color fill = state == ReceiverButtonState.Connected ? Color.FromArgb(17, 91, 59) :
                    state == ReceiverButtonState.Ready ? Accent : Color.FromArgb(75, 84, 95);
                Color border = state == ReceiverButtonState.Connected ? Color.FromArgb(38, 140, 86) :
                    state == ReceiverButtonState.Ready ? Accent : Color.FromArgb(108, 119, 131);
                // Render the label from the very same state as the fill, never
                // from the control's potentially stale native Text property.
                string label = state == ReceiverButtonState.Connected ? "CONNECTED" :
                    state == ReceiverButtonState.Ready ? "CONNECT" :
                    state == ReceiverButtonState.Connecting ? "CONNECTING" :
                    state == ReceiverButtonState.Resetting ? "RESETTING" :
                    state == ReceiverButtonState.Offline ? "OFFLINE" : "WAITING";
                ModernRoundedStyle.PaintPill(e.Graphics, connect, fill, border, label, Color.White, connect.Font);
            };
            // An explicit recovery route if the receiver does not answer ICMP.
            ContextMenuStrip recoveryMenu = new ContextMenuStrip();
            recoveryMenu.Items.Add("Force connect (skip availability check)", null, delegate
            {
                allowManualConnect = true;
                Serilog.Log.Warning("[PICO-PROBE] Explicit manual connection requested (button remains WAITING without a probe)");
                // Manual recovery is an explicit user action; it does not falsely
                // advertise hardware availability on the normal CONNECT button.
                Connect();
            });
            connect.ContextMenuStrip = recoveryMenu;
            p.Controls.Add(connect);

            Button settings = FlatButton("MEDIA SETTINGS", false); settings.Width = 124; settings.Height = 32; settings.Click += delegate { backend.BackendShowGeneralSettings(); };
            p.Controls.Add(settings);

            Button help = FlatButton("HELP", false);
            help.Name = "ModernHelpButton";
            help.Width = 62;
            help.Height = 32;
            help.Click += delegate { OpenUserManual(); };
            p.Controls.Add(help);

            connectionPill = FlatButton("READY", false);
            connectionPill.Size = new Size(112, 30);
            connectionPill.Click += delegate { ToggleConnection(); };
            // This status control stays enabled in WAITING, so the recovery menu
            // is reachable even though the main CONNECT button is disabled.
            connectionPill.ContextMenuStrip = recoveryMenu;
            p.Controls.Add(connectionPill);

            p.Resize += delegate
            {
                int x = p.ClientSize.Width - 12;
                connectionPill.Location = new Point(x - connectionPill.Width, 13); x -= connectionPill.Width + 7;
                help.Location = new Point(x - help.Width, 12); x -= help.Width + 7;
                settings.Location = new Point(x - settings.Width, 12); x -= settings.Width + 7;
                connect.Location = new Point(x - connect.Width, 12); x -= connect.Width + 7;
                source.Location = new Point(x - source.Width, 12); x -= source.Width + 7;
                sourceCombo.Location = new Point(x - sourceCombo.Width, 14); x -= sourceCombo.Width + 7;
                layoutCombo.Location = new Point(x - layoutCombo.Width, 14);
            };
            return p;
        }

        private void OpenUserManual()
        {
            try
            {
                string localManual = System.IO.Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory, "Help",
                    "OpenTuner-User-Manual.html");
                if (System.IO.File.Exists(localManual))
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = localManual,
                        UseShellExecute = true
                    });
                    return;
                }

                // Developer builds may not include the installed manual.
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "https://github.com/makidoja/open_tuner/blob/connect-state-test/docs/OpenTuner-User-Manual.html",
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Unable to open OpenTuner user manual");
                MessageBox.Show("Unable to open the user manual. Visit github.com/makidoja/open_tuner.",
                    "DATV-OT Help", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private Panel BuildSpectrumCard()
        {
            Panel p = Card();
            Label t = new Label { Text = "BATC WIDEBAND QUICK TUNE   •   click a signal to tune", AutoSize = true, Location = new Point(14, 9), ForeColor = Text, Font = new Font("Segoe UI Semibold", 9.5f) };
            p.Controls.Add(t);
            batcSpectrumBox = new PictureBox
            {
                Location = new Point(10, 34),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                BackColor = Color.Black,
                SizeMode = PictureBoxSizeMode.Normal,
                Size = new Size(922, 275)
            };
            p.Controls.Add(batcSpectrumBox);
            // Each receiver gets an independent opt-in auto scan checkbox in
            // its own half of the BATC spectrum (above/below the RX divider).
            for (int rx = 0; rx < MaxRx; rx++)
            {
                int index = rx;
                CheckBox check = new CheckBox
                {
                    Text = "RX " + (char)('A' + rx) + " Auto Scan",
                    Checked = false,
                    AutoSize = false,
                    Size = new Size(114, 22),
                    Location = new Point(0, 0),
                    BackColor = Surface2,
                    ForeColor = Text,
                    Font = new Font("Segoe UI Semibold", 8.5f),
                    Cursor = Cursors.Hand
                };
                check.CheckedChanged += delegate
                {
                    noLockSince[index] = DateTime.MinValue;
                    spectrumMissingSince[index] = DateTime.MinValue;
                    lastAutoTune[index] = DateTime.MinValue;
                    lastAutoFrequency[index] = 0;
                };
                p.Controls.Add(check);
                check.BringToFront();
                autoScanEnabled[rx] = check;
            }

            // Both receivers can independently rotate between eligible stations.
            // Place the second checkbox in the same row as each Auto Scan option.
            for (int rx = 0; rx < MaxRx; rx++)
            {
                int index = rx;
                CheckBox rotate = new CheckBox
                {
                    Text = "Rotate 30s",
                    Checked = false,
                    AutoSize = false,
                    Size = new Size(96, 22),
                    Location = new Point(0, 0),
                    BackColor = Surface2,
                    ForeColor = Text,
                    Font = new Font("Segoe UI Semibold", 8.5f),
                    Cursor = Cursors.Hand
                };
                rotate.CheckedChanged += delegate
                {
                    rotationStartedUtc[index] = DateTime.MinValue;
                    rotationFrequencyMHz[index] = 0;
                    lastAutoFrequency[index] = 0;
                    if (rotate.Checked && autoScanEnabled[index] != null &&
                        !autoScanEnabled[index].Checked)
                        autoScanEnabled[index].Checked = true;
                    Serilog.Log.Information("QO100 RX{Receiver} 30-second rotation {Enabled}", index + 1, rotate.Checked);
                };
                p.Controls.Add(rotate);
                rotate.BringToFront();
                rotate30Seconds[rx] = rotate;
            }

            // Lay out each pair together using actual font metrics and the
            // final DPI-scaled control widths. Separate right offsets previously
            // caused the Auto Scan background to overlap Rotate on high DPI.
            Action positionScanControls = delegate
            {
                const int gap = 8;
                const int rightMargin = 18;
                for (int rx = 0; rx < MaxRx; rx++)
                {
                    CheckBox scan = autoScanEnabled[rx];
                    CheckBox rotate = rotate30Seconds[rx];
                    if (scan == null || rotate == null) continue;

                    scan.AutoSize = false;
                    rotate.AutoSize = false;
                    scan.Width = TextRenderer.MeasureText(scan.Text, scan.Font).Width + 24;
                    rotate.Width = TextRenderer.MeasureText(rotate.Text, rotate.Font).Width + 24;
                    scan.Height = rotate.Height = 22;

                    // Both controls share a single baseline and top edge.
                    int top = 36 + rx * 37;
                    int right = p.ClientSize.Width - rightMargin;
                    int scanLeft = right - scan.Width - gap - rotate.Width;
                    scan.Location = new Point(Math.Max(4, scanLeft), top);
                    rotate.Location = new Point(scan.Right + gap, top);
                }
            };

            p.Resize += delegate
            {
                batcSpectrumBox.Size = new Size(Math.Max(10, p.Width - 20), 275);
                positionScanControls();
            };
            positionScanControls();
            return p;
        }

        private Panel BuildTunerCard(int tuner)
        {
            Panel card = Card(); card.Dock = DockStyle.Fill; card.Margin = tuner % 2 == 0 ? new Padding(0,0,6,4) : new Padding(6,0,0,4); card.Padding = new Padding(10);
            receiverCards[tuner] = card;

            // Header is a real container, allowing the existing receiver
            // buttons and volume slider to move alongside the RX label.
            Panel header = new Panel
            {
                Name = "ModernReceiverHeader" + tuner,
                Dock = DockStyle.Top,
                Height = 38,
                BackColor = Surface
            };
            Label title = new Label
            {
                Name = "ModernReceiverHeaderTitle" + tuner,
                Text = "▣  RX " + (char)('A' + tuner),
                Location = new Point(4, 6),
                Size = new Size(51, 24),
                ForeColor = Text,
                Font = new Font("Segoe UI Semibold", 11f)
            };
            header.Controls.Add(title);
            int menuRx = tuner;
            title.Cursor = Cursors.Hand;
            streamTips.SetToolTip(title, "Click: what RX " + (char)('A' + tuner) + " does (receiver or stream), or choose a stream for it");
            title.MouseClick += delegate { ShowWindowMenu(menuRx, title); };
            card.Controls.Add(header);

            Panel controls = new Panel { Dock = DockStyle.Bottom, Height = 220, BackColor = Surface };
            card.Controls.Add(controls);
            receiverControls[tuner] = controls;

            videoHosts[tuner] = new Panel { Dock = DockStyle.Fill, BackColor = Color.Black };
            card.Controls.Add(videoHosts[tuner]); videoHosts[tuner].BringToFront();
            int receiverIndex = tuner;
            card.Resize += delegate { PositionReceiverVideo(receiverIndex); };

            liveFreq[tuner] = new Label { Text = "— MHz", Location = new Point(4, 6), Size = new Size(230, 38), ForeColor = Text, Font = new Font("Segoe UI Semibold", 21f), TextAlign = ContentAlignment.MiddleLeft };
            int nameRx = tuner;
            liveFreq[tuner].MouseClick += delegate { if (StreamOnly(nameRx)) OpenStreamsFor(nameRx); };
            controls.Controls.Add(liveFreq[tuner]);

            freqInputs[tuner] = new NumericUpDown { DecimalPlaces = 3, Increment = .001M, Minimum = 0, Maximum = 15000, Value = 10491.500M, Location = new Point(238, 10), Width = 120, BackColor = Surface2, ForeColor = Text };
            controls.Controls.Add(freqInputs[tuner]);
            srInputs[tuner] = new NumericUpDown { Minimum = 1, Maximum = 5000, Value = 333, Location = new Point(364, 10), Width = 82, BackColor = Surface2, ForeColor = Text };
            controls.Controls.Add(srInputs[tuner]);
            Button tune = FlatButton("TUNE", true); tune.Location = new Point(452, 7); tune.Size = new Size(76, 32); tune.Click += delegate { channelScanner.Stop(tuner, "TUNE"); Tune(tuner); };
            controls.Controls.Add(tune);

            lockLabels[tuner] = new Label { Name = "ModernReceiverLock" + tuner, Text = "NO LOCK", Location = new Point(4, 51), Size = new Size(105, 28), TextAlign = ContentAlignment.MiddleCenter, ForeColor = Muted, BackColor = Surface2, Font = new Font("Segoe UI Semibold", 9f) };
            controls.Controls.Add(lockLabels[tuner]);
            int lockTuner = tuner;
            lockLabels[tuner].Click += delegate
            {
                if (!backend.BackendIsStreamWindow(lockTuner)) return;
                backend.BackendStopStreamIn(lockTuner);
                lockLabels[lockTuner].Text = "NO LOCK";
                lockLabels[lockTuner].ForeColor = Muted;
                lockLabels[lockTuner].BackColor = Surface2;
                lockLabels[lockTuner].Cursor = Cursors.Default;
            };
            serviceLabels[tuner] = new Label { Name = "ModernReceiverService" + tuner, Text = "Waiting", Location = new Point(120, 55), Size = new Size(220, 24), ForeColor = Muted };
            controls.Controls.Add(serviceLabels[tuner]);
            merLabels[tuner] = new Label { Cursor = Cursors.Hand, Text = "MER  — dB", Location = new Point(350, 55), Size = new Size(95, 24), ForeColor = Text };
            controls.Controls.Add(merLabels[tuner]);
            merLabels[tuner].Click += delegate { ModernLastHeard.ShowWindow(this); };
            streamTips.SetToolTip(merLabels[tuner], "Click for the MER history and the Last heard list");
            marginLabels[tuner] = new Label { Text = "Margin  — dB", Location = new Point(445, 55), AutoSize = true, MinimumSize = new Size(100, 24), ForeColor = Text };
            controls.Controls.Add(marginLabels[tuner]);

            // The speaker is the mute control: click to mute / unmute. Drawn white with sound
            // waves, or red with a line through it when muted (the MUTE button is gone).
            Label volIcon = new Label { Name = "ModernReceiverSpeaker" + tuner, Text = "", Location = new Point(4, 99), Size = new Size(28, 26), ForeColor = Text, Cursor = Cursors.Hand };
            ToolTip speakerTip = new ToolTip();
            speakerTip.SetToolTip(volIcon, "Mute / unmute");
            volIcon.Paint += (s2, e2) => PaintSpeaker(e2.Graphics, volIcon.ClientRectangle, IsMuted(tuner));
            volIcon.Click += delegate { ToggleMute(tuner); };
            controls.Controls.Add(volIcon);
            volumeBars[tuner] = new TrackBar { Name = "ModernReceiverVolume" + tuner, Minimum = 0, Maximum = 100, Value = 60, TickStyle = TickStyle.None, Location = new Point(34, 96), Width = 160, Height = 30, BackColor = Surface };
            volumeBars[tuner].Scroll += delegate { savedVolume[tuner] = volumeBars[tuner].Value; backend.BackendSetVolume(tuner, volumeBars[tuner].Value); muteButtons[tuner].Text = volumeBars[tuner].Value == 0 ? "UNMUTE" : "MUTE"; };
            controls.Controls.Add(volumeBars[tuner]);
            muteButtons[tuner] = FlatButton("MUTE", false); muteButtons[tuner].Name = "ModernReceiverMute" + tuner; muteButtons[tuner].Location = new Point(200, 95); muteButtons[tuner].Size = new Size(74, 32);
            muteButtons[tuner].Click += delegate { ToggleMute(tuner); };
            // Kept (hidden) as the mute state; the speaker icon is the control now.
            muteButtons[tuner].Visible = false;
            muteButtons[tuner].VisibleChanged += (s3, e3) => { Button b = (Button)s3; if (b.Visible) b.Visible = false; };
            muteButtons[tuner].TextChanged += delegate { volIcon.Invalidate(); };
            controls.Controls.Add(muteButtons[tuner]);

            Button record = FlatButton("● RECORD", false); record.Name = "ModernReceiverRecord" + tuner; record.Location = new Point(282, 95); record.Size = new Size(88, 32); controls.Controls.Add(record);
            Button snap = FlatButton("▣ SNAPSHOT", false); snap.Name = "ModernReceiverSnapshot" + tuner; snap.Location = new Point(378, 95); snap.Size = new Size(96, 32); controls.Controls.Add(snap);
            // Stream output (the original OpenTuner's "U" button): this receiver's TS by UDP.
            Button udp = FlatButton("UDP", false); udp.Name = "ModernReceiverUdp" + tuner; udp.Location = new Point(378, 95); udp.Size = new Size(46, 32); controls.Controls.Add(udp);
            Button full = FlatButton("⛶", false); full.Name = "ModernReceiverFullscreen" + tuner; full.Location = new Point(482, 95); full.Size = new Size(46, 32); controls.Controls.Add(full);

            Label hint = new Label { Text = "Frequency and SR edit boxes are independent from live telemetry", Location = new Point(4, 142), AutoSize = true, ForeColor = Muted, Font = new Font("Segoe UI", 8.5f) };
            controls.Controls.Add(hint);
            return card;
        }

        private Panel BuildRightPanel()
        {
            Panel p = Card(); p.Padding = new Padding(12);
            Label title = new Label { Text = "PRESETS", Dock = DockStyle.Top, Height = 32, ForeColor = Text, Font = new Font("Segoe UI Semibold", 10f) };
            p.Controls.Add(title);
            presetList = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Color.Transparent, Padding = new Padding(0,8,0,0) };
            p.Controls.Add(presetList); presetList.BringToFront();
            Button manage = FlatButton("+  MANAGE PRESETS", true); manage.Dock = DockStyle.Bottom; manage.Height = 38; manage.Click += delegate { backend.BackendManagePresets(); LoadPresets(); };
            p.Controls.Add(manage);
            return p;
        }

        private Panel BuildFooter()
        {
            Panel p = new Panel { BackColor = Color.FromArgb(9, 24, 39) };
            Label l = new Label { Dock = DockStyle.Fill, Text = "●  DATV-OT   •   BATC Wideband Quick Tune   •   DATV-OT by M0CKE, based on OpenTuner by ZR6TG", ForeColor = Muted, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(10,0,0,0) };
            p.Controls.Add(l); return p;
        }

        private void LoadSources()
        {
            sourceCombo.Items.Clear();
            foreach (string s in backend.BackendSourceNames()) sourceCombo.Items.Add(s);
            int idx = backend.BackendSelectedSourceIndex;
            if (idx < 0 || idx >= sourceCombo.Items.Count) idx = 0;
            if (sourceCombo.Items.Count > 0) sourceCombo.SelectedIndex = idx;
            Serilog.Log.Information("[CONNECT-DIAG] Source list loaded: UI index={UiIndex}, backend index={BackendIndex}, source={Name}, options={Options}",
                sourceCombo.SelectedIndex, backend.BackendSelectedSourceIndex, sourceCombo.SelectedItem,
                string.Join(", ", sourceCombo.Items.Cast<object>().Select(x => x.ToString())));
        }

        private void LoadPresets()
        {
            presetList.Controls.Clear();
            foreach (StoredFrequency p in backend.BackendPresets().Take(18))
            {
                StoredFrequency preset = p;
                Button b = FlatButton("★  " + preset.Name + "   " + (preset.Frequency / 1000M).ToString("0.000") + " MHz   " + preset.SymbolRate + " kS", false);
                b.Width = 238; b.Height = 42; b.TextAlign = ContentAlignment.MiddleLeft;
                b.Click += delegate { freqInputs[0].Value = Clamp(freqInputs[0], preset.Frequency / 1000M); srInputs[0].Value = Clamp(srInputs[0], preset.SymbolRate); Tune(0); };
                presetList.Controls.Add(b);
            }
            if (presetList.Controls.Count == 0) presetList.Controls.Add(new Label { Text = "No presets saved yet", AutoSize = true, ForeColor = Muted, Margin = new Padding(4,8,0,0) });
        }

        private decimal Clamp(NumericUpDown n, decimal value) { return Math.Min(n.Maximum, Math.Max(n.Minimum, value)); }

        private bool switchingConnection;

        private void ToggleConnection()
        {
            Serilog.Log.Information("[CONNECT-DIAG] Click: switching={Switching}, reset={Reset}, selected={Index}, source={Source}, initialised={Initialised}, buttonEnabled={Enabled}", switchingConnection, picoResetPending, sourceCombo.SelectedIndex, sourceCombo.SelectedItem, backend.BackendSourceInitialised, connectButton != null && connectButton.Enabled);
            RefreshConnectionState();
            if (!backend.BackendSourceInitialised && !connectButtonAllowed) { Serilog.Log.Information("[CONNECT-DIAG] Ignored click while waiting for hardware; state={State}", renderedButtonState); return; }
            if (switchingConnection || picoResetPending) { Serilog.Log.Warning("[CONNECT-DIAG] Click ignored: switching={Switching}, reset={Reset}", switchingConnection, picoResetPending); return; }
            switchingConnection = true;
            try
            {
                if (backend.BackendSourceInitialised)
                {
                    // No PicoTuner RESET on disconnect: in WinterHill mode a reset also resets
                    // the unit's control port (base port), so the next connect couldn't reach it.
                    // RESET stays available from the PicoTuner tools.
                    bool resetPico = false;
                    if (resetPico) picoResetPending = true;
                    connectionPill.Text = "DISCONNECTING";
                    connectionPill.Enabled = false;
                    if (connectButton != null) connectButton.Enabled = false;
                    Serilog.Log.Information("[CONNECT-DIAG] Disconnect requested; resetPico={ResetPico}", resetPico);
                    bool resetOk = backend.BackendDisconnectSource(resetPico);
                    Serilog.Log.Information("[CONNECT-DIAG] Disconnect returned={Result}", resetOk);
                    connectRequested = false;
                    audioInitialised = false;
                    ReleaseAdoptedVideoControls();
                    visibleTuners = SelectedSourceIsLongmynd() ? 1 : 2;
                    RefreshLayoutOptions();
                    ApplyReceiverCount();
                    for (int i = 0; i < 2; i++)
                    {
                        lastData[i] = null;
                        lastSignalStatus[i] = DateTime.MinValue;
                        noLockSince[i] = DateTime.MinValue;
                        spectrumMissingSince[i] = DateTime.MinValue;
                    }
                    if (resetPico) WaitForPicoReturn();
                    if (!resetOk)
                        MessageBox.Show("Disconnected locally, but the PicoTuner RESET could not be confirmed. Check the device address and connection.", "DATV-OT", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                else Connect();
            }
            finally
            {
                switchingConnection = false;
                connectionPill.Enabled = !picoResetPending;
                if (connectButton != null) connectButton.Enabled = !picoResetPending;
                RefreshConnectionState();
            }
        }

        // A fresh network response is needed after reset. Do not bind UDP 9997:
        // the proven PicoTuner backend already uses that port during connection.
        private void WaitForPicoReturn()
        {
            System.Threading.Interlocked.Increment(ref picoResetGeneration);
            picoResetAt = DateTime.UtcNow;
            picoProbeAvailable = false;
            picoProbeConsecutiveFailures = 0;
            picoProbeConsecutiveSuccesses = 0;
            allowManualConnect = false;
            Serilog.Log.Information("[PICO-PROBE] Reset started; waiting for new device response");
        }

        /// <summary>
        /// Source settings dialog, then use what was changed straight away: the CONNECT
        /// check follows the new address / interface (it used to keep the old one until
        /// OpenTuner was restarted), and a running receiver offers to reconnect with them.
        /// </summary>
        /// <summary>STREAMS with nothing connected: switch to the Network streams source and connect it, so
        /// PLAY in the stream window plays at once (it used to mean: choose, close, CONNECT, choose again).
        /// Null when connected; otherwise why not.</summary>
        internal string ConnectNetworkStreams()
        {
            if (backend.BackendSourceInitialised)
                return "A receiver is connected. To watch a stream beside it, choose \"Stream windows beside the receivers\" and press CONNECT again (disconnect, connect); or disconnect it to watch streams only.";
            if (switchingConnection || picoResetPending) return "Busy connecting: try again in a moment.";
            int idx = -1;
            for (int i = 0; i < sourceCombo.Items.Count; i++)
                if (sourceCombo.Items[i].ToString().StartsWith("Network streams", StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
            if (idx < 0) return "The Network streams source is not available.";
            Serilog.Log.Information("Streams: PLAY with nothing connected, connecting Network streams");
            if (sourceCombo.SelectedIndex != idx) sourceCombo.SelectedIndex = idx;
            ToggleConnection();
            return backend.BackendSourceInitialised ? null : "The stream player could not start: see the log.";
        }

        /// <summary>SOURCE SETTINGS menu: another WinterHill receiver type (PicoTuner / Winter Hill / SDR),
        /// each with its own saved address and port. A connected receiver is disconnected first.</summary>
        /// <summary>SOURCE SETTINGS ▼ → SDR on this PC: the WinterHill source with its SDR type, and its settings.</summary>
        internal void SelectSdrSource()
        {
            int idx = -1;
            string[] names = backend.BackendSourceNames();
            for (int i = 0; i < names.Length; i++)
                if (names[i].IndexOf("WinterHill", StringComparison.OrdinalIgnoreCase) >= 0) { idx = i; break; }
            if (idx < 0) return;
            var current = backend.BackendSelectedSource as opentuner.MediaSources.WinterHill.WinterHillSource;
            bool already = backend.BackendSelectedSourceIndex == idx && current != null && current.SelectedInterface == 4;
            if (backend.BackendSourceInitialised && !already)
            {
                ToggleConnection();
                if (backend.BackendSourceInitialised) return;   // still connected: leave it
            }
            backend.BackendSelectedSourceIndex = idx;
            if (idx < sourceCombo.Items.Count) sourceCombo.SelectedIndex = idx;
            var wh = backend.BackendSelectedSource as opentuner.MediaSources.WinterHill.WinterHillSource;
            if (wh != null && wh.SelectedInterface != 4) wh.QuickSwitchInterface(4);
            Serilog.Log.Information("Source: SDR on this PC");
            RefreshPicoProbeTarget();
            RefreshConnectionState();
            ShowSourceSettingsAndApply(idx);
        }

        internal void QuickSwitchWinterHill(byte iface)
        {
            var wh = backend.BackendSelectedSource as opentuner.MediaSources.WinterHill.WinterHillSource;
            if (wh == null || wh.SelectedInterface == iface) return;
            if (backend.BackendSourceInitialised)
            {
                ToggleConnection();
                if (backend.BackendSourceInitialised) return;   // still connected: leave it
            }
            wh.QuickSwitchInterface(iface);
            RefreshPicoProbeTarget();
            RefreshConnectionState();
        }

        internal void ShowSourceSettingsAndApply(int index)
        {
            string before = SettingsSnapshot();
            backend.BackendShowSourceSettings(index);
            bool changed = !string.Equals(before, SettingsSnapshot(), StringComparison.Ordinal);
            Serilog.Log.Information("[SETTINGS] Source settings closed; changed={Changed}", changed);

            RefreshPicoProbeTarget();
            if (!changed) { RefreshConnectionState(); return; }

            // A reset PicoTuner is no longer awaited if the interface was changed away from it.
            if (picoResetPending && string.IsNullOrWhiteSpace(picoProbeHost))
            {
                picoResetPending = false;
                Serilog.Log.Information("[SETTINGS] PicoTuner reset wait cancelled: interface changed");
            }
            // The new target is probed straight away (RefreshPicoProbeTarget): CONNECT
            // lights within a few seconds when the receiver answers.

            if (backend.BackendSourceInitialised && !switchingConnection)
            {
                DialogResult answer = MessageBox.Show(
                    "The new settings are used when the receiver connects.\n\nDisconnect now, so you can CONNECT with them?",
                    "DATV-OT", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer == DialogResult.Yes) ToggleConnection();
            }
            RefreshConnectionState();
        }

        private static string SettingsSnapshot()
        {
            try
            {
                string dir = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings");
                if (!System.IO.Directory.Exists(dir)) return "";
                var sb = new System.Text.StringBuilder();
                foreach (string f in System.IO.Directory.GetFiles(dir, "*.json").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    // What the stream windows play and the cached BATC list change without needing a reconnect.
                    string name = System.IO.Path.GetFileName(f);
                    if (name.Equals("networkstream_settings.json", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("batc_stream_list.json", StringComparison.OrdinalIgnoreCase)) continue;
                    sb.Append(f).Append('\n').Append(System.IO.File.ReadAllText(f)).Append('\n');
                }
                return sb.ToString();
            }
            catch { return Guid.NewGuid().ToString(); }   // can't tell: treat as changed
        }

        private void RefreshPicoProbeTarget()
        {
            string newHost = null;
            try
            {
                if (sourceCombo != null && sourceCombo.SelectedItem != null &&
                    sourceCombo.SelectedItem.ToString().IndexOf("WinterHill", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    var settings = new SettingsManager<WinterHillSettings>("winterhill_settings")
                        .LoadSettings(new WinterHillSettings());
                    // Interface 0 asks at connection time which hardware to use.
                    // Keep probing the configured Ethernet target even before
                    // that choice, rather than presenting false CONNECT.
                    if (settings.DefaultInterface == 2 || settings.DefaultInterface == 3 || settings.DefaultInterface == 0)
                        newHost = settings.WinterHillUdpHost;
                    else if (settings.DefaultInterface == 4)
                        newHost = "127.0.0.1";   // SDR on this PC: DATV-OT starts it at CONNECT
                }
            }
            catch (Exception ex) { Serilog.Log.Warning(ex, "[PICO-PROBE] Unable to load target"); }
            if (string.Equals(newHost, picoProbeHost, StringComparison.OrdinalIgnoreCase)) return;
            picoProbeHost = newHost;
            picoProbeAvailable = false;
            picoProbeConsecutiveSuccesses = 0;
            picoProbeConsecutiveFailures = 0;
            allowManualConnect = false;
            System.Threading.Interlocked.Increment(ref picoProbeGeneration);
            Serilog.Log.Information("[PICO-PROBE] Target changed to {Host}", newHost ?? "(non-Pico source)");
            UpdatePicoProbe();
        }

        private void UpdatePicoProbe()
        {
            if (string.IsNullOrWhiteSpace(picoProbeHost)) return;
            // A failed dispatcher callback must not permanently stop discovery.
            if (picoProbeActive && (DateTime.UtcNow - picoProbeStarted).TotalSeconds > 5)
            {
                Serilog.Log.Warning("[PICO-PROBE] In-flight probe timed out; restarting discovery");
                picoProbeActive = false;
                System.Threading.Interlocked.Increment(ref picoProbeGeneration);
            }
            if (picoProbeActive || (DateTime.UtcNow - picoLastProbe).TotalMilliseconds < 1800) return;
            picoLastProbe = DateTime.UtcNow;
            Serilog.Log.Information("[PICO-PROBE] Starting probe host={Host}", picoProbeHost);
            picoProbeStarted = picoLastProbe;
            picoProbeActive = true;
            string host = picoProbeHost;
            int generation = picoProbeGeneration;
            Task.Run(delegate
            {
                bool responded = false;
                IPStatus resultStatus = IPStatus.Unknown;
                try
                {
                    using (Ping ping = new Ping())
                    {
                        PingReply reply = ping.Send(host, 1200);
                        resultStatus = reply == null ? IPStatus.Unknown : reply.Status;
                        responded = resultStatus == IPStatus.Success;
                    }
                }
                catch (Exception ex) { Serilog.Log.Debug(ex, "[PICO-PROBE] Probe failed"); }
                if (IsDisposed || !IsHandleCreated) { picoProbeActive = false; return; }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        picoProbeActive = false;
                        if (IsDisposed || generation != picoProbeGeneration ||
                            !string.Equals(host, picoProbeHost, StringComparison.OrdinalIgnoreCase)) return;
                        if (picoProbeAvailable != responded ||
                            (DateTime.UtcNow - picoProbeLastReport).TotalSeconds > 15)
                        {
                            picoProbeLastReport = DateTime.UtcNow;
                            Serilog.Log.Information("[PICO-PROBE] host={Host} response={Status} available={Available} reset={Reset}", host, resultStatus, responded, picoResetPending);
                        }
                        // ICMP can drop sporadically during PicoTuner reset/recovery.
                        // Treat one successful probe as online, but require multiple
                        // failures before removing a previously confirmed connection.
                        if (responded)
                        {
                            picoProbeConsecutiveFailures = 0;
                            picoProbeConsecutiveSuccesses++;
                            // Avoid a transient successful ping briefly lighting CONNECT
                            // when the unit is otherwise consistently unavailable.
                            if (picoProbeConsecutiveSuccesses >= 2)
                                picoProbeAvailable = true;
                        }
                        else
                        {
                            picoProbeConsecutiveSuccesses = 0;
                            picoProbeConsecutiveFailures++;
                            if (picoProbeConsecutiveFailures >= 3)
                                picoProbeAvailable = false;
                        }
                        if (picoResetPending && responded &&
                            (DateTime.UtcNow - picoResetAt).TotalSeconds >= 3)
                        {
                            picoResetPending = false;
                            Serilog.Log.Information("[PICO-PROBE] Reset recovery confirmed via network response");
                        }
                        RefreshConnectionState();
                    });
                }
                catch (InvalidOperationException) { picoProbeActive = false; }
            });
        }

        private readonly bool[] tuneBoxSynced = new bool[MaxRx];

        private void Connect()
        {
            for (int i = 0; i < MaxRx; i++) { tuneBoxSynced[i] = false; scanStartDone[i] = false; }
            scanConnectAt = DateTime.UtcNow;
            if (picoResetPending) { Serilog.Log.Warning("[CONNECT-DIAG] Connect ignored: reset pending"); return; }
            if (sourceCombo.SelectedIndex < 0) { Serilog.Log.Warning("[CONNECT-DIAG] Connect ignored: no source selected"); return; }
            Serilog.Log.Information("[CONNECT-DIAG] Connecting source={Index} name={Name}", sourceCombo.SelectedIndex, sourceCombo.SelectedItem);
            connectRequested = true; connectionPill.Text = "CONNECTING";

            // Give the backend the final visible video destinations before it creates
            // the media players. This avoids native renderer HWND re-parenting.
            backend.BackendSetVideoHosts(videoHosts.Cast<Control>().ToArray());
            bool ok = backend.BackendConnectSource(sourceCombo.SelectedIndex);
            Serilog.Log.Information("[CONNECT-DIAG] BackendConnectSource result={Result}, initialised={Initialised}, transport={Transport}", ok, backend.BackendSourceInitialised, backend.BackendTransportConnected);
            if (!ok) { connectRequested = false; connectionPill.Text = "ERROR"; return; }
            visibleTuners = Math.Max(1, Math.Min(MaxRx, backend.BackendTunerCount));
            RefreshLayoutOptions();
            ApplyReceiverCount();
            if (!audioInitialised)
            {
                for (int i = 0; i < visibleTuners; i++) RestoreStartupAudio(i);
                audioInitialised = true;
            }
        }

        private bool IsMuted(int tuner)
        {
            return muteButtons[tuner] != null && muteButtons[tuner].Text == "UNMUTE";
        }

        /// <summary>The receiver the keyboard shortcuts used last (when the mouse is not over a video).</summary>
        internal int LastShortcutTuner = 0;

        internal void ShortcutVolume(int tuner, int step) { WheelVolume(tuner, step); }

        /// <summary>C: BATC Chat open / hidden.</summary>
        internal void ShortcutToggleChat() { backend.BackendToggleBatcChat(); }

        /// <summary>Q: the QO-100 spectrum on / off (as its toolbar button).</summary>
        internal void ShortcutToggleSpectrum()
        {
            Control[] found = Controls.Find("ModernQo100Check", true);
            CheckBox qo100 = found.Length > 0 ? found[0] as CheckBox : null;
            if (qo100 != null) qo100.Checked = !qo100.Checked;
        }

        /// <summary>R: tune the receiver again to what its tune box says (a lost lock, an LNB drift).</summary>
        internal void ShortcutRetune(int tuner)
        {
            if (tuner < 0 || tuner >= MaxRx) return;
            LastShortcutTuner = tuner;
            Tune(tuner);
        }

        internal void ShortcutToggleMute(int tuner)
        {
            if (tuner < 0 || tuner >= muteButtons.Length || muteButtons[tuner] == null) return;
            LastShortcutTuner = tuner;
            ToggleMute(tuner);
            backend.BackendShowVolumeOverlay(tuner, volumeBars[tuner].Value);
        }

        /// <summary>Media-player keys in the main window: M mute, F all receivers full screen,
        /// C BATC Chat, Q QO-100 spectrum, Up/Down volume. Typing in a text box, list or number box keeps its keys.</summary>
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.M || keyData == Keys.F || keyData == Keys.C || keyData == Keys.Q ||
                keyData == Keys.Up || keyData == Keys.Down ||
                keyData == Keys.B || keyData == Keys.R || keyData == Keys.U || keyData == Keys.S || keyData == (Keys.Shift | Keys.R))
            {
                Control focus = ActiveControl;
                while (focus is ContainerControl cc && cc.ActiveControl != null) focus = cc.ActiveControl;
                bool typing = focus is TextBoxBase || focus is NumericUpDown || focus is ListView || focus is ListBox ||
                              focus is TrackBar || (focus is ComboBox cb && (keyData == Keys.Up || keyData == Keys.Down || cb.DropDownStyle != ComboBoxStyle.DropDownList));
                if (!typing && ModernFullscreenSupport.HandleShortcut(this, keyData, -1)) return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        /// <summary>Mouse wheel over a receiver's video: a volume step that moves the slider too.</summary>
        private void WheelVolume(int tuner, int step)
        {
            if (tuner < 0 || tuner >= volumeBars.Length || volumeBars[tuner] == null) return;
            LastShortcutTuner = tuner;
            int v = Math.Max(0, Math.Min(100, volumeBars[tuner].Value + step));
            if (v > 0) savedVolume[tuner] = v;
            backend.BackendSetVolume(tuner, v);
            volumeBars[tuner].Value = v;
            muteButtons[tuner].Text = v == 0 ? "UNMUTE" : "MUTE";
            backend.BackendShowVolumeOverlay(tuner, v);
        }

        private void ToggleMute(int tuner)
        {
            int current = backend.BackendGetVolume(tuner);
            if (current > 0) { savedVolume[tuner] = current; backend.BackendSetVolume(tuner, 0); volumeBars[tuner].Value = 0; muteButtons[tuner].Text = "UNMUTE"; }
            else { int v = Math.Max(20, savedVolume[tuner]); backend.BackendSetVolume(tuner, v); volumeBars[tuner].Value = v; muteButtons[tuner].Text = "MUTE"; }
        }

        private static readonly Color MutedRed = Color.FromArgb(235, 64, 64);

        /// <summary>Speaker glyph: white with sound waves, or red with a line through it when muted.</summary>
        internal static void PaintSpeaker(Graphics g, Rectangle r, bool muted)
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            float s = Math.Min(r.Width, r.Height) * 0.72f;
            float x = r.Left + (r.Width - s) / 2f, y = r.Top + (r.Height - s) / 2f;
            Color colour = muted ? MutedRed : Color.FromArgb(232, 240, 248);
            using (SolidBrush brush = new SolidBrush(colour))
            {
                // box + cone
                PointF[] body =
                {
                    new PointF(x + s * 0.06f, y + s * 0.36f), new PointF(x + s * 0.26f, y + s * 0.36f),
                    new PointF(x + s * 0.52f, y + s * 0.12f), new PointF(x + s * 0.52f, y + s * 0.88f),
                    new PointF(x + s * 0.26f, y + s * 0.64f), new PointF(x + s * 0.06f, y + s * 0.64f)
                };
                g.FillPolygon(brush, body);
            }
            using (Pen pen = new Pen(colour, Math.Max(1.6f, s * 0.08f)))
            {
                pen.StartCap = pen.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                if (muted)
                {
                    // line through the speaker
                    g.DrawLine(pen, x + s * 0.02f, y + s * 0.96f, x + s * 0.98f, y + s * 0.04f);
                }
                else
                {
                    g.DrawArc(pen, x + s * 0.40f, y + s * 0.30f, s * 0.30f, s * 0.40f, -55, 110);
                    g.DrawArc(pen, x + s * 0.34f, y + s * 0.14f, s * 0.56f, s * 0.72f, -55, 110);
                }
            }
        }

        // Start a receiver muted or at its remembered volume: "Remember mute and
        // volume" restores how it was left; otherwise "Mute at Startup" decides.
        private void RestoreStartupAudio(int i)
        {
            int v = backend.BackendRememberedVolume(i);
            bool mute = backend.BackendRememberAudio ? backend.BackendRememberedMuted(i) : backend.BackendMuteAtStartup;
            backend.BackendSetVolume(i, mute ? 0 : v);
            volumeBars[i].Value = mute ? 0 : Math.Max(0, Math.Min(100, v));
            savedVolume[i] = v;
            muteButtons[i].Text = mute ? "UNMUTE" : "MUTE";
        }

        private bool SelectedSourceIsLongmynd()
        {
            return sourceCombo != null && sourceCombo.SelectedItem != null &&
                sourceCombo.SelectedItem.ToString().IndexOf(
                    "Longmynd", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void RefreshLayoutOptions()
        {
            if (layoutCombo == null) return;
            // Only advertise layouts which the currently connected backend
            // can genuinely provide; never create fictional RX channels.
            int count = backend.BackendSourceInitialised ? visibleTuners :
                (SelectedSourceIsLongmynd() ? 1 : 0);
            layoutCombo.BeginUpdate();
            try
            {
                layoutCombo.Items.Clear();
                layoutCombo.Items.Add("AUTO");
                if (count == 1) layoutCombo.Items.Add("1 RX");
                if (count >= 2) layoutCombo.Items.Add("2 RX");
                if (count >= 4) layoutCombo.Items.Add("4 RX");
                if (count > 4) layoutCombo.Items.Add(count + " RX");
                layoutCombo.SelectedIndex = 0;
                layoutCombo.Enabled = count > 0;
            }
            finally { layoutCombo.EndUpdate(); }
        }

        // Smallest window for the receivers on screen. The top bar compacts in stages
        // and the receiver headers and tuning boxes have narrow layouts, so one
        // receiver (e.g. Longmynd) can use a much smaller window than four.
        internal static Size MinimumSizeFor(int receivers)
        {
            if (receivers <= 1) return new Size(960, 660);
            if (receivers == 2) return new Size(1240, 720);
            return new Size(1380, 760);
        }

        // Receivers actually displayed (ApplyReceiverCount), e.g. 1 for Longmynd.
        private int displayedReceivers = 2;

        internal void UpdateMinimumSize()
        {
            Size minimum = MinimumSizeFor(displayedReceivers);
            if (MinimumSize != minimum) MinimumSize = minimum;
        }

        // ---- screenshot mode (CI): force a receiver count and allow a window bigger than the screen
        internal int ScreenshotReceivers;
        internal bool AllowOversize;

        internal void RefreshReceiverLayoutForScreenshot()
        {
            if (ScreenshotReceivers > 0) visibleTuners = Math.Max(visibleTuners, ScreenshotReceivers);
            ApplyReceiverCount();
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            const int WM_GETMINMAXINFO = 0x0024;
            if (AllowOversize && m.Msg == WM_GETMINMAXINFO)
            {
                // MINMAXINFO: ptMaxSize at offset 8, ptMaxTrackSize at offset 24 (POINT = 2 x int).
                System.Runtime.InteropServices.Marshal.WriteInt32(m.LParam, 8, 4000);
                System.Runtime.InteropServices.Marshal.WriteInt32(m.LParam, 12, 3000);
                System.Runtime.InteropServices.Marshal.WriteInt32(m.LParam, 24, 4000);
                System.Runtime.InteropServices.Marshal.WriteInt32(m.LParam, 28, 3000);
            }
        }

        private void ApplyReceiverCount()
        {
            // The hardware backend is authoritative after connection, but
            // source selection must also apply its single-RX constraint.
            int displayed = SelectedSourceIsLongmynd() ? 1 : visibleTuners;
            if (ScreenshotReceivers > 0) displayed = ScreenshotReceivers;
            if (layoutCombo != null && layoutCombo.Enabled)
            {
                string selection = layoutCombo.SelectedItem as string;
                if (selection == "1 RX") displayed = Math.Min(1, visibleTuners);
                else if (selection == "2 RX") displayed = Math.Min(2, visibleTuners);
                else if (selection == "4 RX") displayed = Math.Min(4, visibleTuners);
                else if (selection != null && selection.EndsWith(" RX") && selection != "AUTO")
                { int n; if (int.TryParse(selection.Split(' ')[0], out n)) displayed = Math.Min(n, visibleTuners); }
            }
            bool dual = displayed > 1;
            bool four = displayed > 2;
            bool tiles = displayed > 4;     // 5-8 receivers: video tiles, 4 to a row, no tuning panels
            if (receiverGrid != null)
            {
                receiverGrid.SuspendLayout();
                for (int i = 0; i < receiverCards.Length; i++)
                {
                    if (receiverCards[i] == null) continue;
                    Point cell = CellFor(i, displayed);
                    receiverGrid.SetCellPosition(receiverCards[i], new TableLayoutPanelCellPosition(cell.X, cell.Y));
                    receiverCards[i].Visible = i < displayed;
                    receiverCards[i].Margin = tiles ? new Padding(2, 0, 2, 4) : i % 2 == 0 ? new Padding(0, 0, 6, 4) : new Padding(6, 0, 0, 4);
                    receiverCards[i].Padding = tiles ? new Padding(4) : new Padding(10);
                }
                receiverGrid.ColumnStyles[0].Width = tiles ? 25f : dual ? 50f : 100f;
                receiverGrid.ColumnStyles[1].Width = tiles ? 25f : dual ? 50f : 0f;
                receiverGrid.ColumnStyles[2].Width = tiles ? 25f : 0f;
                receiverGrid.ColumnStyles[3].Width = tiles ? 25f : 0f;
                receiverGrid.RowStyles[0].Height = four ? 50f : 100f;
                receiverGrid.RowStyles[1].Height = four ? 50f : 0f;
                receiverGrid.ResumeLayout(true);
            }
            TileMode = tiles;
            if (spectrumCardPanel != null) spectrumCardPanel.Height = tiles ? 236 : four ? 200 : 319;
            for (int i = 0; i < receiverControls.Length; i++)
            {
                if (receiverControls[i] == null) continue;
                receiverControls[i].Visible = !tiles && !InfoHidden(i);
                if (!tiles) ApplyCompactReceiverLayout(i, four);
                else PositionReceiverVideo(i);
            }
            if (activeQuickTuneSpectrum != null)
                activeQuickTuneSpectrum.SetReceiverCount(displayed);
            for (int rx = 0; rx < MaxRx; rx++)
            {
                bool show = rx < displayed;
                if (autoScanEnabled[rx] != null) autoScanEnabled[rx].Visible = show;
                if (rotate30Seconds[rx] != null) rotate30Seconds[rx].Visible = show;
                if (autoScanStatusLabels[rx] != null) autoScanStatusLabels[rx].Visible = show;
                if (!show && autoScanEnabled[rx] != null && autoScanEnabled[rx].Checked)
                    autoScanEnabled[rx].Checked = false;
            }
            displayedReceivers = displayed;
            UpdateMinimumSize();
            ModernReceiverBottomLayoutPass.Relayout(this);
            // The modern spectrum pass owns additional RX-colour indicators.
            ModernBatcSpectrumPass.SetReceiverIndicatorVisibility(displayed);
        }

        /// <summary>5-8 receivers on screen: tiles (video and a one-line header, tuning from the spectrum).</summary>
        internal bool TileMode { get; private set; }

        /// <summary>With tiles: the receiver whose details the top panel's tabs show (click a tile's header),
        /// and the tab (-1 the spectrum, 0 SIGNAL: Tuner Data + meters, 1 INFO: Current + TS Info + PIDs).</summary>
        internal int DetailsTuner;
        internal int DetailsPage = -1;

        /// <summary>The station a receiver is showing (its callsign), or "" while waiting.</summary>
        internal string ServiceName(int rx)
        {
            if (rx < 0 || rx >= MaxRx || serviceLabels[rx] == null) return "";
            string t = serviceLabels[rx].Text ?? "";
            return t == "Waiting" ? "" : t;
        }

        // ---- Tiles: audio follows the picked receiver (a latch on the top panel, remembered).
        private bool? audioFollowsPick;
        internal bool AudioFollowsPick
        {
            get
            {
                if (audioFollowsPick == null)
                {
                    try { audioFollowsPick = new SettingsManager<AudioFollowsSettings>("audio_follows").LoadSettings(new AudioFollowsSettings()).follows; }
                    catch { audioFollowsPick = true; }
                }
                return audioFollowsPick.Value;
            }
            set
            {
                audioFollowsPick = value;
                try { new SettingsManager<AudioFollowsSettings>("audio_follows").SaveSettings(new AudioFollowsSettings { follows = value }); } catch { }
                if (value && TileMode) GiveSoundTo(DetailsTuner);
            }
        }

        /// <summary>The picked receiver gets the sound (its own volume back), the others mute.</summary>
        private void GiveSoundTo(int tuner)
        {
            for (int i = 0; i < ModernReceiverCount && i < MaxRx; i++)
            {
                if (volumeBars[i] == null || muteButtons[i] == null) continue;
                int current = backend.BackendGetVolume(i);
                if (i == tuner)
                {
                    if (current == 0) { int v = Math.Max(20, savedVolume[i]); backend.BackendSetVolume(i, v); volumeBars[i].Value = v; muteButtons[i].Text = "MUTE"; }
                }
                else if (current > 0)
                {
                    savedVolume[i] = current; backend.BackendSetVolume(i, 0); volumeBars[i].Value = 0; muteButtons[i].Text = "UNMUTE";
                }
            }
            Serilog.Log.Information("Audio follows the picked receiver: RX {Rx}", (char)('A' + tuner));
        }

        // ---- 1-4 receivers: hide a receiver's info panel (tabs and tune box) for a bigger picture,
        //      each receiver on its own (INFO in its header), remembered.
        private bool[] infoHidden;

        internal bool InfoHidden(int rx)
        {
            if (infoHidden == null)
            {
                try { infoHidden = new SettingsManager<InfoHiddenSettings>("info_hidden").LoadSettings(new InfoHiddenSettings()).hidden; } catch { }
                if (infoHidden == null || infoHidden.Length < MaxRx)
                {
                    var fresh = new bool[MaxRx];
                    if (infoHidden != null) Array.Copy(infoHidden, fresh, Math.Min(infoHidden.Length, fresh.Length));
                    infoHidden = fresh;
                }
            }
            return rx >= 0 && rx < infoHidden.Length && infoHidden[rx];
        }

        /// <summary>The window plays a network stream (Network streams connected, or a stream window
        /// beside the receivers): the tuning panel means nothing there, so the picture takes its place.</summary>
        internal bool StreamOnly(int rx)
        {
            if (opentuner.MediaSources.Network.StreamMix.Active) return opentuner.MediaSources.Network.StreamMix.IsStreamWindow(rx);
            return backend.BackendSourceInitialised && backend.BackendSelectedSource is opentuner.MediaSources.Network.NetworkStreamSource;
        }

        /// <summary>The window the stream browser plays in: the one last picked (its letter, its stream
        /// name, or the tile selected), so it isn't set back to RX A each time.</summary>
        internal int StreamTarget = -1;

        /// <summary>Stream windows hide the tune box even before any status arrives (idle windows had it).</summary>
        internal void RefreshStreamTuneBoxes()
        {
            for (int i = 0; i < MaxRx; i++)
            {
                if (StreamOnly(i)) TuneBoxForStream(i, true);
                else if (!backend.BackendSourceInitialised) TuneBoxForStream(i, false);   // disconnected: back for tuning
            }
        }

        internal void OpenStreamsFor(int rx)
        {
            if (rx >= 0 && rx < MaxRx) StreamTarget = rx;
            backend.BackendOpenStreams(this);
        }

        /// <summary>The window to give the stream browser: the last picked, else the selected tile, else the first stream window.</summary>
        internal int StreamBrowserWindow()
        {
            if (StreamTarget >= 0) return StreamTarget;
            if (TileMode && DetailsTuner >= 0) return DetailsTuner;
            for (int i = 0; i < MaxRx; i++) if (StreamOnly(i)) return i;
            return 0;
        }

        /// <summary>Click on a window's letter: choose what it does.</summary>
        private void ShowWindowMenu(int rx, Control anchor)
        {
            StreamTarget = rx;
            char l = (char)('A' + rx);
            bool connected = backend.BackendSourceInitialised;
            bool stream = StreamOnly(rx);
            bool netSource = connected && backend.BackendSelectedSource is opentuner.MediaSources.Network.NetworkStreamSource;
            bool canBeReceiver = connected && !netSource && backend.BackendStreamWindowIsReceiver(rx);
            var menu = new ContextMenuStrip { Font = new Font("Segoe UI", 9.5f) };
            opentuner.Utilities.DarkMenuRenderer.Apply(menu);
            menu.ShowImageMargin = true;   // room for the tick on Receiver / Stream
            menu.Items.Add("Choose a stream for RX " + l + "…", null, delegate { OpenStreamsFor(rx); });
            menu.Items.Add(new ToolStripSeparator());
            var asReceiver = new ToolStripMenuItem(netSource ? "Receiver (connect a receiver, not Network streams)"
                : !connected ? "Receiver (connect first)" : stream && !canBeReceiver ? "Receiver (no receiver for RX " + l + ")" : "Receiver (live off air)")
            { Checked = connected && !stream, Enabled = stream && canBeReceiver };
            asReceiver.Click += delegate { backend.BackendStopStreamIn(rx); };
            var asStream = new ToolStripMenuItem("Stream") { Checked = stream, Enabled = !stream };
            asStream.Click += delegate { OpenStreamsFor(rx); };
            menu.Items.Add(asReceiver); menu.Items.Add(asStream);
            if (stream && backend.BackendIsStreamWindow(rx))
                menu.Items.Add("Stop the stream in RX " + l, null, delegate { backend.BackendStopStreamIn(rx); });
            menu.Closed += delegate { BeginInvoke((MethodInvoker)delegate { menu.Dispose(); }); };
            menu.Show(anchor, new Point(0, anchor.Height));
        }

        internal void ToggleInfo(int rx)
        {
            if (rx < 0 || rx >= MaxRx || receiverControls[rx] == null) return;
            bool hide = !InfoHidden(rx);
            infoHidden[rx] = hide;
            try { new SettingsManager<InfoHiddenSettings>("info_hidden").SaveSettings(new InfoHiddenSettings { hidden = infoHidden }); } catch { }
            if (!TileMode) receiverControls[rx].Visible = !hide;
            PositionReceiverVideo(rx);
            ModernReceiverBottomLayoutPass.Relayout(this);
            Serilog.Log.Information("RX {Rx}: info panel {State}", (char)('A' + rx), hide ? "hidden" : "shown");
        }

        internal void SelectDetailsTuner(int tuner)
        {
            if (tuner >= 0 && tuner < MaxRx && StreamOnly(tuner)) StreamTarget = tuner;
            if (tuner >= 0 && tuner < MaxRx && TileMode && AudioFollowsPick) GiveSoundTo(tuner);
            if (tuner < 0 || tuner >= MaxRx || DetailsTuner == tuner) return;
            DetailsTuner = tuner;
            ModernBatcSpectrumPass.RefreshDetails(this);
            ModernReceiverBottomLayoutPass.Relayout(this);
        }

        /// <summary>The grid cell of a receiver: 2 x 2 for up to 4 (RX A B / C D), 4 x 2 for more (A-D / E-H).</summary>
        private static Point CellFor(int rx, int displayed)
        {
            if (displayed > 4) return new Point(rx % 4, rx / 4);
            if (rx < 4) return new Point(rx % 2, rx / 2);
            return new Point(2 + rx % 2, (rx - 4) / 2);   // hidden
        }

        private void ApplyCompactReceiverLayout(int rx, bool compact)
        {
            Panel panel = receiverControls[rx];
            if (panel == null) return;
            // Four receivers: a vertical left-hand info/tuning sidebar.
            // Never reserve the bottom of a video quadrant for diagnostics.
            panel.SuspendLayout();
            panel.Dock = compact ? DockStyle.Left : DockStyle.Bottom;
            if (compact) panel.Width = 340; // Wider 4-RX diagnostics: two readable Tuner Data columns
            else panel.Height = 164;
            panel.ResumeLayout(true);
            if (!compact)
            {
                foreach (Control control in panel.Controls)
                {
                    Rectangle original;
                    if (originalReceiverBounds.TryGetValue(control, out original))
                        control.Bounds = original;
                    Font originalFont;
                    if (originalReceiverFonts.TryGetValue(control, out originalFont))
                        control.Font = originalFont;
                    if (control is Label && control.Text.StartsWith("Frequency and SR"))
                        control.Visible = true;
                }
                PositionReceiverVideo(rx);
                return;
            }

            // Leave tuning and diagnostic layout to ModernReceiverBottomLayoutPass.
            // It positions the two sections vertically in the new left sidebar.
            panel.SuspendLayout();
            foreach (Control control in panel.Controls)
            {
                if (!originalReceiverBounds.ContainsKey(control))
                {
                    originalReceiverBounds[control] = control.Bounds;
                    originalReceiverFonts[control] = control.Font;
                }
                Label hint = control as Label;
                if (hint != null && hint.Text.StartsWith("Frequency and SR"))
                    hint.Visible = false;
            }
            if (receiverCards[rx] != null)
            {
                // Left dock must claim its width before the Fill video control.
                panel.BringToFront();
                Panel header = receiverCards[rx].Controls.OfType<Panel>()
                    .FirstOrDefault(x => x.Name == "ModernReceiverHeader" + rx);
                if (header != null) header.BringToFront();
            }
            panel.ResumeLayout(true);
            PositionReceiverVideo(rx);
        }

        internal void PositionReceiverVideo(int rx)
        {
            if (rx < 0 || rx >= videoHosts.Length) return;
            Panel card = receiverCards[rx];
            Panel host = videoHosts[rx];
            Panel sidebar = receiverControls[rx];
            if (card == null || host == null || sidebar == null || card.IsDisposed)
                return;
            // The video is in a full-screen (or quad) window: leave it there. Resizing the main
            // window had laid it out at its main-window size inside that window (a small picture).
            if (host.Parent != card)
                return;

            bool tile = TileMode;   // 5-8 receivers: the video under the header, the card's whole width
            if (!tile && sidebar.Dock != DockStyle.Left)
            {
                // Restore the original responsive fill layout for 1/2 RX.
                if (host.Dock != DockStyle.Fill)
                {
                    host.Anchor = AnchorStyles.Top | AnchorStyles.Bottom |
                        AnchorStyles.Left | AnchorStyles.Right;
                    host.Dock = DockStyle.Fill;
                }
                return;
            }

            // Position the native video host explicitly against the right
            // edge of its receiver card. The left sidebar is not permitted to
            // steal horizontal space by overlapping a fill-docked host.
            Panel header = card.Controls.OfType<Panel>()
                .FirstOrDefault(x => x.Name == "ModernReceiverHeader" + rx);
            int top = header == null ? card.Padding.Top : header.Bottom;
            int left = tile || !sidebar.Visible ? card.Padding.Left : sidebar.Right + 4;
            int right = card.ClientSize.Width - card.Padding.Right;
            int bottom = card.ClientSize.Height - card.Padding.Bottom;
            Rectangle wanted = new Rectangle(left, top,
                Math.Max(8, right - left), Math.Max(8, bottom - top));
            if (host.Dock != DockStyle.None)
                host.Dock = DockStyle.None;
            host.Anchor = AnchorStyles.None;
            if (host.Bounds != wanted)
                host.Bounds = wanted;
        }

        // Active presentation may show fewer receivers than the attached device.
        internal int ModernReceiverCount
        {
            get
            {
                if (layoutCombo != null && layoutCombo.Enabled)
                {
                    string selected = layoutCombo.SelectedItem as string;
                    if (selected == "1 RX") return 1;
                    if (selected == "2 RX") return Math.Min(2, visibleTuners);
                }
                return visibleTuners;
            }
        }

        private void Tune(int tuner)
        {
            if (!backend.BackendSourceInitialised) return;
            uint freq = Convert.ToUInt32(decimal.Round(freqInputs[tuner].Value * 1000M, 0));
            uint sr = Convert.ToUInt32(srInputs[tuner].Value);
            backend.BackendTune(tuner, freq, sr);
        }

        private void StartBatcSpectrum()
        {
            try
            {
                if (batcSpectrum != null || batcSpectrumBox.Width < 50) return;
                batcSpectrum = new BATCSpectrum(batcSpectrumBox, 2);
                batcSpectrum.OnSignalSelected += delegate(int receiver, uint freq, uint sr)
                {
                    if (IsDisposed) return;
                    BeginInvoke((MethodInvoker)delegate
                    {
                        int tuner = Math.Max(0, Math.Min(1, receiver));
                        decimal mhz = freq / 1000M;
                        if (mhz >= freqInputs[tuner].Minimum && mhz <= freqInputs[tuner].Maximum) freqInputs[tuner].Value = mhz;
                        if (sr >= srInputs[tuner].Minimum && sr <= srInputs[tuner].Maximum) srInputs[tuner].Value = sr;
                        Tune(tuner);
                    });
                };
            }
            catch (Exception ex)
            {
                batcSpectrumBox.BackColor = Color.Black;
                batcSpectrumBox.Paint += delegate(object sender, PaintEventArgs e) { e.Graphics.DrawString("BATC spectrum unavailable: " + ex.Message, Font, Brushes.OrangeRed, 8, 8); };
            }
        }

        private void BackendSourceData(int tuner, OTSourceData data, string description)
        {
            if (data == null || tuner < 0 || tuner >= lastData.Length) return;
            lastData[tuner] = data;
            ModernLastHeard.Record(tuner, data);   // MER history and the Last heard list
            if (IsDisposed) return;
            if (InvokeRequired) BeginInvoke((MethodInvoker)delegate { ApplyData(tuner, data); ModernStreamState.Update(this, tuner, data); });
            else { ApplyData(tuner, data); ModernStreamState.Update(this, tuner, data); }
        }

        private void ApplyData(int tuner, OTSourceData data)
        {
            if (tuner >= visibleTuners || tuner < 0) return;
            serviceLabels[tuner].Text = string.IsNullOrWhiteSpace(data.service_name) ? "Waiting" : data.service_name;
            if (TileMode && DetailsPage >= 0 && tuner == DetailsTuner) ModernBatcSpectrumPass.SetDetailsTitle(this);
            lastSignalStatus[tuner] = DateTime.UtcNow;
            // Quick-tune markers for every receiver lane (RX1-RX4). The spectrum
            // control bounds-checks the receiver index against its lane count.
            if (activeQuickTuneSpectrum != null)
            {
                if (data.demod_locked && data.frequency > 0)
                    activeQuickTuneSpectrum.UpdateLockedReceiverMarker(
                        tuner, data.frequency / 1000.0, data.symbol_rate / 1000f);
                // A demodulator lock identifies the transmitted service name.
                // The spectrum's beacon-relative dBb is computed from BATC FFT data.
                activeQuickTuneSpectrum.UpdateReceiverSignalInfo(
                    tuner, data.frequency / 1000.0, data.symbol_rate / 1000f,
                    data.service_name, data.demod_locked);
            }
            // A TS without a receiver (LongMynd test mode, later network streams): no RF lock to show.
            bool tsOnly = !data.demod_locked && data.streaming && (data.demode_state ?? "").StartsWith("TS only");
            bool netStream = !data.demod_locked && (data.demode_state ?? "") == "Stream" && data.streaming;
            lockLabels[tuner].Text = data.demod_locked ? "● LOCKED" : netStream ? "● STREAM" : tsOnly ? "● TS ONLY" : "NO LOCK";
            // A playing stream is green like a lock; click it to stop the stream (a receiver window
            // goes back to the live tuner).
            bool green = data.demod_locked || netStream;
            lockLabels[tuner].ForeColor = green ? Green : Muted;
            lockLabels[tuner].BackColor = green ? Color.FromArgb(17, 56, 44) : Surface2;
            bool clickable = !data.demod_locked && backend.BackendIsStreamWindow(tuner);
            lockLabels[tuner].Cursor = clickable ? Cursors.Hand : Cursors.Default;
            streamTips.SetToolTip(lockLabels[tuner], clickable ? (backend.BackendStreamWindowIsReceiver(tuner)
                ? "Click to stop the stream and go back to the live receiver" : "Click to stop the stream") : null);
            var ss = data.stream_stats;
            TuneBoxForStream(tuner, ss != null || StreamOnly(tuner));
            if (ss != null)
            {
                // A stream: its name, and its input rate and buffer where MER and margin are.
                double mbps = ss.InputBytesPerSec * 8 / 1e6;
                liveFreq[tuner].Text = string.IsNullOrWhiteSpace(data.service_name) ? "Stream" : data.service_name.Trim();
                merLabels[tuner].Text = "Input  " + (mbps > 0 ? mbps.ToString(mbps < 10 ? "0.00" : "0.0", CultureInfo.InvariantCulture) : "—") + " Mbps";
                marginLabels[tuner].Text = "Buffer  " + ss.BufferSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";
                return;
            }
            merLabels[tuner].Text = data.demod_locked
                ? "MER  " + data.mer.ToString("0.0", CultureInfo.InvariantCulture) + " dB"
                : "MER  — dB";
            marginLabels[tuner].Text = data.demod_locked
                ? "Margin  " + data.db_margin.ToString("0.0", CultureInfo.InvariantCulture) + " dB"
                : "Margin  — dB";
            if (data.frequency > 0) liveFreq[tuner].Text = (data.frequency / 1000M).ToString("0.000") + " MHz";
            scanLocked[tuner] = data.demod_locked;
            // First status after connecting: the tune box shows where the receiver started (a set start
            // frequency or the last used), not the beacon it was built with.
            if (data.frequency > 0 && !tuneBoxSynced[tuner] && freqInputs[tuner] != null && !freqInputs[tuner].Focused)
            {
                tuneBoxSynced[tuner] = true;
                decimal mhz = data.frequency / 1000M;
                if (mhz >= freqInputs[tuner].Minimum && mhz <= freqInputs[tuner].Maximum) freqInputs[tuner].Value = mhz;
            }
        }

        private readonly bool[] tuneBoxForStream = new bool[MaxRx];
        private readonly ToolTip tuneBoxTip = new ToolTip();

        /// <summary>A window playing a stream has no tuner: its tune box (FREQ, LO, SR, RF input,
        /// TUNE) is greyed out, and comes back when the stream stops.</summary>
        private void TuneBoxForStream(int tuner, bool stream)
        {
            if (tuner < 0 || tuner >= MaxRx || tuneBoxForStream[tuner] == stream) return;
            tuneBoxForStream[tuner] = stream;
            Control[] found = Controls.Find("ModernTunerControlBox" + tuner, true);
            Control box = found.Length > 0 ? found[0] : (freqInputs[tuner] != null ? freqInputs[tuner].Parent : null);
            if (box == null) return;
            box.Enabled = !stream;
            foreach (Control c in box.Controls) c.Enabled = !stream;
            box.Visible = !stream;   // a stream has no tuner: the stream's details keep the panel
            tuneBoxTip.SetToolTip(box, stream ? "This window is playing a stream: stop it (green STREAM badge, or STREAMS) to tune the receiver" : null);
            box.Invalidate(true);
        }

        // ---- Programme guide (EIT): a scrolling line under the picture and TXT in the header
        private Timer guideTimer;
        private readonly GuideTicker[] guideTickers = new GuideTicker[MaxRx];
        private readonly Label[] txtBadges = new Label[MaxRx];
        // TXT clicked off: the guide line stays hidden for that receiver until TXT is clicked again.
        private readonly bool[] guideHidden = new bool[MaxRx];
        private static readonly Color TxtOn = Color.FromArgb(200, 150, 20), TxtOff = Color.FromArgb(70, 80, 92);
        private readonly string[] guideShown = new string[MaxRx];

        /// <summary>The station's programme guide, if it sends one (EIT now: title and text).</summary>
        private static string GuideLine(int rx)
        {
            var psi = TsErrorMonitor.Psi;
            if (psi == null || rx >= psi.Length || psi[rx] == null) return "";
            var p = psi[rx];
            if (!p.Now.Known || (DateTime.UtcNow - p.EitSeenUtc).TotalSeconds > 30) return "";
            string t = p.Now.Title;
            if (p.Now.Text.Length > 0 && p.Now.Text != p.Now.Title) t += "   —   " + p.Now.Text;
            if (p.Next.Known) t += "   ·   Next: " + p.Next.Title;
            return t.Replace("\r", " ").Replace("\n", " ");
        }

        private void UpdateGuides()
        {
            if (IsDisposed || Disposing) return;
            for (int rx = 0; rx < MaxRx; rx++)
            {
                Panel host = videoHosts[rx];
                if (host == null || host.IsDisposed) continue;
                string line = backend.BackendSourceInitialised && rx < visibleTuners ? GuideLine(rx) : "";
                bool sent = line.Length > 0;                 // the station sends a guide: TXT shows
                bool on = sent && !guideHidden[rx];          // and the line under the picture, unless TXT is off

                if (on && guideTickers[rx] == null)
                {
                    guideTickers[rx] = new GuideTicker { Dock = DockStyle.Bottom, Height = 22, Visible = false };
                    host.Controls.Add(guideTickers[rx]);
                }
                var ticker = guideTickers[rx];
                if (ticker != null)
                {
                    if (ticker.Parent != host) host.Controls.Add(ticker);
                    if (on && guideShown[rx] != line) { ticker.Line = line; guideShown[rx] = line; }
                    if (ticker.Visible != on)
                    {
                        ticker.Visible = on;
                        Serilog.Log.Information("RX {Rx}: programme guide {State}{Line}", (char)('A' + rx), on ? "shown: " : "gone", on ? line : "");
                        if (!on) guideShown[rx] = null;
                    }
                    if (on) ticker.SendToBack();   // docked first: the picture fills what is left
                }

                // TXT after the callsign in the header (as other receivers show it).
                Label service = serviceLabels[rx];
                if (service == null || service.Parent == null) continue;
                if (sent && txtBadges[rx] == null)
                {
                    int r = rx;
                    txtBadges[rx] = new Label
                    {
                        Text = "TXT", AutoSize = false, Size = new Size(34, 18), TextAlign = ContentAlignment.MiddleCenter,
                        BackColor = TxtOn, ForeColor = Color.Black, Font = new Font("Segoe UI Semibold", 7.5f), Cursor = Cursors.Hand
                    };
                    txtBadges[rx].Click += delegate
                    {
                        guideHidden[r] = !guideHidden[r];
                        Serilog.Log.Information("RX {Rx}: programme guide line {State} (TXT)", (char)('A' + r), guideHidden[r] ? "off" : "on");
                        UpdateGuides();
                    };
                }
                var badge = txtBadges[rx];
                if (badge == null) continue;
                if (badge.Parent != service.Parent) service.Parent.Controls.Add(badge);
                if (sent)
                {
                    Color back = guideHidden[rx] ? TxtOff : TxtOn;
                    if (badge.BackColor != back) badge.BackColor = back;
                    string tip = guideHidden[rx]
                        ? "This station sends a programme guide (EIT). Click to show it under the picture again (it is also in the PIDs tab)"
                        : "This station sends a programme guide (EIT): it scrolls under the picture. Click to hide it (it stays in the PIDs tab)";
                    if (streamTips.GetToolTip(badge) != tip) streamTips.SetToolTip(badge, tip);
                    int textW = TextRenderer.MeasureText(service.Text ?? "", service.Font).Width;
                    int x = service.Left + Math.Min(service.Width, textW) + 6;
                    // Clear of the stream state ("OK" / "TS err n") at the right of the same header.
                    Control[] state = service.Parent.Controls.Find("ModernStreamState" + rx, false);
                    if (state.Length > 0 && state[0].Visible && state[0].Top < service.Bottom && state[0].Bottom > service.Top)
                        x = Math.Min(x, state[0].Left - badge.Width - 6);
                    x = Math.Max(service.Left, x);
                    var at = new Point(x, service.Top + Math.Max(0, (service.Height - badge.Height) / 2));
                    if (badge.Location != at) badge.Location = at;
                    if (service.Parent.Controls.GetChildIndex(badge) != 0) badge.BringToFront();
                }
                badge.Visible = sent && service.Visible;
            }
        }

        /// <summary>A line of text scrolling right to left (still when it fits), on a dark bar.</summary>
        private sealed class GuideTicker : Control
        {
            private string line = "";
            private float offset;
            private int textWidth;
            private readonly Timer tick = new Timer { Interval = 30 };

            public GuideTicker()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                BackColor = Color.FromArgb(28, 22, 6);
                ForeColor = Color.FromArgb(255, 200, 40);
                Font = new Font("Segoe UI Semibold", 10f);
                tick.Tick += delegate
                {
                    if (!Visible || textWidth <= Width - 12) return;
                    offset -= 1.5f;
                    if (offset < -(textWidth + 80)) offset = Width;
                    Invalidate();
                };
                tick.Start();
            }

            public string Line
            {
                get { return line; }
                set
                {
                    line = value ?? "";
                    textWidth = TextRenderer.MeasureText(line, Font).Width;
                    offset = textWidth <= Width - 12 ? 6 : Width;
                    Invalidate();
                }
            }

            protected override void OnResize(EventArgs e)
            {
                base.OnResize(e);
                if (textWidth <= Width - 12) offset = 6;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(BackColor);
                using (var top = new Pen(Color.FromArgb(90, 70, 20))) e.Graphics.DrawLine(top, 0, 0, Width, 0);
                float x = textWidth <= Width - 12 ? 6 : offset;
                TextRenderer.DrawText(e.Graphics, line, Font, new Point((int)x, (Height - Font.Height) / 2), ForeColor, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) { tick.Stop(); tick.Dispose(); }
                base.Dispose(disposing);
            }
        }

        // ---- Channel scan (a list of channels per receiver: Rob's terrestrial scan)
        private Timer channelScanTimer;
        private readonly opentuner.Utilities.ChannelScanner channelScanner = new opentuner.Utilities.ChannelScanner(MaxRx);
        private opentuner.Utilities.ChannelScanSettings scanSettings;
        private readonly bool[] scanLocked = new bool[MaxRx];
        private readonly bool[] scanStartDone = new bool[MaxRx];
        private DateTime scanConnectAt = DateTime.MinValue;

        private opentuner.Utilities.ChannelScanSettings ScanSettings
        {
            get
            {
                if (scanSettings == null)
                {
                    try { scanSettings = new SettingsManager<opentuner.Utilities.ChannelScanSettings>("channel_scan").LoadSettings(new opentuner.Utilities.ChannelScanSettings()); } catch { }
                    if (scanSettings == null) scanSettings = new opentuner.Utilities.ChannelScanSettings();
                    scanSettings.Fit();
                }
                return scanSettings;
            }
        }

        /// <summary>A receiver that can be tuned (connected, a tuner behind it, not a stream window).</summary>
        private bool CanScan(int rx)
        {
            return rx >= 0 && rx < MaxRx && backend.BackendSourceInitialised && rx < visibleTuners && !StreamOnly(rx);
        }

        /// <summary>SCAN: start the receiver's scan list, or stop it. No list yet: edit it first.</summary>
        internal void ToggleChannelScan(int rx)
        {
            if (channelScanner.IsScanning(rx)) { channelScanner.Stop(rx, "SCAN"); return; }
            var list = ScanSettings.Lists[rx];
            if (list.Count == 0) { EditScanList(rx); list = ScanSettings.Lists[rx]; if (list.Count == 0) return; }
            if (!CanScan(rx))
            {
                MessageBox.Show(this, "Connect a receiver first: RX " + (char)('A' + rx) + " needs a tuner to scan.", "Channel scan", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            channelScanner.Start(rx, list, DateTime.UtcNow);
        }

        private bool scanEditorOpen;

        internal void EditScanList(int rx)
        {
            if (scanEditorOpen) return;   // one editor at a time
            scanEditorOpen = true;
            try { EditScanListOnce(rx); } finally { scanEditorOpen = false; }
        }

        private void EditScanListOnce(int rx)
        {
            var s = ScanSettings;
            using (var dlg = new opentuner.Utilities.ChannelScanForm(rx, s.Lists[rx], s.AtStart[rx], () => CurrentChannel(rx)))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                s.Lists[rx] = dlg.Result;
                s.AtStart[rx] = dlg.AtStart;
                try { new SettingsManager<opentuner.Utilities.ChannelScanSettings>("channel_scan").SaveSettings(s); } catch (Exception ex) { Serilog.Log.Warning(ex, "Channel scan: could not save the lists"); }
                Serilog.Log.Information("Channel scan RX {Rx}: list saved, {Count} channels, start at connect {AtStart}", (char)('A' + rx), dlg.Result.Count, dlg.AtStart);
                if (channelScanner.IsScanning(rx)) { channelScanner.Stop(rx, "list changed"); if (dlg.Result.Count > 0) channelScanner.Start(rx, dlg.Result, DateTime.UtcNow); }
                PaintScanButton(rx);
            }
        }

        /// <summary>What the tune box shows now, for ADD CURRENT.</summary>
        private opentuner.Utilities.ScanChannel CurrentChannel(int rx)
        {
            var c = new opentuner.Utilities.ScanChannel { FreqMHz = freqInputs[rx] != null ? freqInputs[rx].Value : 0, SrKs = srInputs[rx] != null ? (int)srInputs[rx].Value : 333 };
            Control[] lo = Controls.Find("ModernLoText" + rx, true);
            decimal loMHz;
            if (lo.Length > 0 && decimal.TryParse((lo[0].Text ?? "").Trim().Replace(',', '.'), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out loMHz)) c.LoMHz = loMHz;
            Control[] rf = Controls.Find("ModernRfInput" + rx, true);
            if (rf.Length > 0 && rf[0] is ComboBox rfc) c.Rf = rfc.SelectedIndex == 1 ? 1 : 0;
            return c;
        }

        /// <summary>The scan tunes a channel: show its FREQ, LO, SR and RF input, then tune.</summary>
        private void ScanTuneTo(int rx, opentuner.Utilities.ScanChannel ch)
        {
            if (!CanScan(rx)) return;
            Serilog.Log.Information("Channel scan RX {Rx}: {Channel}, LO {Lo} MHz, {State}", (char)('A' + rx), ch, ch.LoMHz, channelScanner.State(rx));
            TuneChannel(rx, ch);
        }

        /// <summary>Set the tune box to a channel (frequency, LO, SR, RF input) and tune the receiver to it.</summary>
        private void TuneChannel(int rx, opentuner.Utilities.ScanChannel ch)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            try
            {
                if (freqInputs[rx] != null) freqInputs[rx].Value = Math.Min(freqInputs[rx].Maximum, Math.Max(freqInputs[rx].Minimum, ch.FreqMHz));
                Control[] ft = Controls.Find("ModernFrequencyText" + rx, true);
                if (ft.Length > 0) ft[0].Text = ch.FreqMHz.ToString("0.000", inv);

                Control[] lo = Controls.Find("ModernLoText" + rx, true);
                if (lo.Length > 0) lo[0].Text = ch.LoMHz.ToString("0.###", inv);
                backend.BackendSetOffset(rx, (long)Math.Round(ch.LoMHz * 1000M));

                Control[] rf = Controls.Find("ModernRfInput" + rx, true);
                if (rf.Length > 0 && rf[0] is ComboBox rfc && rfc.Items.Count > ch.Rf) rfc.SelectedIndex = ch.Rf;
                backend.BackendSetRfInput(rx, ch.Rf);

                if (srInputs[rx] != null) srInputs[rx].Value = Math.Min(srInputs[rx].Maximum, Math.Max(srInputs[rx].Minimum, ch.SrKs));
                Control[] src = Controls.Find("ModernSrCombo" + rx, true);
                if (src.Length > 0 && src[0] is ComboBox sc)
                {
                    int at = -1;
                    for (int i = 0; i < sc.Items.Count; i++) { int v; if (int.TryParse(Convert.ToString(sc.Items[i], inv), out v) && v == ch.SrKs) { at = i; break; } }
                    if (at < 0) at = sc.Items.Add(ch.SrKs);
                    sc.SelectedIndex = at;
                }

                uint freqKHz = Convert.ToUInt32(decimal.Round(ch.FreqMHz * 1000M, 0));
                backend.BackendTune(rx, freqKHz, (uint)ch.SrKs);
            }
            catch (Exception ex) { Serilog.Log.Warning(ex, "RX {Rx}: tune failed", (char)('A' + rx)); }
        }

        private void PaintScanButton(int rx)
        {
            Control[] found = Controls.Find("ModernScanButton" + rx, true);
            if (found.Length == 0 || !(found[0] is Button b)) return;
            string state = channelScanner.State(rx);
            bool on = state.Length > 0;
            bool hold = state.StartsWith("HOLD", StringComparison.Ordinal);
            b.Text = on ? state : "SCAN";
            b.BackColor = on ? (hold ? Color.FromArgb(46, 125, 50) : Color.FromArgb(200, 120, 20)) : Color.FromArgb(18, 38, 60);
            b.FlatAppearance.BorderColor = on ? b.BackColor : Color.FromArgb(37, 67, 94);
            b.Invalidate();
        }

        private void ChannelScanTick()
        {
            if (IsDisposed || Disposing) return;
            DateTime now = DateTime.UtcNow;
            for (int rx = 0; rx < MaxRx; rx++)
            {
                if (channelScanner.IsScanning(rx) && !CanScan(rx)) channelScanner.Stop(rx, backend.BackendSourceInitialised ? "not a tuner now" : "disconnected");
                // Scan at start: a few seconds after connecting, receivers with "start scanning" set begin.
                if (!scanStartDone[rx] && backend.BackendSourceInitialised && (now - scanConnectAt).TotalSeconds >= 3)
                {
                    scanStartDone[rx] = true;
                    if (CanScan(rx) && ScanSettings.AtStart[rx] && ScanSettings.Lists[rx].Count > 0 && !channelScanner.IsScanning(rx))
                    {
                        Serilog.Log.Information("Channel scan RX {Rx}: starting at connect", (char)('A' + rx));
                        channelScanner.Start(rx, ScanSettings.Lists[rx], now);
                    }
                }
            }
            channelScanner.Tick(now, rx => scanLocked[rx]);
        }

        private void AutoScanTick()
        {
            if (IsDisposed || Disposing) return;
            for (int rx = 0; rx < MaxRx; rx++)
            {
                if (autoScanEnabled[rx] != null && autoScanEnabled[rx].Checked &&
                    autoScanState[rx] == "ARMED")
                    SetAutoScanState(rx, "CHECKING");
            }
            try { CheckQuickTuneAutoScan(); }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "QO100 Auto Scan tick failed");
                for (int rx = 0; rx < MaxRx; rx++)
                    if (autoScanEnabled[rx] != null && autoScanEnabled[rx].Checked)
                        SetAutoScanState(rx, "SCAN ERROR");
            }
        }

        // Deliberately opt-in; do not chase short fades or interrupt a lock.
        // Scan candidates from the BATC Quick Tune signal detector, not presets.
        private void CheckQuickTuneAutoScan()
        {
            DateTime now = DateTime.UtcNow;
            if ((now - lastAutoScanCheck).TotalSeconds < 2) return;
            lastAutoScanCheck = now;

            if (!backend.BackendSourceInitialised || !backend.BackendTransportConnected || activeQuickTuneSpectrum == null)
            {
                for (int rx = 0; rx < MaxRx; rx++) SetAutoScanState(rx, "WAITING FOR RX");
                return;
            }

            bool any = Enumerable.Range(0, ModernReceiverCount).Any(rx =>
                autoScanEnabled[rx] != null && autoScanEnabled[rx].Checked);
            if (!any)
            {
                for (int rx = 0; rx < MaxRx; rx++) SetAutoScanState(rx, "OFF");
                return;
            }

            List<signal.Sig> detected;
            if (!activeQuickTuneSpectrum.TryDetectedSignalsSnapshot(out detected))
            {
                for (int rx = 0; rx < MaxRx; rx++) SetAutoScanState(rx, "NO BATC DATA");
                return;
            }
            var candidates = detected
                .Where(sig => sig.frequency > 10490.5 && sig.frequency < 10500.0 &&
                              Math.Abs(sig.frequency - 10491.5) > 0.10 &&
                              sig.sr >= 0.065f)
                .OrderBy(sig => sig.frequency).ToList();
            if (candidates.Count == 0)
            {
                for (int rx = 0; rx < ModernReceiverCount; rx++)
                {
                    bool enabled = autoScanEnabled[rx] != null && autoScanEnabled[rx].Checked;
                    bool beacon = lastData[rx] != null && lastData[rx].frequency > 0 &&
                        Math.Abs(lastData[rx].frequency / 1000.0 - 10491.5) < 0.15;
                    SetAutoScanState(rx, !enabled ? "OFF" : beacon ? "BEACON STANDBY" : "NO SIGNALS");
                }
                return;
            }

            for (int rx = 0; rx < ModernReceiverCount; rx++)
            {
                if (autoScanEnabled[rx] == null || !autoScanEnabled[rx].Checked)
                {
                    SetAutoScanState(rx, "OFF");
                    continue;
                }
                if (rotate30Seconds[rx] != null && rotate30Seconds[rx].Checked)
                {
                    RotateReceiverEveryThirtySeconds(rx, now, candidates);
                    continue;
                }

                // Do not act on stale lock information or while the receiver
                // is being initialised and awaiting its first status message.
                // Some PicoTuner firmware versions do not send periodic status
                // for an idle/unlocked RX. A live connection with no RX status
                // should still be eligible for scanning. Never override a
                // receiver known to be locked, even if its status goes stale.
                bool onBeacon = lastData[rx] != null && lastData[rx].frequency > 0 &&
                    Math.Abs(lastData[rx].frequency / 1000.0 - 10491.5) < 0.15;
                // Beacon lock is a standby condition, not a programme to protect.
                // The normal 8-second scan dwell still avoids rapid retuning.
                if (lastData[rx] != null && lastData[rx].demod_locked && !onBeacon)
                {
                    // Some receiver firmware keeps reporting the previous lock
                    // after the transmission moves. Check the current spectrum
                    // before deciding that the old lock is still usable.
                    double currentMHz = lastData[rx].frequency / 1000.0;
                    bool present = detected.Any(sig =>
                        Math.Abs(sig.frequency - currentMHz) <
                        Math.Max(0.10, sig.sr / 2.0 + 0.045));
                    if (present || currentMHz < 10490.5 || currentMHz > 10499.5)
                    {
                        spectrumMissingSince[rx] = DateTime.MinValue;
                        noLockSince[rx] = DateTime.MinValue;
                        srFollow.Reset(rx);
                        SetAutoScanState(rx, "LOCKED");
                        continue;
                    }
                    if (spectrumMissingSince[rx] == DateTime.MinValue)
                        spectrumMissingSince[rx] = now;
                    if ((now - spectrumMissingSince[rx]).TotalSeconds < 12)
                    {
                        SetAutoScanState(rx, "CHECK SIGNAL");
                        continue;
                    }
                }
                else spectrumMissingSince[rx] = DateTime.MinValue;
                if (!onBeacon && FollowSymbolRate(rx, now, lastData[rx] != null && lastData[rx].frequency > 0
                        ? lastData[rx].frequency / 1000.0 : (double)freqInputs[rx].Value, candidates))
                    continue;
                if (noLockSince[rx] == DateTime.MinValue)
                {
                    noLockSince[rx] = now;
                    SetAutoScanState(rx, "WAIT");
                    continue;
                }
                if ((now - noLockSince[rx]).TotalSeconds < 8 ||
                    (now - lastAutoTune[rx]).TotalSeconds < 10)
                {
                    SetAutoScanState(rx, "WAIT");
                    continue;
                }

                // Avoid retuning onto the same frequency as an already locked
                // receiver, and cycle onward after an unsuccessful trial.
                var available = candidates.Where(sig =>
                    // Never take the beacon, including wide detected blocks that
                    // overlap its centre even when their measured centre differs.
                    Math.Abs(sig.frequency - 10491.5) > (0.10 + sig.sr / 2.0) &&
                    // Reserve the whole occupied signal bandwidth, not merely a
                    // fixed 75 kHz around the other tuner. This covers 333/500/
                    // 1500 kS transmissions, slight frequency offsets, and
                    // the case where the other receiver is still acquiring lock.
                    !AutoScanCandidateOccupiedByOther(rx, sig) && AutoScanBandAllows(rx, sig) && AutoScanBandAllows(rx, sig))
                    .ToList();
                if (available.Count == 0) { SetAutoScanState(rx, "NO FREE SIGNAL"); continue; }
                var selected = available.FirstOrDefault(sig => sig.frequency > lastAutoFrequency[rx] + 0.05);
                if (selected.frequency <= 0) selected = available[0];
                uint freqKHz = Convert.ToUInt32(Math.Round(selected.frequency * 1000.0));
                uint srKs = Convert.ToUInt32(Math.Round(selected.sr * 1000.0));
                decimal mhz = freqKHz / 1000M;
                if (mhz < freqInputs[rx].Minimum || mhz > freqInputs[rx].Maximum ||
                    srKs < srInputs[rx].Minimum || srKs > srInputs[rx].Maximum)
                { SetAutoScanState(rx, "INVALID SR"); continue; }

                Serilog.Log.Information("QO100 Auto Scan RX{Receiver}: trying {FreqMHz:F3} MHz / {SymbolRate} kS", rx + 1, selected.frequency, srKs);
                lastAutoFrequency[rx] = selected.frequency;
                lastAutoTune[rx] = now;
                srFollow.Reset(rx);
                freqInputs[rx].Value = mhz;
                srInputs[rx].Value = srKs;
                SetAutoScanState(rx, "TUNING " + selected.frequency.ToString("0.000", CultureInfo.InvariantCulture));
                Tune(rx);
            }
        }

        private readonly SrFollow srFollow = new SrFollow(GlobalDefines.MaxReceivers);

        // Auto Scan / Rotate: the station on this receiver's frequency came back with another symbol
        // rate, so it never locks. True = handled here (waiting for the new rate, or tuned to it).
        private bool FollowSymbolRate(int rx, DateTime now, double tunedMHz, List<signal.Sig> candidates)
        {
            bool locked = lastData[rx] != null && lastData[rx].demod_locked;
            double tunedSrMs = (double)srInputs[rx].Value / 1000.0;
            var on = candidates.Where(sig => SrFollow.SameStation(sig.frequency, sig.sr, tunedMHz) &&
                                             AutoScanBandAllows(rx, sig) && !AutoScanCandidateOccupiedByOther(rx, sig))
                .OrderBy(sig => Math.Abs(sig.frequency - tunedMHz)).FirstOrDefault();
            SrFollow.Step step = srFollow.Check(rx, now, locked, tunedSrMs, on.sr);
            if (step == SrFollow.Step.None) return false;
            if (step == SrFollow.Step.Wait) { SetAutoScanState(rx, "SR CHANGED?"); return true; }

            uint srKs = Convert.ToUInt32(Math.Round(on.sr * 1000.0));
            decimal mhz = Convert.ToUInt32(Math.Round(on.frequency * 1000.0)) / 1000M;
            if (mhz < freqInputs[rx].Minimum || mhz > freqInputs[rx].Maximum ||
                srKs < srInputs[rx].Minimum || srKs > srInputs[rx].Maximum) return false;
            Serilog.Log.Information("QO100 RX{Receiver}: {FreqMHz:F3} MHz now has {Sr} kS (was {Old}), following",
                rx + 1, on.frequency, srKs, srInputs[rx].Value);
            lastAutoFrequency[rx] = on.frequency;
            lastAutoTune[rx] = now;
            noLockSince[rx] = DateTime.MinValue;      // the new rate gets its time to lock
            freqInputs[rx].Value = mhz;
            srInputs[rx].Value = srKs;
            SetAutoScanState(rx, "NEW SR " + srKs + " kS");
            Tune(rx);
            return true;
        }

        private void RotateReceiverEveryThirtySeconds(int rx, DateTime now, List<signal.Sig> candidates)
        {
            // A fresh mode enable starts a complete 30-second viewing period
            // on the station already tuned to that receiver.
            if (rotationStartedUtc[rx] == DateTime.MinValue)
            {
                rotationStartedUtc[rx] = now;
                if (lastData[rx] != null && lastData[rx].frequency > 0)
                    rotationFrequencyMHz[rx] = lastData[rx].frequency / 1000.0;
                else
                    rotationFrequencyMHz[rx] = (double)freqInputs[rx].Value;
            }

            double currentMHz = rotationFrequencyMHz[rx];
            // The spectrum, not an old demodulator LOCKED flag, determines
            // whether the current transmission is still on air.
            bool currentPresent = candidates.Any(sig =>
                Math.Abs(sig.frequency - currentMHz) <
                Math.Max(0.10, sig.sr / 2.0 + 0.045));
            if (currentPresent)
                spectrumMissingSince[rx] = DateTime.MinValue;
            else if (spectrumMissingSince[rx] == DateTime.MinValue)
                spectrumMissingSince[rx] = now;

            // Confirm loss over two spectrum refreshes to reject short detector
            // dropouts; do not wait for the 30-second viewing period to end.
            bool signalGone = !currentPresent && spectrumMissingSince[rx] != DateTime.MinValue &&
                (now - spectrumMissingSince[rx]).TotalSeconds >= 2;
            int remaining = (int)Math.Ceiling(RotateSeconds(rx) - (now - rotationStartedUtc[rx]).TotalSeconds);
            if (!signalGone && remaining > 0)
            {
                if (currentPresent && FollowSymbolRate(rx, now, currentMHz, candidates)) return;
                SetAutoScanState(rx, currentPresent ? "ROTATE " + remaining + "s" : "CHECK SIGNAL");
                return;
            }
            if (signalGone)
                Serilog.Log.Information("QO100 RX{Receiver}: current signal {Freq:F3} disappeared; scanning before dwell expiry",
                    rx + 1, currentMHz);

            var available = candidates.Where(sig =>
                // Include signal bandwidth in the beacon exclusion, and
                // avoid all other active receivers (not just RX1/RX2).
                Math.Abs(sig.frequency - 10491.5) > 0.10 + sig.sr / 2.0 &&
                !AutoScanCandidateOccupiedByOther(rx, sig) &&
                // A station must be different from the one we are watching.
                Math.Abs(sig.frequency - currentMHz) >
                    Math.Max(0.10, sig.sr / 2.0 + 0.05))
                .OrderBy(sig => sig.frequency).ToList();

            if (available.Count == 0)
            {
                SetAutoScanState(rx, signalGone ? "SIGNAL GONE - SEARCHING" : "NO OTHER STATION");
                return;
            }

            // Advance through frequencies, wrapping to the first candidate.
            var selected = available.FirstOrDefault(sig => sig.frequency > currentMHz + 0.05);
            if (selected.frequency <= 0) selected = available[0];
            uint freqKHz = Convert.ToUInt32(Math.Round(selected.frequency * 1000.0));
            uint srKs = Convert.ToUInt32(Math.Round(selected.sr * 1000.0));
            decimal mhz = freqKHz / 1000M;
            if (mhz < freqInputs[rx].Minimum || mhz > freqInputs[rx].Maximum ||
                srKs < srInputs[rx].Minimum || srKs > srInputs[rx].Maximum)
            {
                SetAutoScanState(rx, "INVALID SR");
                return;
            }

            freqInputs[rx].Value = mhz;
            srInputs[rx].Value = srKs;
            rotationFrequencyMHz[rx] = selected.frequency;
            rotationStartedUtc[rx] = now;
            lastAutoFrequency[rx] = selected.frequency;
            lastAutoTune[rx] = now;
            srFollow.Reset(rx);
            Serilog.Log.Information("QO100 RX{Receiver} rotating to {Freq:F3} MHz / {Sr} kS for 30s",
                rx + 1, selected.frequency, srKs);
            SetAutoScanState(rx, "ROTATE TUNING");
            Tune(rx);
        }

        // ---- Auto Scan per receiver: ALL / WIDE (1 MS and above) / NARROW (500 kS and below),
        //      so e.g. E-H scan the wide signals while others take the narrow ones.
        private int[] autoScanBand;


        internal int AutoScanBand(int rx)
        {
            if (autoScanBand == null)
            {
                try { autoScanBand = new opentuner.Utilities.SettingsManager<AutoScanBandSettings>("autoscan_band").LoadSettings(new AutoScanBandSettings()).band; }
                catch { }
                if (autoScanBand == null || autoScanBand.Length < GlobalDefines.MaxReceivers)
                {
                    var fresh = new int[GlobalDefines.MaxReceivers];
                    if (autoScanBand != null) Array.Copy(autoScanBand, fresh, Math.Min(autoScanBand.Length, fresh.Length));
                    autoScanBand = fresh;
                }
            }
            int b = rx >= 0 && rx < autoScanBand.Length ? autoScanBand[rx] : 0;
            return b < 0 || b > 2 ? 0 : b;
        }

        private int[] rotateSeconds;

        /// <summary>ROTATE's period for a receiver: 30, 60 or 120 s.</summary>
        internal int RotateSeconds(int rx)
        {
            if (rotateSeconds == null)
            {
                try { rotateSeconds = new opentuner.Utilities.SettingsManager<AutoScanBandSettings>("autoscan_band").LoadSettings(new AutoScanBandSettings()).rotate; }
                catch { }
                var fresh = new int[GlobalDefines.MaxReceivers];
                for (int i = 0; i < fresh.Length; i++)
                    fresh[i] = rotateSeconds != null && i < rotateSeconds.Length && (rotateSeconds[i] == 60 || rotateSeconds[i] == 120) ? rotateSeconds[i] : 30;
                rotateSeconds = fresh;
            }
            return rx >= 0 && rx < rotateSeconds.Length ? rotateSeconds[rx] : 30;
        }

        internal void SetRotateSeconds(int rx, int seconds)
        {
            RotateSeconds(0);
            if (rx < 0 || rx >= rotateSeconds.Length) return;
            rotateSeconds[rx] = seconds == 60 || seconds == 120 ? seconds : 30;
            AutoScanBand(0);
            try { new opentuner.Utilities.SettingsManager<AutoScanBandSettings>("autoscan_band").SaveSettings(new AutoScanBandSettings { band = autoScanBand, rotate = rotateSeconds }); }
            catch { }
            Serilog.Log.Information("Rotate RX {Rx}: every {Seconds} s", (char)('A' + rx), rotateSeconds[rx]);
        }

        internal void SetAutoScanBand(int rx, int band)
        {
            AutoScanBand(0);
            if (rx < 0 || rx >= autoScanBand.Length) return;
            autoScanBand[rx] = band;
            RotateSeconds(0);
            try { new opentuner.Utilities.SettingsManager<AutoScanBandSettings>("autoscan_band").SaveSettings(new AutoScanBandSettings { band = autoScanBand, rotate = rotateSeconds }); }
            catch { }
            Serilog.Log.Information("Auto Scan RX {Rx}: scans for {Band}", (char)('A' + rx), ModernBatcSpectrumPass.BandNames[band]);
        }

        private bool AutoScanBandAllows(int rx, signal.Sig sig)
        {
            switch (AutoScanBand(rx))
            {
                case 1: return sig.sr >= 0.9f;      // WIDE: 1 MS and above
                case 2: return sig.sr <= 0.6f;      // NARROW: 500 kS and below
                default: return true;
            }
        }

        private bool AutoScanCandidateOccupiedByOther(int receiver, signal.Sig candidate)
        {
            // Four independent tuners may be listening to different signals.
            // Reserve every other receiver's confirmed lock, and any frequency
            // assigned by Auto Scan or 30-second rotation, while it is active.
            for (int other = 0; other < ModernReceiverCount; other++)
            {
                if (other == receiver) continue;
                if (lastData[other] != null && lastData[other].demod_locked &&
                    lastData[other].frequency > 0)
                {
                    double lockedMHz = lastData[other].frequency / 1000.0;
                    double lockedSrMHz = lastData[other].symbol_rate / 1000.0;
                    double guardMHz = Math.Max(0.10, (candidate.sr + lockedSrMHz) / 2.0 + 0.05);
                    if (Math.Abs(candidate.frequency - lockedMHz) < guardMHz) return true;
                }
                if (autoScanEnabled[other] != null && autoScanEnabled[other].Checked &&
                    lastAutoTune[other] != DateTime.MinValue && lastAutoFrequency[other] > 0)
                {
                    double otherSrMHz = (double)srInputs[other].Value / 1000.0;
                    double guardMHz = Math.Max(0.10, (candidate.sr + otherSrMHz) / 2.0 + 0.05);
                    if (Math.Abs(candidate.frequency - lastAutoFrequency[other]) < guardMHz) return true;
                }
            }
            return false;
        }

        internal void ModernAutoScanChanged(int receiver, bool enabled)
        {
            if (receiver < 0 || receiver >= MaxRx) return;
            srFollow.Reset(receiver);
            noLockSince[receiver] = DateTime.MinValue;
            spectrumMissingSince[receiver] = DateTime.MinValue;
            rotationStartedUtc[receiver] = DateTime.MinValue;
            rotationFrequencyMHz[receiver] = 0;
            lastAutoTune[receiver] = DateTime.MinValue;
            lastAutoFrequency[receiver] = 0;
            // Force refresh even if the previous cached state was identical.
            autoScanState[receiver] = "";
            SetAutoScanState(receiver, enabled ? "ARMED" : "OFF");
            if (enabled)
            {
                lastAutoScanCheck = DateTime.MinValue;
                if (autoScanTimer != null && !autoScanTimer.Enabled) autoScanTimer.Start();
                AutoScanTick();
            }
        }

        private void SetAutoScanState(int receiver, string state)
        {
            if (receiver < 0 || receiver >= MaxRx) return;
            if (autoScanState[receiver] == state) return;
            autoScanState[receiver] = state;
            CheckBox cb = autoScanEnabled[receiver];
            Label label = autoScanStatusLabels[receiver];
            if (label != null && !label.IsDisposed)
                label.Text = state;
            Serilog.Log.Information("QO100 scan RX{Receiver}: {State}", receiver + 1, state);
        }

        private static bool IsVideoRenderer(Control control)
        {
            return control is LibVLCSharp.WinForms.VideoView ||
                   control is FlyleafLib.Controls.WinForms.FlyleafHost ||
                   control is PictureBox;
        }

        // The players and their overlays (info bar, volume) were moved from the
        // backend's panels into the receiver cards, so the backend's own
        // disconnect cleanup no longer finds them. Remove and dispose them
        // here; otherwise the first connection's info bar stayed in the card,
        // and after reconnecting the new one never showed any information.
        private void ReleaseAdoptedVideoControls()
        {
            foreach (Control c in arrangedVideoControls.ToArray())
            {
                try
                {
                    if (c.Parent != null) c.Parent.Controls.Remove(c);
                    if (!c.IsDisposed) c.Dispose();
                }
                catch (Exception ex)
                {
                    Serilog.Log.Warning(ex, "Releasing an old video control ({Type})", c.GetType().Name);
                }
            }
            Serilog.Log.Information("Released {Count} video controls from the previous connection", arrangedVideoControls.Count);
            arrangedVideoControls.Clear();
        }

        private void RemoveStaleOverlays(Control host, Control[] current)
        {
            // Nothing known about the current player yet: leave everything alone.
            if (current == null || current.Length == 0) return;
            HashSet<Control> keep = new HashSet<Control>(current.Where(c => c != null));
            foreach (Control c in host.Controls.Cast<Control>().ToArray())
            {
                if (keep.Contains(c) || !(c is StreamInfoContainer || c is VolumeInfoContainer)) continue;
                try
                {
                    host.Controls.Remove(c);
                    arrangedVideoControls.Remove(c);
                    c.Dispose();
                    Serilog.Log.Information("Removed an old {Type} from {Host}", c.GetType().Name, host.Name);
                }
                catch (Exception ex)
                {
                    Serilog.Log.Warning(ex, "Removing an old video overlay");
                }
            }
        }

        internal void AdoptVideoControls()
        {
            for (int i = 0; i < Math.Min(MaxRx, visibleTuners); i++)
            {
                Control[] controls = backend.BackendTakeVideoControls(i);
                if (controls == null) continue;

                Control renderer = null;
                bool needsReorder = false;
                List<Control> overlays = new List<Control>();

                foreach (Control c in controls)
                {
                    if (c == null || c.IsDisposed) continue;

                    if (c.Parent != videoHosts[i])
                    {
                        videoHosts[i].Controls.Add(c);
                        needsReorder = true;
                    }
                    // Avoid forcing native video HWND z-order updates every
                    // 300 ms. Reorder only when a new renderer/overlay appears.
                    if (arrangedVideoControls.Add(c))
                        needsReorder = true;

                    if (IsVideoRenderer(c))
                    {
                        renderer = c;
                        c.Dock = DockStyle.Fill;
                        c.Visible = true;
                    }
                    else
                    {
                        // StreamInfoContainer and VolumeInfoContainer are overlays from the
                        // legacy player. They must retain their own size/location. Docking
                        // them Fill was covering the entire video surface while audio played.
                        if (c.Dock == DockStyle.Fill)
                            c.Dock = DockStyle.None;
                        overlays.Add(c);
                    }
                }

                // An info / volume bar from an earlier player for this receiver (the player is
                // set up again e.g. when RX C/D start) must go, or the bars stack up above the
                // video ("double bar" in v1.7.0).
                RemoveStaleOverlays(videoHosts[i], backend.BackendCurrentOverlays(i));

                if (needsReorder)
                {
                    if (renderer != null)
                        renderer.SendToBack();

                    foreach (Control overlay in overlays)
                        overlay.BringToFront();
                }
            }
        }

        // ---- CONNECT pulse: a gentle glow while the receiver is ready but not
        // connected, so it is obvious CONNECT still needs pressing. Purely
        // visual; the button state itself is still driven by the hardware.
        private Timer connectPulseTimer;

        private void UpdateConnectPulse(bool on)
        {
            if (on)
            {
                if (connectPulseTimer == null)
                {
                    connectPulseTimer = new Timer { Interval = 50 };
                    connectPulseTimer.Tick += delegate { PulseConnectButton(); };
                }
                if (!connectPulseTimer.Enabled) connectPulseTimer.Start();
            }
            else if (connectPulseTimer != null && connectPulseTimer.Enabled)
            {
                connectPulseTimer.Stop();
            }
        }

        private void PulseConnectButton()
        {
            if (connectButton == null || connectButton.IsDisposed || renderedButtonState != ReceiverButtonState.Ready)
            {
                if (connectPulseTimer != null) connectPulseTimer.Stop();
                return;
            }
            double phase = (Environment.TickCount & int.MaxValue) % 1600 / 1600.0;
            double k = 0.5 - 0.5 * Math.Cos(phase * 2 * Math.PI);     // 0..1..0 every 1.6 s
            Color glow = BlendColour(Accent, Color.FromArgb(130, 205, 255), k * 0.75);
            connectButton.BackColor = glow;
            connectButton.FlatAppearance.MouseOverBackColor = glow;
            connectButton.FlatAppearance.MouseDownBackColor = glow;
            connectButton.FlatAppearance.BorderColor = BlendColour(Accent, Color.White, k * 0.7);
        }

        private static Color BlendColour(Color a, Color b, double t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return Color.FromArgb(
                (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t),
                (int)(a.B + (b.B - a.B) * t));
        }

        private void RefreshConnectionState()
        {
            // RESET is a short safety cooldown, not a discovery lock. A missed
            // ping must not permanently prevent connecting to a working PicoTuner.
            // Availability is evaluated independently by picoProbeAvailable.
            if (picoResetPending && picoResetAt != DateTime.MinValue &&
                (DateTime.UtcNow - picoResetAt).TotalSeconds >= 5)
            {
                picoResetPending = false;
                Serilog.Log.Information("[PICO-PROBE] Reset cooldown finished; availability={Available}; connection can recover", picoProbeAvailable);
            }
            bool resetting = picoResetPending;
            bool initialised = backend.BackendSourceInitialised;
            bool live = initialised && backend.BackendTransportConnected;
            bool connected = initialised && live;
            bool offline = initialised && !live;
            bool picoSelected = sourceCombo != null && sourceCombo.SelectedItem != null &&
                sourceCombo.SelectedItem.ToString().IndexOf("WinterHill", StringComparison.OrdinalIgnoreCase) >= 0;
            // An ICMP probe is meaningful only for a WinterHill/PicoTuner
            // Ethernet source. A MiniTiouner USB (and Longmynd) has no ping
            // target: its hardware/driver is validated by Initialize() when
            // the operator presses CONNECT. Never trap USB sources in WAITING.
            // Preserve the existing fail-closed ping requirement for Ethernet.
            bool detected = !string.IsNullOrWhiteSpace(picoProbeHost) && picoProbeAvailable;
            bool sourceReady = sourceCombo != null && sourceCombo.SelectedIndex >= 0 &&
                (!picoSelected || detected);
            bool ready = sourceReady && !resetting && !switchingConnection &&
                !connectRequested && !initialised;
            string diagnostic = string.Format("initialised={0} transport={1} reset={2} switching={3} request={4} ready={5} source={6}", initialised, live, resetting, switchingConnection, connectRequested, ready, sourceCombo != null ? sourceCombo.SelectedIndex : -1);
            if (diagnostic != lastConnectionDiagnostic)
            {
                lastConnectionDiagnostic = diagnostic;
                Serilog.Log.Information("[CONNECT-DIAG] State changed: {State}", diagnostic);
            }

            // Set the colours explicitly; a FlatStyle.Flat button does not
            // reliably change its background when Enabled becomes false.
            Color grey = Color.FromArgb(75, 84, 95);
            Color greyBorder = Color.FromArgb(108, 119, 131);
            connectButtonAllowed = (ready || connected || offline) && !switchingConnection && !resetting;
            ReceiverButtonState desired = connected ? ReceiverButtonState.Connected :
                resetting ? ReceiverButtonState.Resetting :
                connectRequested ? ReceiverButtonState.Connecting :
                offline ? ReceiverButtonState.Offline :
                ready ? ReceiverButtonState.Ready : ReceiverButtonState.Waiting;
            if (connectButton != null && renderedButtonState != desired)
            {
                ReceiverButtonState? previous = renderedButtonState;
                renderedButtonState = desired;
                Color background = desired == ReceiverButtonState.Connected ? Color.FromArgb(17, 91, 59) :
                    desired == ReceiverButtonState.Ready ? Accent : grey;
                connectButton.Text = desired == ReceiverButtonState.Connected ? "CONNECTED" :
                    desired == ReceiverButtonState.Ready ? "CONNECT" :
                    desired == ReceiverButtonState.Connecting ? "CONNECTING" :
                    desired == ReceiverButtonState.Resetting ? "RESETTING" :
                    desired == ReceiverButtonState.Offline ? "OFFLINE" : "WAITING";
                // Keep Enabled true to retain white text in WinForms; the same
                // state is checked by ToggleConnection on every click.
                connectButton.Enabled = true;
                connectButton.UseVisualStyleBackColor = false;
                connectButton.BackColor = background;
                connectButton.ForeColor = Color.White;
                connectButton.FlatAppearance.MouseOverBackColor = background;
                connectButton.FlatAppearance.MouseDownBackColor = background;
                connectButton.FlatAppearance.BorderColor = desired == ReceiverButtonState.Connected ?
                    Color.FromArgb(38, 140, 86) :
                    desired == ReceiverButtonState.Ready ? Accent : greyBorder;
                connectButton.Invalidate();
                Serilog.Log.Information("[CONNECT-STATE] {Old} -> {New}; host={Host}; probe={Probe}; live={Live}",
                    previous, desired, picoProbeHost, picoProbeAvailable, live);
            }
            UpdateConnectPulse(desired == ReceiverButtonState.Ready);
            if (connectButton != null)
                connectButton.Cursor = connectButtonAllowed ? Cursors.Hand : Cursors.Default;

            connectionPill.Enabled = !resetting && !switchingConnection;
            connectionPill.Cursor = connectionPill.Enabled ? Cursors.Hand : Cursors.Default;
            if (resetting)
            {
                connectionPill.Text = "RESETTING";
                connectionPill.ForeColor = Color.FromArgb(210, 216, 223);
                connectionPill.BackColor = grey;
                connectionPill.FlatAppearance.BorderColor = greyBorder;
            }
            else if (connected)
            {
                connectRequested = false;
                connectionPill.Text = "● CONNECTED";
                connectionPill.ForeColor = Green;
                connectionPill.BackColor = Color.FromArgb(17, 56, 44);
                connectionPill.FlatAppearance.BorderColor = Color.FromArgb(38, 112, 83);
            }
            else if (offline)
            {
                connectionPill.Text = "● OFFLINE";
                connectionPill.ForeColor = Color.FromArgb(210, 216, 223);
                connectionPill.BackColor = grey;
                connectionPill.FlatAppearance.BorderColor = greyBorder;
            }
            else if (connectRequested)
            {
                connectionPill.Text = "CONNECTING";
                connectionPill.ForeColor = Muted;
                connectionPill.BackColor = grey;
                connectionPill.FlatAppearance.BorderColor = greyBorder;
            }
            else
            {
                connectionPill.Text = "READY";
                connectionPill.ForeColor = Muted;
                connectionPill.BackColor = Surface2;
                connectionPill.FlatAppearance.BorderColor = Border;
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (picoPollTimer != null) { picoPollTimer.Dispose(); picoPollTimer = null; }
            if (uiTimer != null) uiTimer.Stop();
            if (autoScanTimer != null) { autoScanTimer.Stop(); autoScanTimer.Dispose(); }
            if (channelScanTimer != null) { channelScanTimer.Stop(); channelScanTimer.Dispose(); }
            if (guideTimer != null) { guideTimer.Stop(); guideTimer.Dispose(); }
            try { batcSpectrum?.Close(); } catch { }
            System.Threading.Interlocked.Increment(ref picoProbeGeneration);
            backend.BackendSourceData -= BackendSourceData;
            backend.BackendShutdown();
            backend.Dispose();
            base.OnFormClosed(e);
        }

        private Panel Card() { return new Panel { BackColor = Surface, ForeColor = Text }; }
        private Button FlatButton(string text, bool active)
        {
            Button b = new Button { Text = text, FlatStyle = FlatStyle.Flat, BackColor = active ? Accent : Surface2, ForeColor = Text, Font = new Font("Segoe UI Semibold", 9f), Cursor = Cursors.Hand };
            b.FlatAppearance.BorderColor = active ? Accent : Border; b.FlatAppearance.BorderSize = 1; return b;
        }
    }
}