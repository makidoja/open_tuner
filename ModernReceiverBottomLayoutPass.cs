using System;
using System.Collections.Generic;
using System.Linq;
using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Windows.Forms;
using opentuner.MediaSources;

namespace opentuner
{
    internal static class ModernReceiverBottomLayoutPass
    {
        // Apply() runs on every form/controls Resize event. Creating a new Font per
        // control on each pass leaked GDI font handles (the replaced fonts were never
        // disposed). Fonts are immutable, so one shared instance per family/size is
        // safe to assign to any number of controls. UI thread only.
        private static readonly Dictionary<string, Font> FontCache = new Dictionary<string, Font>();
        private static readonly bool[] statusLayoutLogged = new bool[GlobalDefines.MaxReceivers];
        private static readonly HashSet<Button> fullscreenPainted = new HashSet<Button>();

        // Four corner brackets, centred, drawn over the button face (inside its 1 px border).
        private static void PaintFullscreenIcon(object sender, PaintEventArgs e)
        {
            Button b = sender as Button;
            if (b == null) return;
            Rectangle face = new Rectangle(1, 1, b.Width - 2, b.Height - 2);
            using (SolidBrush back = new SolidBrush(b.BackColor))
                e.Graphics.FillRectangle(back, face);

            int w = Math.Min(16, b.Width - 10), h = Math.Min(12, b.Height - 10);
            int left = (b.Width - w) / 2, top = (b.Height - h) / 2;
            int right = left + w, bottom = top + h, arm = 4;
            System.Drawing.Drawing2D.SmoothingMode old = e.Graphics.SmoothingMode;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
            using (Pen pen = new Pen(b.Enabled ? Text : Muted, 2f))
            {
                e.Graphics.DrawLines(pen, new[] { new Point(left, top + arm), new Point(left, top), new Point(left + arm, top) });
                e.Graphics.DrawLines(pen, new[] { new Point(right - arm, top), new Point(right, top), new Point(right, top + arm) });
                e.Graphics.DrawLines(pen, new[] { new Point(left, bottom - arm), new Point(left, bottom), new Point(left + arm, bottom) });
                e.Graphics.DrawLines(pen, new[] { new Point(right - arm, bottom), new Point(right, bottom), new Point(right, bottom - arm) });
            }
            e.Graphics.SmoothingMode = old;
        }

        private static Font CachedFont(string family, float size)
        {
            string key = family + "|" + size.ToString(CultureInfo.InvariantCulture);
            Font font;
            if (!FontCache.TryGetValue(key, out font))
            {
                font = new Font(family, size);
                FontCache[key] = font;
            }
            return font;
        }

        private static bool attached;
        private static readonly HashSet<Panel> observedReceiverPanels = new HashSet<Panel>();
        private static bool applyingLayout;
        // 5-8 receivers: tiles (a one-line header, no tuning panel).
        private static bool tileMode;
        private static ModernConceptForm layoutForm;
        private static readonly HashSet<Control> tileClickHooked = new HashSet<Control>();
        private static readonly Label[] tileMer = new Label[GlobalDefines.MaxReceivers];
        private static readonly Color Text = Color.FromArgb(242, 247, 252);
        private static readonly Color Muted = Color.FromArgb(142, 165, 190);
        private static readonly Panel[] infoTabs = new Panel[GlobalDefines.MaxReceivers];
        private static readonly Panel[,] infoPages = new Panel[GlobalDefines.MaxReceivers, 5];
        private static readonly Button[,] tabButtons = new Button[GlobalDefines.MaxReceivers, 5];
        private static readonly Label[] pidLabels = new Label[GlobalDefines.MaxReceivers];
        private static readonly TsBitrateGraph[] tsGraphs = new TsBitrateGraph[GlobalDefines.MaxReceivers];
        private static readonly ModernSignalMeterPanel[] signalPanels = new ModernSignalMeterPanel[GlobalDefines.MaxReceivers];
        private static readonly DateTime[] lastTsSample = new DateTime[GlobalDefines.MaxReceivers];
        private static readonly Label[] currentFreq = new Label[GlobalDefines.MaxReceivers];
        private static readonly Label[] currentMer = new Label[GlobalDefines.MaxReceivers];
        private static readonly Label[] currentMargin = new Label[GlobalDefines.MaxReceivers];
        private static readonly Panel[] currentMerBar = new Panel[GlobalDefines.MaxReceivers];
        private static readonly Panel[] currentMarginBar = new Panel[GlobalDefines.MaxReceivers];
        private static readonly Label[,] dataLabels = new Label[GlobalDefines.MaxReceivers, 8];

        public static void Attach(ModernConceptForm form)
        {
            if (attached || form == null) return;
            attached = true;

            form.Shown += delegate
            {
                Apply(form);
                HookInfoTelemetry(form);
                form.Resize += delegate { Apply(form); };
            };
        }

        /// <summary>After the receiver count changes (e.g. PicoTuner 4 RX to SDRplay 2 RX before connecting):
        /// switching the layout restores the controls' original bounds after this pass had run, so lay them out again.</summary>
        internal static void Relayout(ModernConceptForm form)
        {
            if (form == null || form.IsDisposed || !form.Visible) return;   // before Shown: the pass's own first run does it
            Apply(form);
            if (form.IsHandleCreated) form.BeginInvoke((Action)(() => Apply(form)));   // once the docking has settled
        }

        private static void Apply(ModernConceptForm form)
        {
            if (form == null || form.IsDisposed || applyingLayout) return;
            applyingLayout = true;
            tileMode = form.TileMode;
            layoutForm = form;
            try
            {
            for (int tuner = 0; tuner < GlobalDefines.MaxReceivers; tuner++)
            {
                Panel tunerBox = FindByName<Panel>(form, "ModernTunerControlBox" + tuner);
                if (tunerBox == null || tunerBox.Parent == null) continue;

                Panel controls = tunerBox.Parent as Panel;
                if (controls == null) continue;
                if (observedReceiverPanels.Add(controls))
                    controls.Resize += delegate { Apply(form); };

                bool compact4 = form.ModernReceiverCount >= 4;
                // In 4 RX the tuning box is content-sized, not a percentage
                // of the sidebar. First lay out the two rows and TUNE button;
                // then set its height from the lowest visible control.
                tunerBox.Size = compact4
                    ? new Size(Math.Max(185, controls.ClientSize.Width - 8), 138)
                    : new Size(188, 144);
                tunerBox.Anchor = compact4 ? AnchorStyles.Left | AnchorStyles.Top :
                    AnchorStyles.Right | AnchorStyles.Bottom;
                LayoutTunerBox(tunerBox, tuner, compact4);

                if (compact4)
                {
                    Button tune = FindButtonExact(tunerBox, "TUNE");
                    int contentBottom = tune != null ? tune.Bottom : 46;
                    foreach (Control child in tunerBox.Controls)
                        if (child.Visible && !(child is Label))
                            contentBottom = Math.Max(contentBottom, child.Bottom);
                    int tunerHeight = contentBottom + 7;
                    if (tunerBox.Height != tunerHeight)
                        tunerBox.Height = tunerHeight;
                    // The information tabs fill *everything* above the box.
                    int top = Math.Max(4, controls.ClientSize.Height - tunerHeight - 4);
                    tunerBox.Location = new Point(4, top);
                }
                else
                {
                    tunerBox.Location = new Point(
                        Math.Max(260, controls.ClientSize.Width - tunerBox.Width - 4),
                        Math.Max(4, controls.ClientSize.Height - tunerBox.Height - 4));
                }
                LayoutReceiverStatusAndButtons(controls, tunerBox, tuner, compact4);
                tunerBox.BringToFront();
            }
            }
            finally { applyingLayout = false; }
        }

        private static void LayoutTunerBox(Panel box, int tuner, bool compact4)
        {
            // Fixed receiver A/B/C/D is determined by its card position.
            // FREQ | LO above one compact SR selector; small TUNE below.
            // Reposition the original controls, preserving event handlers.
            Panel freq = FindByName<Panel>(box, "ModernFrequencyBorder" + tuner);
            ComboBox sr = FindByName<ComboBox>(box, "ModernSrCombo" + tuner);
            ComboBox rf = FindByName<ComboBox>(box, "ModernRfInput" + tuner);
            Panel lo = FindByName<Panel>(box, "ModernLoBorder" + tuner);
            CheckBox loEnabled = FindByName<CheckBox>(box, "ModernLoEnabled" + tuner);
            Button tune = FindButtonExact(box, "TUNE");
            Button scan = FindByName<Button>(box, "ModernScanButton" + tuner);

            int left = compact4 ? 7 : 9;
            int full = Math.Max(100, box.ClientSize.Width - left * 2);
            if (compact4)
            {
                int gap = 8;
                // Fixed-width columns sized for values like "10491.500" / "RF A",
                // instead of stretching each field to half the card width.
                const int FieldWidth = 104;
                int half = Math.Min(FieldWidth, (full - gap) / 2);
                int right = left + half + gap;
                int fieldHeight = 27;

                foreach (Control child in box.Controls)
                {
                    Label caption = child as Label;
                    if (caption == null) continue;
                    int x, y;
                    string labelText;
                    switch ((caption.Text ?? "").Trim())
                    {
                        case "FREQ": x = left; y = 5; labelText = "FREQ"; break;
                        case "LO FREQ":
                        case "LO": x = right; y = 5; labelText = "LO"; break;
                        case "SR": x = left; y = 51; labelText = "SR"; break;
                        case "TUNER":
                        case "RF INPUT": x = right; y = 51; labelText = "RF INPUT"; break;
                        default:
                            caption.Visible = false;
                            continue;
                    }
                    caption.Text = labelText;
                    caption.Bounds = new Rectangle(x, y, half, 13);
                    caption.Font = CachedFont("Segoe UI Semibold", 7.5f);
                    caption.ForeColor = Muted;
                    caption.Visible = true;
                }

                if (freq != null)
                {
                    freq.Bounds = new Rectangle(left, 19, half, fieldHeight);
                    StyleEntry(freq, 9.5f);
                }
                if (lo != null)
                {
                    lo.Bounds = new Rectangle(right, 19, half, fieldHeight);
                    StyleEntry(lo, 9.5f);
                }
                if (loEnabled != null) loEnabled.Visible = false;   // LO 0 = no offset
                if (sr != null)
                {
                    // Make the SR selector the same compact native flat combo
                    // used throughout the interface (not a stretched field).
                    sr.Bounds = new Rectangle(left, 65, half, fieldHeight);
                    sr.DropDownStyle = ComboBoxStyle.DropDownList;
                    sr.FlatStyle = FlatStyle.Flat;
                    sr.BackColor = Color.FromArgb(18, 38, 60);
                    sr.ForeColor = Text;
                    sr.IntegralHeight = false;
                    sr.Font = CachedFont("Segoe UI Semibold", 8f);
                    sr.BringToFront();
                }
                // Each fixed receiver (A-D) has its own physical RF input A/B.
                // Keep that hardware selection separate from the pane title.
                if (rf != null)
                {
                    rf.Bounds = new Rectangle(right, 65, half, fieldHeight);
                    rf.DropDownStyle = ComboBoxStyle.DropDownList;
                    rf.FlatStyle = FlatStyle.Flat;
                    rf.BackColor = Color.FromArgb(18, 38, 60);
                    rf.ForeColor = Text;
                    rf.Font = CachedFont("Segoe UI Semibold", 8f);
                    // When themed button proxy exists, keep the native white
                    // Windows ComboBox hidden behind the dark themed button.
                    rf.Visible = box.Controls["ModernRfButton" + tuner] == null;
                }
                // The two top receiver panes can use dark selector proxies.
                // Give them the full control height and explicitly align them
                // with SR/RF fields after every responsive layout pass.
                foreach (string key in new string[] {
                    "ModernSrButton" + tuner, "ModernRfButton" + tuner })
                {
                    Control proxy = box.Controls[key];
                    ComboBox native = key.StartsWith("ModernSrButton") ? sr : rf;
                    if (proxy == null || native == null) continue;
                    proxy.Bounds = new Rectangle(native.Left, native.Top, native.Width, 30);
                    proxy.Font = CachedFont("Segoe UI Semibold", 8f);
                    Button button = proxy as Button;
                    if (button != null)
                    {
                        button.Padding = new Padding(5, 0, 3, 0);
                        button.TextAlign = ContentAlignment.MiddleLeft;
                    }
                    proxy.BringToFront();
                }
                if (tune != null)
                {
                    // TUNE sits on the bottom row beside RF INPUT, so the box is only
                    // two rows tall and the information tabs above get the space.
                    int tuneX = Math.Min(right + half + gap, left + full - 70);
                    tune.Bounds = new Rectangle(tuneX, 65, 70, 30);
                    tune.Font = CachedFont("Segoe UI Semibold", 8f);
                    tune.BringToFront();
                    // SCAN above TUNE, beside LO.
                    if (scan != null)
                    {
                        scan.Bounds = new Rectangle(tuneX, 19, 70, fieldHeight);
                        scan.Font = CachedFont("Segoe UI Semibold", 8f);
                        scan.Visible = true;
                        scan.BringToFront();
                    }
                }
                return;
            }
            // PicoTuner/two-receiver compact layout (top to bottom):
            // Frequency, LO frequency + enable, SR | RF input, small Tune.
            // Only rearrange existing controls; keep hardware callbacks.
            foreach (Control child in box.Controls)
                if (child is Label) child.Visible = false;
            int gap2 = 7;
            int half2 = (full - gap2) / 2;
            int right2 = left + half2 + gap2;
            if (freq != null)
            {
                freq.Bounds = new Rectangle(left, 6, full, 26);
                StyleEntry(freq, 10f);
            }
            if (lo != null)
            {
                lo.Bounds = new Rectangle(left, 37, full, 26);
                StyleEntry(lo, 10f);
            }
            if (loEnabled != null) loEnabled.Visible = false;   // LO 0 = no offset
            if (sr != null)
            {
                sr.Bounds = new Rectangle(left, 69, half2, 29);
                sr.Font = CachedFont("Segoe UI Semibold", 8.5f);
                sr.Visible = box.Controls["ModernSrButton" + tuner] == null;
            }
            if (rf != null)
            {
                rf.Bounds = new Rectangle(right2, 69, half2, 29);
                rf.Font = CachedFont("Segoe UI Semibold", 8.5f);
                rf.Visible = box.Controls["ModernRfButton" + tuner] == null;
            }
            // The dark selector proxies must follow both the size and the
            // position of the native combos, not their old stacked bounds.
            foreach (string key in new string[] {
                "ModernSrButton" + tuner, "ModernRfButton" + tuner })
            {
                Control proxy = box.Controls[key];
                ComboBox native = key.StartsWith("ModernSrButton") ? sr : rf;
                if (proxy == null || native == null) continue;
                proxy.Bounds = new Rectangle(native.Left, native.Top, native.Width, 29);
                proxy.Font = CachedFont("Segoe UI Semibold", 8.5f);
                proxy.Visible = true;
                proxy.BringToFront();
            }
            if (tune != null)
            {
                tune.Bounds = new Rectangle(left + full - 70, 110, 70, 25);
                tune.Font = CachedFont("Segoe UI Semibold", 8f);
                tune.BringToFront();
                if (scan != null)
                {
                    scan.Bounds = new Rectangle(left + full - 146, 110, 70, 25);
                    scan.Font = CachedFont("Segoe UI Semibold", 8f);
                    scan.Visible = true;
                    scan.BringToFront();
                }
            }
        }

        private static void LayoutReceiverStatusAndButtons(Panel controls, Panel tunerBox, int tuner, bool compact4)
        {
            Panel header = FindByName<Panel>(controls.Parent, "ModernReceiverHeader" + tuner);
            if (header != null)
            {
                // Preserve the controls' existing event handlers and state:
                // only their visual parent and bounds change.
                // On subsequent layouts the controls already live inside
                // the header. Search there first so window resize keeps all
                // controls aligned without moving them back to the old strip.
                // Search the entire card by stable control identity: after
                // switching layouts some controls have already been moved
                // into the header while others remain in the sidebar.
                Control root = controls.Parent;
                Label volIcon = FindByName<Label>(root, "ModernReceiverSpeaker" + tuner);
                TrackBar volume = FindByName<TrackBar>(root, "ModernReceiverVolume" + tuner);
                Button mute = FindByName<Button>(root, "ModernReceiverMute" + tuner);
                Button record = FindByName<Button>(root, "ModernReceiverRecord" + tuner);
                Button snapshot = FindByName<Button>(root, "ModernReceiverSnapshot" + tuner);
                Button udp = FindByName<Button>(root, "ModernReceiverUdp" + tuner);
                Button fullscreen = FindByName<Button>(root, "ModernReceiverFullscreen" + tuner);
                Label locked = FindByName<Label>(root, "ModernReceiverLock" + tuner);
                Label service = FindByName<Label>(root, "ModernReceiverService" + tuner);
                foreach (Control item in new Control[] {
                    volIcon, volume, mute, record, snapshot, udp, fullscreen, locked, service })
                {
                    if (item != null && item.Parent != header)
                        header.Controls.Add(item);
                }

                if (tileMode)
                {
                    LayoutTileHeader(header, tuner, volIcon, volume, record, snapshot, udp, fullscreen, locked, service);
                    LayoutTileDetails(controls, tunerBox, header, tuner);
                    return;   // no tuning panel in a tile: its details are on the top panel's tabs
                }
                if (tileMer[tuner] != null) tileMer[tuner].Visible = false;
                if (header.Height != 38) header.Height = 38;
                foreach (Control c in new Control[] { volume, record, snapshot, udp })
                    if (c != null && !c.Visible) c.Visible = true;

                // RX title occupies the first 55px. Reserve at least 65px
                // for service status; the volume slider flexes with width.
                // Narrow header (2 RX on a small or highly scaled screen): use the
                // compact 4-RX sizes so the lock status and callsign stay visible.
                bool tight = compact4 || header.ClientSize.Width < 760;
                bool veryTight = header.ClientSize.Width < 600;
                int titleRight = 0;
                foreach (Control item in header.Controls)
                {
                    Button btn = item as Button;
                    if (btn != null)
                    {
                        // The fullscreen glyph is not in Segoe UI; use Segoe UI Symbol
                        // so it renders properly instead of a substituted dotted glyph.
                        // Its "⛶" text must stay: ModernFullscreenSupport finds it by text.
                        bool isFullscreen = btn == fullscreen;
                        float size = tight ? 7f : 8.5f;
                        if (btn.Font.Name != "Segoe UI Semibold" || Math.Abs(btn.Font.Size - size) > 0.1f)
                            btn.Font = CachedFont("Segoe UI Semibold", size);
                        btn.TextAlign = ContentAlignment.MiddleCenter;
                        btn.Padding = Padding.Empty;
                        // No font renders the "⛶" glyph cleanly here, so draw the icon.
                        // The text must stay "⛶": ModernFullscreenSupport finds it by text.
                        if (isFullscreen && fullscreenPainted.Add(btn))
                            btn.Paint += PaintFullscreenIcon;
                    }
                    Label lbl = item as Label;
                    if (lbl != null && lbl.Name == "ModernReceiverHeaderTitle" + tuner)
                    {
                        // "● A".."● H" (as the tiles and the chat's report buttons), larger,
                        // vertically centred on the button row.
                        string title = "● " + (char)('A' + tuner);
                        if (lbl.Text != title) lbl.Text = title;
                        float size = tight ? 11f : 13f;
                        if (Math.Abs(lbl.Font.Size - size) > 0.1f)
                            lbl.Font = CachedFont("Segoe UI Semibold", size);
                        lbl.AutoSize = false;
                        // Width from the rendered text, so the title is not clipped when
                        // Windows display scaling makes the font larger than at 100%.
                        int titleWidth = TextRenderer.MeasureText(title, lbl.Font).Width + 4;
                        lbl.Bounds = new Rectangle(6, 5, titleWidth, 27);
                        lbl.TextAlign = ContentAlignment.MiddleLeft;
                        lbl.ForeColor = ModernLastHeard.RxColours[tuner];   // the receiver's colour, as the chat's report buttons
                        titleRight = lbl.Right;
                    }
                }
                int x = titleRight + 6;
                // Give the speaker glyph a readable size in both 2-RX and
                // 4-RX headers. Keep its centre aligned with the volume slider.
                int speakerWidth = tight ? 24 : 28;
                if (volIcon != null)
                {
                    volIcon.AutoSize = false;
                    volIcon.Bounds = new Rectangle(x, 5, speakerWidth, 27);
                    volIcon.Text = "";   // drawn speaker (ModernConceptForm.PaintSpeaker)
                    volIcon.TextAlign = ContentAlignment.MiddleCenter;
                }
                x += speakerWidth + 3;
                int volumeWidth = veryTight ? 48 : tight ? 55 : Math.Max(65, Math.Min(125, header.ClientSize.Width - 552));
                // The TrackBar draws its channel and thumb near the top of its bounds, so
                // offset it down to put the thumb on the same centre line as the speaker
                // glyph and the 27 px buttons (y 5..32).
                if (volume != null) volume.Bounds = new Rectangle(x, 7, volumeWidth, 30);
                x += volumeWidth + (tight ? 2 : 5);
                if (mute != null) mute.Visible = false;   // the speaker icon mutes now
                if (record != null) { record.Bounds = new Rectangle(x, 5, tight ? 72 : 89, 27); x += tight ? 74 : 93; }
                // "▣ SNAPSHOT" wrapped onto two lines in the 27 px button, leaving only
                // the glyph visible. Use the word alone (ModernReceiverUiPass finds the
                // button by "SNAPSHOT" and restores whatever text it had after "✓ SAVED").
                if (snapshot != null && snapshot.Text == "▣ SNAPSHOT") snapshot.Text = "SNAPSHOT";
                if (snapshot != null) { snapshot.Bounds = new Rectangle(x, 5, tight ? 72 : 89, 27); x += tight ? 74 : 93; }
                if (udp != null) { udp.Bounds = new Rectangle(x, 5, tight ? 38 : 46, 27); x += tight ? 40 : 50; }
                if (fullscreen != null) { fullscreen.Bounds = new Rectangle(x, 5, tight ? 29 : 34, 27); x += tight ? 31 : 39; }
                // INFO: this receiver's info panel shown / hidden (a bigger picture), on its own.
                Button info = InfoButton(header, tuner);
                if (info != null)
                {
                    info.Visible = true;
                    info.Font = CachedFont("Segoe UI Semibold", tight ? 7f : 8.5f);
                    info.Bounds = new Rectangle(x, 5, tight ? 40 : 46, 27);
                    x += tight ? 42 : 50;
                    ModernConceptForm f = header.FindForm() as ModernConceptForm;
                    bool shown = f == null || !f.InfoHidden(tuner);
                    Color back = shown ? Color.FromArgb(28, 139, 253) : Color.FromArgb(19, 40, 62);
                    if (info.BackColor != back) info.BackColor = back;
                }
                // Lock state follows the controls directly and the service
                // callsign takes all remaining width, so long names fit.
                int lockWidth = tight ? 74 : 86;
                int statusGap = 5;
                int rightPadding = 6;
                int statusLeft = x + 6;
                int serviceLeft = statusLeft + lockWidth + statusGap;
                if (locked != null)
                {
                    locked.Bounds = new Rectangle(statusLeft, 5, lockWidth, 27);
                    locked.TextAlign = ContentAlignment.MiddleCenter;
                    // "● LOCKED" must fit on one line; if it wraps only the dot shows.
                    float lockSize = tight ? 8f : 9f;
                    if (Math.Abs(locked.Font.Size - lockSize) > 0.1f)
                        locked.Font = CachedFont("Segoe UI Semibold", lockSize);
                }
                if (service != null)
                {
                    service.Bounds = new Rectangle(serviceLeft, 5,
                        Math.Max(0, header.ClientSize.Width - serviceLeft - rightPadding), 27);
                    service.TextAlign = ContentAlignment.MiddleLeft;
                    service.AutoEllipsis = true;
                }

                // One-off diagnostic: RX D has been seen with no LOCKED/callsign shown.
                // Record where each receiver's status labels actually ended up.
                if (!statusLayoutLogged[tuner] && header.ClientSize.Width > 0)
                {
                    statusLayoutLogged[tuner] = true;
                    Serilog.Log.Information(
                        "[HEADER-DIAG] RX{Rx} header={HeaderW}x{HeaderH} visible={HeaderVis} x={X} " +
                        "lock(found={LockFound}, parent={LockParent}, bounds={LockBounds}, visible={LockVis}, text={LockText}) " +
                        "service(found={SvcFound}, parent={SvcParent}, bounds={SvcBounds}, visible={SvcVis}, text={SvcText})",
                        (char)('A' + tuner), header.ClientSize.Width, header.ClientSize.Height, header.Visible, x,
                        locked != null, locked != null && locked.Parent != null ? locked.Parent.Name : "-",
                        locked != null ? locked.Bounds.ToString() : "-", locked != null && locked.Visible,
                        locked != null ? locked.Text : "-",
                        service != null, service != null && service.Parent != null ? service.Parent.Name : "-",
                        service != null ? service.Bounds.ToString() : "-", service != null && service.Visible,
                        service != null ? service.Text : "-");
                }
            }

            LayoutInfoTabs(controls, tunerBox, tuner, compact4);
        }

        /// <summary>A tile's header (5-8 receivers, after DH1RK's OpenReceiver). Top line: RX, mute, volume,
        /// record, snapshot, lock, callsign, full screen (the volume, then the buttons, give way on a narrow
        /// tile). Second line, across the top of the video: MER, margin, frequency, SR, MODCOD and codecs.</summary>
        /// <summary>A tile's header: two lines (ModernStreamState puts "OK" / "TS err n" at the end of the second).</summary>
        internal const int TileHeaderHeight = 56, TileLine = 30;

        private static readonly Button[] infoButtons = new Button[GlobalDefines.MaxReceivers];
        private static ToolTip infoTips;

        /// <summary>The header's INFO button (made on first use).</summary>
        private static Button InfoButton(Panel header, int tuner)
        {
            if (tuner < 0 || tuner >= infoButtons.Length) return null;
            Button b = infoButtons[tuner];
            if (b != null && !b.IsDisposed && b.Parent == header) return b;
            b = new Button
            {
                Name = "ModernReceiverInfo" + tuner, Text = "INFO", FlatStyle = FlatStyle.Flat, ForeColor = Color.White,
                BackColor = Color.FromArgb(28, 139, 253), TabStop = false, Cursor = Cursors.Hand, Padding = Padding.Empty,
                TextAlign = ContentAlignment.MiddleCenter
            };
            b.FlatAppearance.BorderColor = Color.FromArgb(37, 67, 94);
            int rx = tuner;
            b.Click += delegate { (header.FindForm() as ModernConceptForm)?.ToggleInfo(rx); };
            if (infoTips == null) infoTips = new ToolTip();
            infoTips.SetToolTip(b, "Show / hide this receiver's info panel (tabs and tune box) for a bigger picture");
            header.Controls.Add(b);
            b.BringToFront();
            infoButtons[tuner] = b;
            return b;
        }

        private static void LayoutTileHeader(Panel header, int tuner, Label volIcon, TrackBar volume, Button record,
            Button snapshot, Button udp, Button fullscreen, Label locked, Label service)
        {
            const int line = TileLine, tileHeight = TileHeaderHeight;
            if (header.Height != tileHeight) header.Height = tileHeight;
            Button infoInTile = InfoButton(header, tuner);
            if (infoInTile != null) infoInTile.Visible = false;   // tiles have no info panel
            if (udp != null) udp.Visible = false;   // U over the video
            int width = header.ClientSize.Width;
            bool showVolume = width >= 400, showButtons = width >= 340;
            Label title = FindByName<Label>(header, "ModernReceiverHeaderTitle" + tuner);
            int x = 2;
            if (title != null)
            {
                string text = "● " + (char)('A' + tuner);
                if (title.Text != text) title.Text = text;
                if (Math.Abs(title.Font.Size - 9.5f) > 0.1f) title.Font = CachedFont("Segoe UI Semibold", 9.5f);
                title.AutoSize = false;
                title.ForeColor = ModernLastHeard.RxColours[tuner];
                int w = TextRenderer.MeasureText(text, title.Font).Width + 2;
                title.Bounds = new Rectangle(x, 3, w, 27);
                title.TextAlign = ContentAlignment.MiddleLeft;
                x = title.Right + 1;
            }
            if (volIcon != null) { volIcon.Bounds = new Rectangle(x, 3, 20, 27); x += 21; }
            if (volume != null)
            {
                volume.Visible = showVolume;
                // AutoSize off: a TrackBar sizes itself to about 45 px high and its back then covers
                // the start of the data line under it.
                if (showVolume) { if (volume.AutoSize) volume.AutoSize = false; volume.Bounds = new Rectangle(x, 5, 52, 24); x += 54; }
            }
            foreach (Button b in new[] { record, snapshot })
            {
                if (b == null) continue;
                b.Visible = showButtons;
                if (!showButtons) continue;
                if (Math.Abs(b.Font.Size - 7f) > 0.1f) b.Font = CachedFont("Segoe UI Semibold", 7f);
                if (b == snapshot && b.Text == "▣ SNAPSHOT") b.Text = "SNAPSHOT";
                b.Bounds = new Rectangle(x, 5, 58, 23);
                x += 60;
            }
            int right = width - 2;
            if (fullscreen != null) { fullscreen.Bounds = new Rectangle(right - 24, 4, 24, 25); right -= 27; }
            if (locked != null)
            {
                if (Math.Abs(locked.Font.Size - 7.5f) > 0.1f) locked.Font = CachedFont("Segoe UI Semibold", 7.5f);
                locked.Bounds = new Rectangle(x + 2, 5, 64, 23);
                locked.TextAlign = ContentAlignment.MiddleCenter;
                x = locked.Right + 6;
            }
            if (service != null)
            {
                if (Math.Abs(service.Font.Size - 9f) > 0.1f) service.Font = CachedFont("Segoe UI Semibold", 9f);
                service.Bounds = new Rectangle(x, 3, Math.Max(0, right - x), 27);
                service.TextAlign = ContentAlignment.MiddleLeft;
                service.AutoEllipsis = true;
            }
            Label info = tileMer[tuner];
            if (info == null || info.IsDisposed)
            {
                info = tileMer[tuner] = new Label
                {
                    Name = "ModernTileInfo" + tuner,
                    AutoSize = false,
                    AutoEllipsis = true,
                    Text = "",
                    ForeColor = Color.FromArgb(160, 200, 230),
                    BackColor = Color.Transparent,
                    Font = CachedFont("Segoe UI", 8.5f),
                    TextAlign = ContentAlignment.MiddleLeft
                };
            }
            if (info.Parent != header) header.Controls.Add(info);
            info.Visible = true;
            info.Bounds = new Rectangle(6, line + 1, Math.Max(0, width - 10 - 58), tileHeight - line - 3);   // room for "TS err n"
            info.BringToFront();   // nothing from the top line may cover the data line
        }

        /// <summary>Tiles: a click on the header chooses the receiver for the top panel's tabs (its header
        /// lights up); the chosen receiver's information panel moves into the top panel while a tab other
        /// than SPECTRUM is open, and goes back to its own (hidden) place otherwise.</summary>
        private static readonly HashSet<Control> tileFrameHooked = new HashSet<Control>();
        private static readonly bool[] tileFrameShown = new bool[GlobalDefines.MaxReceivers];

        private static void LayoutTileDetails(Panel controls, Panel tunerBox, Panel header, int tuner)
        {
            ModernConceptForm form = layoutForm;
            if (form == null) return;
            foreach (Control c in new Control[] { header, FindByName<Label>(header, "ModernReceiverHeaderTitle" + tuner), tileMer[tuner] })
            {
                if (c == null || !tileClickHooked.Add(c)) continue;
                int rx = tuner;
                c.Click += delegate { form.SelectDetailsTuner(rx); };
                c.Cursor = Cursors.Hand;
            }
            bool chosen = form.DetailsTuner == tuner;
            // The chosen receiver: a frame round its tile in its own colour (as on Linux), not a
            // lighter header.
            Color back = Color.FromArgb(14, 30, 48);
            if (header.BackColor != back) header.BackColor = back;
            foreach (Control c in header.Controls)   // the volume slider paints its own back
                if (c is TrackBar && c.BackColor != back) c.BackColor = back;
            Panel card = header.Parent as Panel;
            if (card != null)
            {
                if (tileFrameHooked.Add(card))
                {
                    int rx = tuner;
                    card.Paint += delegate(object sender, PaintEventArgs e)
                    {
                        ModernConceptForm f = layoutForm;
                        if (f == null || !f.TileMode || f.DetailsTuner != rx) return;
                        Color colour = ModernLastHeard.RxColours[rx % ModernLastHeard.RxColours.Length];
                        using (var pen = new Pen(colour, 3f))
                        {
                            Rectangle r = card.ClientRectangle;
                            e.Graphics.DrawRectangle(pen, r.X + 1, r.Y + 1, r.Width - 3, r.Height - 3);
                        }
                    };
                }
                if (tileFrameShown[tuner] != chosen) { tileFrameShown[tuner] = chosen; card.Invalidate(); }
            }

            Panel host = ModernBatcSpectrumPass.DetailsHost;
            bool show = chosen && host != null && form.DetailsPage >= 0;
            if (show)
                LayoutInfoTabs(controls, tunerBox, tuner, true, host, form.DetailsPage);
            else if (infoTabs[tuner] != null && !infoTabs[tuner].IsDisposed && infoTabs[tuner].Parent != controls)
            {
                controls.Controls.Add(infoTabs[tuner]);   // back to its own place, one page again
                SelectInfoPage(tuner, 0);
            }
        }

        /// <summary>A tile's second line: the receiver's data, as DH1RK's video header.</summary>
        private static string TileInfo(int tuner, OTSourceData data)
        {
            if (data == null || !data.demod_locked) return "";
            var parts = new System.Collections.Generic.List<string>();
            CultureInfo ci = CultureInfo.InvariantCulture;
            if (data.mer > 0) parts.Add("MER " + data.mer.ToString("0.0", ci) + " dB");
            if (data.db_margin != 0) parts.Add("D" + data.db_margin.ToString("0.0", ci));
            if (data.frequency > 0) parts.Add((data.frequency / 1000.0).ToString("0.000", ci));
            if (data.symbol_rate > 0) parts.Add(data.symbol_rate.ToString(ci) + " kS");
            if (!string.IsNullOrWhiteSpace(data.modcode)) parts.Add(data.modcode.Trim());
            string v = SigReportExtras.ShortCodec(data.video_codec), a = SigReportExtras.ShortCodec(data.audio_codec);
            if (v.Length > 0) parts.Add(a.Length > 0 ? v + "/" + a : v);
            return string.Join("  ·  ", parts);
        }

        // The left-hand bottom section is selectable. Reparent existing live
        // telemetry controls, rather than creating duplicates or changing any
        // receiver event handlers.
        /// <summary>The top panel's tabs (tiles): the pages side by side. SIGNAL: Tuner Data | Signal;
        /// INFO: Current | TS Info | PIDs. Empty for a page not shown.</summary>
        private static Rectangle[] DetailRects(int view, Size area)
        {
            var r = new Rectangle[5];
            const int gap = 10;
            int w = area.Width, h = area.Height;
            if (view == 0)
            {
                int left = (int)(w * 0.42);
                r[2] = new Rectangle(0, 0, left, h);
                r[3] = new Rectangle(left + gap, 0, Math.Max(40, w - left - gap), h);
            }
            else
            {
                int a = (int)(w * 0.30), b = (int)(w * 0.44);
                r[0] = new Rectangle(0, 0, a, h);
                r[1] = new Rectangle(a + gap, 0, b, h);
                r[4] = new Rectangle(a + b + 2 * gap, 0, Math.Max(40, w - a - b - 2 * gap), h);
            }
            return r;
        }

        private static void LayoutInfoTabs(Panel controls, Panel tunerBox, int tuner, bool compact4, Panel host = null, int view = 0)
        {
            Panel tabs = infoTabs[tuner];
            if (tabs == null || tabs.IsDisposed)
            {
                Label freq = FindLargestFrequencyLabel(controls);
                Label mer = FindLabelStarts(controls, "MER");
                Label margin = FindLabelStarts(controls, "Margin");
                if (freq == null || mer == null || margin == null) return;

                currentFreq[tuner] = freq;
                currentMer[tuner] = mer;
                currentMargin[tuner] = margin;
                foreach (Control child in controls.Controls)
                {
                    Panel bar = child as Panel;
                    if (bar == null || bar == tunerBox || bar.Height != 11) continue;
                    if (IsMerBar(bar)) currentMerBar[tuner] = bar;
                    else if (IsMarginBar(bar)) currentMarginBar[tuner] = bar;
                }

                tabs = new Panel
                {
                    Name = "ModernReceiverInfoTabs" + tuner,
                    BackColor = Color.FromArgb(21, 42, 62),
                    BorderStyle = BorderStyle.FixedSingle
                };
                string[] names = { "Current", "TS Info", "Tuner Data", "Signal", "PIDs" };
                for (int page = 0; page < names.Length; page++)
                {
                    int index = page;
                    Button button = new Button
                    {
                        Name = "ModernReceiverTabButton" + tuner + "_" + page,
                        Text = names[page],
                        FlatStyle = FlatStyle.Flat,
                        TabStop = false,
                        BackColor = page == 0 ? Color.FromArgb(34, 68, 98) :
                            Color.FromArgb(17, 35, 52),
                        ForeColor = Text,
                        Font = CachedFont("Segoe UI Semibold", 8f),
                        Padding = Padding.Empty,
                        TextAlign = ContentAlignment.MiddleCenter,
                        UseVisualStyleBackColor = false
                    };
                    button.FlatAppearance.BorderSize = 0;
                    button.Click += delegate { SelectInfoPage(tuner, index); };
                    Panel pagePanel = new Panel
                    {
                        Name = "ModernReceiverInfoPage" + page + "_" + tuner,
                        BackColor = Color.FromArgb(13, 28, 45),
                        Visible = page == 0
                    };
                    tabButtons[tuner, page] = button;
                    infoPages[tuner, page] = pagePanel;
                    tabs.Controls.Add(pagePanel);
                    tabs.Controls.Add(button);
                    button.BringToFront();
                }
                Panel current = infoPages[tuner, 0];
                TsBitrateGraph graph = new TsBitrateGraph
                {
                    Name = "ModernTsBitrateGraph" + tuner,
                    BackColor = Color.FromArgb(7, 19, 31)
                };
                tsGraphs[tuner] = graph;
                infoPages[tuner, 1].Controls.Add(graph);
                // Signal tab: lock LEDs, bar meters and constellation (USB MiniTiouner / PicoTuner).
                ModernSignalMeterPanel signal = new ModernSignalMeterPanel(tuner)
                {
                    Name = "ModernSignalMeters" + tuner
                };
                signalPanels[tuner] = signal;
                infoPages[tuner, 3].Controls.Add(signal);
                // PIDs tab: what the received TS carries (PAT / PMT / SDT / NIT).
                Label pids = new Label
                {
                    Name = "ModernPidInfo" + tuner,
                    AutoSize = false,
                    Font = CachedFont("Consolas", 8f),
                    ForeColor = Text,
                    BackColor = Color.Transparent,
                    Text = "Waiting for the PAT…",
                    TextAlign = ContentAlignment.TopLeft,
                    UseMnemonic = false
                };
                pidLabels[tuner] = pids;
                infoPages[tuner, 4].Controls.Add(pids);
                current.Controls.Add(freq);
                current.Controls.Add(mer);
                current.Controls.Add(margin);
                if (currentMerBar[tuner] != null) current.Controls.Add(currentMerBar[tuner]);
                if (currentMarginBar[tuner] != null) current.Controls.Add(currentMarginBar[tuner]);

                // Four narrow columns use the available horizontal space
                // rather than reserving height for long stacks of metrics.
                for (int page = 1; page <= 2; page++)
                {
                    for (int col = 0; col < 4; col++)
                    {
                        Label label = new Label
                        {
                            AutoSize = false,
                            Font = CachedFont("Segoe UI", 8f),
                            ForeColor = Text,
                            BackColor = Color.Transparent,
                            Text = "—",
                            TextAlign = ContentAlignment.TopLeft
                        };
                        dataLabels[tuner, (page - 1) * 4 + col] = label;
                        infoPages[tuner, page].Controls.Add(label);
                    }
                }

                // The original live details string continues updating, but
                // belongs with tuner diagnostics rather than overlapping the
                // new information box.
                Label detail = FindDetailsLabel(controls);
                if (detail != null)
                {
                    infoPages[tuner, 2].Controls.Add(detail);
                    detail.Font = CachedFont("Segoe UI", 8f);
                    detail.ForeColor = Muted;
                    detail.Anchor = AnchorStyles.Left | AnchorStyles.Top;
                }

                controls.Controls.Add(tabs);
                tabs.BringToFront();
                infoTabs[tuner] = tabs;
                SelectInfoPage(tuner, 0);
            }

            // In the top panel (tiles): the whole host, its own tab row hidden (the top panel has the tabs).
            Control parent = host ?? (Control)controls;
            if (tabs.Parent != parent) { parent.Controls.Add(tabs); tabs.BringToFront(); }
            for (int page = 0; page < 5; page++)
                if (tabButtons[tuner, page] != null) tabButtons[tuner, page].Visible = host == null;

            // Fill the space between the left edge and Tuner Control,
            // retaining a consistent 9px visual gap instead of capping the
            // information panel at 438px.
            int infoLeft = 4;
            int gapToTuner = 9;
            int available = compact4
                ? Math.Max(160, controls.ClientSize.Width - 8)
                : Math.Max(200, tunerBox.Left - gapToTuner - infoLeft);
            tabs.Bounds = host != null ? new Rectangle(0, 0, host.ClientSize.Width, host.ClientSize.Height)
                : compact4
                ? new Rectangle(infoLeft, 4, available,
                    Math.Max(85, tunerBox.Top - 8))
                : new Rectangle(infoLeft, 4, available,
                    Math.Max(72, controls.ClientSize.Height - 8));
            int tabWidth = Math.Max(44, (tabs.ClientSize.Width - 2) / 5);
            // Tab strip height follows the rendered text height, so the labels are
            // not clipped when Windows display scaling enlarges the font.
            // Measure text with descenders ("Signal") and allow for the flat
            // button's own padding so the tails of g/p are not clipped.
            int tabHeight = host != null ? 0 : Math.Max(compact4 ? 22 : 24,
                TextRenderer.MeasureText("Signal Tuner Data", tabButtons[tuner, 0].Font).Height + 9);
            Rectangle[] side = host != null ? DetailRects(view, tabs.ClientSize) : null;
            for (int page = 0; page < 5; page++)
            {
                tabButtons[tuner, page].Bounds = new Rectangle(page * tabWidth, 0,
                    page == 4 ? tabs.ClientSize.Width - page * tabWidth : tabWidth, tabHeight);
                if (side != null)
                {
                    bool shown = !side[page].IsEmpty;
                    if (shown) infoPages[tuner, page].Bounds = side[page];
                    if (infoPages[tuner, page].Visible != shown) infoPages[tuner, page].Visible = shown;
                    continue;
                }
                infoPages[tuner, page].Bounds = new Rectangle(0, tabHeight,
                    tabs.ClientSize.Width, Math.Max(30, tabs.ClientSize.Height - tabHeight));
                infoPages[tuner, page].SendToBack();
            }
            if (pidLabels[tuner] != null && !pidLabels[tuner].IsDisposed)
                pidLabels[tuner].Bounds = new Rectangle(6, 4,
                    Math.Max(100, infoPages[tuner, 4].ClientSize.Width - 10),
                    Math.Max(30, infoPages[tuner, 4].ClientSize.Height - 6));
            if (signalPanels[tuner] != null && !signalPanels[tuner].IsDisposed)
                signalPanels[tuner].Bounds = new Rectangle(0, 0,
                    infoPages[tuner, 3].ClientSize.Width, infoPages[tuner, 3].ClientSize.Height);
            Panel pageCurrent = infoPages[tuner, 0];
            // Scale Current diagnostics to the actual available panel space.
            // In 4 RX the tall sidebar has room for larger, legible readings;
            // in 1/2 RX the shallow panel still needs to fit without clipping.
            int panelWidth = Math.Max(140, pageCurrent.ClientSize.Width);
            int panelHeight = Math.Max(85, pageCurrent.ClientSize.Height);
            bool tallInfo = panelHeight >= 155;
            int freqHeight = tallInfo ? 47 : 37;
            int merTop = tallInfo ? 61 : 44;
            int marginTop = tallInfo ? 112 : 83;
            int metricHeight = tallInfo ? 30 : 25;
            int metricTextWidth = compact4 ? Math.Min(150, panelWidth - 100) :
                Math.Min(190, panelWidth - 100);
            int barLeft = Math.Max(140, metricTextWidth + 12);
            int barWidth = Math.Max(30, panelWidth - barLeft - 14);
            int barHeight = tallInfo ? 19 : 15;
            if (currentFreq[tuner] != null)
            {
                currentFreq[tuner].AutoSize = false;
                currentFreq[tuner].Bounds = new Rectangle(8, 5,
                    Math.Max(100, panelWidth - 18), freqHeight);
                currentFreq[tuner].Font = CachedFont("Segoe UI Semibold",
                    tallInfo ? 20f : 17f);
                currentFreq[tuner].TextAlign = ContentAlignment.MiddleLeft;
            }
            if (currentMer[tuner] != null)
            {
                currentMer[tuner].AutoSize = false;
                currentMer[tuner].Bounds = new Rectangle(8, merTop,
                    metricTextWidth, metricHeight);
                currentMer[tuner].Font = CachedFont("Segoe UI Semibold",
                    tallInfo ? 12.5f : 11f);
                currentMer[tuner].TextAlign = ContentAlignment.MiddleLeft;
            }
            if (currentMerBar[tuner] != null)
                currentMerBar[tuner].Bounds = new Rectangle(barLeft,
                    merTop + (metricHeight - barHeight) / 2, barWidth, barHeight);
            if (currentMargin[tuner] != null)
            {
                currentMargin[tuner].AutoSize = false;
                currentMargin[tuner].Bounds = new Rectangle(8, marginTop,
                    metricTextWidth, metricHeight);
                currentMargin[tuner].Font = CachedFont("Segoe UI Semibold",
                    tallInfo ? 12.5f : 11f);
                currentMargin[tuner].TextAlign = ContentAlignment.MiddleLeft;
            }
            if (currentMarginBar[tuner] != null)
                currentMarginBar[tuner].Bounds = new Rectangle(barLeft,
                    marginTop + (metricHeight - barHeight) / 2, barWidth, barHeight);
            // In 4 RX each info panel is narrow and tall, alongside video:
            // use two columns. For 1/2 RX keep the four-column horizontal TS layout.
            for (int page = 1; page <= 2; page++)
                for (int col = 0; col < 4; col++)
                {
                    Label label = dataLabels[tuner, (page - 1) * 4 + col];
                    if (label == null) continue;
                    Panel pagePanel = infoPages[tuner, page];
                    if (compact4)
                    {
                        if (page == 1)
                        {
                            // Four TS summary cells, arranged 2 x 2.
                            int width = Math.Max(75, (pagePanel.ClientSize.Width - 12) / 2);
                            int x = 6 + (col % 2) * width;
                            int y = 4 + (col / 2) * 39;
                            label.Bounds = new Rectangle(x, y, width - 5, 36);
                            label.Visible = true;
                            label.Font = CachedFont("Segoe UI", 7.3f);
                        }
                        else
                        {
                            // Two compact, aligned rows of four-line groups.
                            // Previously the 88px stride left a large blank
                            // band between rows and made diagnostics look split.
                            int gutter = 8;
                            int width = Math.Max(90, (pagePanel.ClientSize.Width - 12 - gutter) / 2);
                            int x = 6 + (col % 2) * (width + gutter);
                            int y = 5 + (col / 2) * 64;
                            label.Bounds = new Rectangle(x, y, width, 61);
                            label.AutoEllipsis = true;
                            label.UseMnemonic = false;
                            label.Visible = true;
                            label.Font = CachedFont("Segoe UI", 8f);
                        }
                    }
                    else
                    {
                        int width = Math.Max(70, (pagePanel.ClientSize.Width - 12) / 4);
                        label.Visible = true;
                        label.Font = CachedFont("Segoe UI", 8f);
                        label.Bounds = page == 1
                            ? new Rectangle(6 + col * width, 3, width - 5, 43)
                            : new Rectangle(6 + col * width, 4, width - 5,
                                Math.Max(38, pagePanel.ClientSize.Height - 6));
                    }
                }
            WideUrlLabel(tuner);
            if (tsGraphs[tuner] != null && !tsGraphs[tuner].IsDisposed)
            {
                Panel tsPage = infoPages[tuner, 1];
                int top = compact4 ? 85 : 48;
                tsGraphs[tuner].Bounds = new Rectangle(6, top,
                    Math.Max(110, tsPage.ClientSize.Width - 12),
                    Math.Max(24, tsPage.ClientSize.Height - top - 5));
            }
            // Hide only the legacy details footer. FindDetailsLabel can also
            // match our new Demod/System/Modcod group, which previously caused
            // that entire upper-left Tuner Data block to disappear.
            Panel tunerPage = infoPages[tuner, 2];
            foreach (Control child in tunerPage.Controls)
            {
                Label legacy = child as Label;
                if (legacy == null) continue;
                bool isTelemetry = false;
                for (int column = 4; column < 8; column++)
                    if (Object.ReferenceEquals(legacy, dataLabels[tuner, column]))
                        isTelemetry = true;
                if (!isTelemetry) legacy.Visible = false;
            }
        }

        private static void SelectInfoPage(int tuner, int selected)
        {
            for (int page = 0; page < 5; page++)
            {
                Panel panel = infoPages[tuner, page];
                Button button = tabButtons[tuner, page];
                if (panel == null || button == null) continue;
                panel.Visible = page == selected;
                button.BackColor = page == selected ? Color.FromArgb(34, 68, 98) :
                    Color.FromArgb(17, 35, 52);
                button.ForeColor = page == selected ? Text : Muted;
                if (page == selected) panel.BringToFront();
                button.BringToFront();
            }
        }

        /// <summary>The PIDs tab: PAT / PMT / SDT / NIT of the received transport stream.</summary>
        private static string PidText(int tuner, bool narrow)
        {
            TsPsi p = TsErrorMonitor.Psi[tuner];
            if (!p.HasPat) return "Waiting for the PAT…";
            string v = TsPsi.Pid(p.VideoPid) + (p.VideoType.Length > 0 ? "  " + p.VideoType : "");
            string a = TsPsi.Pid(p.AudioPid) + (p.AudioType.Length > 0 ? "  " + p.AudioType : "");
            string[] left =
            {
                "Video PID:  " + v,
                "Audio PID:  " + a,
                "PMT PID:    " + TsPsi.Pid(p.PmtPid),
                "PCR PID:    " + TsPsi.Pid(p.PcrPid),
            };
            string[] right =
            {
                "TS ID:      " + TsPsi.Id(p.TransportStreamId),
                "Orig NW ID: " + TsPsi.Id(p.OriginalNetworkId),
                "Network ID: " + TsPsi.Id(p.NetworkId),
                "Service ID: " + TsPsi.Id(p.ProgramNumber) + (p.Programs > 1 ? "  (" + p.Programs + " services)" : ""),
            };
            string guide = GuideText(p);
            if (narrow) return string.Join("\n", left) + "\n" + string.Join("\n", right) + guide;
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < 4; i++) sb.Append(left[i].PadRight(34)).Append(right[i]).Append('\n');
            return sb.ToString().TrimEnd() + guide;
        }

        /// <summary>The programme guide (EIT now / next), when the stream carries one.</summary>
        private static string GuideText(TsPsi p)
        {
            if (!p.Now.Known && !p.Next.Known) return "";
            Func<TsPsi.Programme, bool, string> line = (g, withEnd) =>
            {
                string t = "";
                if (g.StartUtc != DateTime.MinValue)
                {
                    DateTime st = g.StartUtc.ToLocalTime();
                    t = st.ToString("HH:mm", CultureInfo.InvariantCulture);
                    if (withEnd && g.Duration > TimeSpan.Zero) t += "-" + st.Add(g.Duration).ToString("HH:mm", CultureInfo.InvariantCulture);
                    t += "  ";
                }
                return t + g.Title;
            };
            var sb = new System.Text.StringBuilder("\n");
            if (p.Now.Known)
            {
                sb.Append("\nNow:  ").Append(line(p.Now, true));
                if (p.Now.Text.Length > 0) sb.Append("\n      ").Append(p.Now.Text.Length > 160 ? p.Now.Text.Substring(0, 157) + "…" : p.Now.Text);
            }
            if (p.Next.Known) sb.Append("\nNext: ").Append(line(p.Next, false));
            return sb.ToString();
        }

        /// <summary>TS Info for a URL stream (stream window): the player's figures instead of the
        /// tuner's TS counters.</summary>
        private static void StreamInfoLabels(int tuner, OTSourceData data, string mbps)
        {
            var st = data.stream_stats;
            Func<double, string, string> f = (v, fmt) => v.ToString(fmt, CultureInfo.InvariantCulture);
            dataLabels[tuner, 0].Text = "Input: " + mbps +
                "\nBuffer: " + f(st.BufferSeconds, "0.0") + " s";
            dataLabels[tuner, 1].Text = "Stream: " + ValueOrDash(data.demode_state) +
                (string.IsNullOrEmpty(st.Container) ? "" : " (" + st.Container + ")") +
                "\nDropped frames: " + st.DroppedFrames;
            string codec = ValueOrDash(string.IsNullOrEmpty(st.VideoCodec) ? data.video_codec : st.VideoCodec.ToUpperInvariant());
            dataLabels[tuner, 2].Text = "Video: " + codec +
                (string.IsNullOrEmpty(data.video_resolution) ? "" : "  " + data.video_resolution) +
                "\nRate: " + (st.Fps > 0 ? f(st.Fps, "0.#") + " fps" : "— fps") +
                (st.VideoKbps > 0 ? ", " + f(st.VideoKbps / 1000.0, "0.00") + " Mbps" : "");
            string acodec = ValueOrDash(string.IsNullOrEmpty(st.AudioCodec) ? data.audio_codec : st.AudioCodec.ToUpperInvariant());
            string arate = ValueOrDash(data.audio_rate) == "—" ? "" : data.audio_rate + " Hz";
            dataLabels[tuner, 3].Text = "Audio: " + acodec +
                "\nRate: " + (arate.Length > 0 ? arate : "—") + (st.AudioKbps > 0 ? ", " + f(st.AudioKbps, "0") + " kbps" : "");

            // Tuner Data: no tuner here, so the stream, and its URL across the full width
            // (in the narrow quad panels it was cut off).
            dataLabels[tuner, 4].Text = "Stream: " + ValueOrDash(data.demode_state) +
                "\nName: " + ValueOrDash(data.service_name) +
                "\nVideo: " + codec + (string.IsNullOrEmpty(data.video_resolution) ? "" : "  " + data.video_resolution) +
                "\nAudio: " + acodec;
            dataLabels[tuner, 5].Text = "Input: " + mbps +
                "\nBuffer: " + f(st.BufferSeconds, "0.0") + " s" +
                "\nFrames: " + (st.Fps > 0 ? f(st.Fps, "0.#") + " fps" : "—") +
                "\nDropped: " + st.DroppedFrames;
            streamUrl[tuner] = "URL: " + ValueOrDash(data.service_provider);
            dataLabels[tuner, 6].Text = WrapUrl(streamUrl[tuner], dataLabels[tuner, 6]);
            dataLabels[tuner, 7].Text = "";
        }

        private static readonly bool[] streamWindow = new bool[GlobalDefines.MaxReceivers];
        private static readonly string[] streamUrl = new string[GlobalDefines.MaxReceivers];

        /// <summary>Break a URL (no spaces, so a Label will not wrap it) into lines that fit the label.</summary>
        private static string WrapUrl(string text, Label label)
        {
            if (string.IsNullOrEmpty(text) || label == null || label.Width < 40) return text ?? "";
            int width = label.Width - 6;
            var lines = new List<string>();
            string rest = text;
            while (rest.Length > 0 && lines.Count < 4)
            {
                int n = rest.Length;
                while (n > 1 && TextRenderer.MeasureText(rest.Substring(0, n), label.Font).Width > width) n--;
                lines.Add(rest.Substring(0, n));
                rest = rest.Substring(n);
            }
            if (rest.Length > 0) lines[lines.Count - 1] = lines[lines.Count - 1].TrimEnd() + "…";
            return string.Join("\n", lines);
        }

        /// <summary>A stream window's URL label spans the width of the last two Tuner Data cells and
        /// wraps; a tuner gets its two cells back.</summary>
        private static void WideUrlLabel(int tuner)
        {
            Label url = dataLabels[tuner, 6], next = dataLabels[tuner, 7];
            if (url == null || next == null || url.IsDisposed) return;
            if (streamWindow[tuner])
            {
                int right = Math.Max(url.Right, next.Right);
                url.Width = Math.Max(url.Width, right - url.Left);
                if (next.Top >= url.Bottom) url.Height = Math.Max(url.Height, next.Bottom - url.Top);
                url.AutoEllipsis = false;
                next.Visible = false;
                if (streamUrl[tuner] != null) url.Text = WrapUrl(streamUrl[tuner], url);
            }
            else
            {
                next.Visible = true;
            }
        }

        private static string ValueOrDash(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? "—" : value.Trim();
        }

        private static void HookInfoTelemetry(ModernConceptForm form)
        {
            FieldInfo field = typeof(ModernConceptForm).GetField("backend",
                BindingFlags.Instance | BindingFlags.NonPublic);
            MainForm backend = field == null ? null : field.GetValue(form) as MainForm;
            if (backend == null) return;
            backend.BackendSourceData += delegate(int tuner, OTSourceData data, string description)
            {
                if (tuner < 0 || tuner >= GlobalDefines.MaxReceivers || data == null ||
                    form.IsDisposed || !form.IsHandleCreated) return;
                try
                {
                    form.BeginInvoke((MethodInvoker)delegate
                    {
                        Label tm = tileMer[tuner];
                        if (tm != null && !tm.IsDisposed && tm.Visible)
                        {
                            string t = TileInfo(tuner, data);
                            if (tm.Text != t) tm.Text = t;
                        }
                        if (form.IsDisposed || dataLabels[tuner, 0] == null ||
                            dataLabels[tuner, 0].IsDisposed) return;
                        if (tsGraphs[tuner] != null && !tsGraphs[tuner].IsDisposed &&
                            (DateTime.UtcNow - lastTsSample[tuner]).TotalMilliseconds >= 900)
                        {
                            tsGraphs[tuner].PushSample(data.ts_metrics_available ? data.ts_bitrate_mbps : 0);
                            lastTsSample[tuner] = DateTime.UtcNow;
                        }
                        string mbps = data.ts_metrics_available && data.ts_bitrate_mbps > 0 ?
                            data.ts_bitrate_mbps.ToString("0.00", CultureInfo.InvariantCulture) + " Mbps" : "—";
                        string nulls = data.ts_metrics_available ?
                            data.null_packets_percent.ToString("0.0", CultureInfo.InvariantCulture) + "%" : "—";
                        dataLabels[tuner, 0].Text = "TS bitrate: " + mbps +
                            "\nNull: " + nulls;
                        string tsLine = !string.IsNullOrEmpty(data.ts_destination) && !data.ts_destination_is_this_pc
                            ? "TS → " + data.ts_destination + " (not here)"
                            : "TS: " + (data.streaming ? "Receiving" : "No stream");
                        dataLabels[tuner, 1].Text = tsLine +
                            "\nRecord: " + (data.recording ? "Yes" : "No");
                        dataLabels[tuner, 2].Text = "Video: " + ValueOrDash(data.video_codec) +
                            "\nSize: " + ValueOrDash(data.video_resolution);
                        dataLabels[tuner, 3].Text = "Audio: " + ValueOrDash(data.audio_codec) +
                            "\nRate: " + ValueOrDash(data.audio_rate);
                        if (tsGraphs[tuner] != null && !tsGraphs[tuner].IsDisposed)
                            tsGraphs[tuner].Title = data.stream_stats != null ? "STREAM INPUT · LAST 120 S" : "TS BITRATE · LAST 120 S";
                        string f = data.frequency > 0 ?
                            (data.frequency / 1000.0).ToString("0.000", CultureInfo.InvariantCulture) + " MHz" : "—";
                        dataLabels[tuner, 4].Text =
                            "Demod: " + ValueOrDash(data.demode_state) +
                            "\nSystem: " + ValueOrDash(data.delivery_system) +
                            "\nModcod: " + ValueOrDash(data.modcode) +
                            "\nRF input: " + ValueOrDash(data.rf_input);
                        dataLabels[tuner, 5].Text =
                            "MER: " + (data.demod_locked && !double.IsNaN(data.mer) ? data.mer.ToString("0.0", CultureInfo.InvariantCulture) + " dB" : "—") +
                            "\nMargin: " + (data.demod_locked ? data.db_margin.ToString("0.0", CultureInfo.InvariantCulture) + " dB" : "—") +
                            "\nRF level: " + (double.IsNaN(data.rf_input_level) ? "—" :
                                data.rf_input_level.ToString("0", CultureInfo.InvariantCulture) + " dBm") +
                            "\nBER: " + (data.tuner_metrics_available ? data.ber.ToString() : "—");
                        dataLabels[tuner, 6].Text =
                            "Freq: " + f +
                            "\nNIM: " + (data.nim_frequency > 0 ? data.nim_frequency + " kHz" : "—") +
                            "\nLO: " + (data.frequency_offset > 0 ? (data.frequency_offset / 1000.0).ToString("0.###", CultureInfo.InvariantCulture) + " MHz" : "Off") +
                            "\nSR: " + (data.symbol_rate > 0 ? data.symbol_rate + " kS" : "—");
                        dataLabels[tuner, 7].Text =
                            "Carrier: " + (data.tuner_metrics_available && data.carrier_offset_available ? data.carrier_offset + " Hz" : "—") +
                            "\nService: " + ValueOrDash(data.service_name) +
                            "\nProvider: " + ValueOrDash(data.service_provider) +
                            "\nLDPC: " + (data.tuner_metrics_available ? data.ldpc_errors.ToString() : "—");
                        bool stream = data.stream_stats != null;
                        if (signalPanels[tuner] != null && !signalPanels[tuner].IsDisposed) signalPanels[tuner].StreamMode = stream;
                        if (stream) StreamInfoLabels(tuner, data, mbps);
                        if (streamWindow[tuner] != stream) { streamWindow[tuner] = stream; WideUrlLabel(tuner); }
                        if (pidLabels[tuner] != null && !pidLabels[tuner].IsDisposed)
                            pidLabels[tuner].Text = PidText(tuner, form.ModernReceiverCount >= 4);
                        // The 4 RX layout uses a true 2x2 grid: one metric
                        // group per label. Do not concatenate four-line blocks
                        // into eight-line columns, which caused clipping.
                        if (form.ModernReceiverCount >= 4)
                        {
                            for (int i = 4; i < 8; i++)
                                dataLabels[tuner, i].AutoEllipsis = !(stream && i == 6);
                        }
                    });
                }
                catch (InvalidOperationException) { }
            };
        }

        private static bool IsMerBar(Panel p)
        {
            foreach (Control c in p.Controls)
            {
                Panel fill = c as Panel;
                if (fill != null && fill.BackColor.R > fill.BackColor.G && fill.BackColor.B > fill.BackColor.G)
                    return true;
                if (fill != null && fill.BackColor.B > 180 && fill.BackColor.G > 90)
                    return true;
            }
            return p.Width == 124;
        }

        private static bool IsMarginBar(Panel p)
        {
            foreach (Control c in p.Controls)
            {
                Panel fill = c as Panel;
                if (fill != null && fill.BackColor.G > fill.BackColor.R && fill.BackColor.G > fill.BackColor.B)
                    return true;
            }
            return p.Width == 134;
        }

        private static void StyleEntry(Panel border, float fontSize)
        {
            foreach (Control c in border.Controls)
            {
                TextBox t = c as TextBox;
                if (t == null) continue;
                // Rounded field (drawn by ModernRoundedStyle): text inset and centred vertically.
                t.AutoSize = false;
                t.Font = CachedFont("Segoe UI", fontSize);
                int h = Math.Min(border.Height - 4, t.Font.Height + 2);
                t.Location = new Point(8, Math.Max(2, (border.Height - h) / 2));
                t.Size = new Size(Math.Max(20, border.Width - 16), h);
                t.TextAlign = HorizontalAlignment.Left;
                t.ForeColor = Text;
            }
        }

        private static void MoveLabel(Control root, string text, int x, int y, int w, int h, float size, Color colour)
        {
            Label l = FindLabelExact(root, text);
            if (l == null) return;
            l.Location = new Point(x, y);
            l.Size = new Size(w, h);
            l.Font = CachedFont("Segoe UI Semibold", size);
            l.ForeColor = colour;
            l.TextAlign = ContentAlignment.MiddleLeft;
        }

        private static Label FindLargestFrequencyLabel(Control root)
        {
            Label best = null;
            foreach (Control c in root.Controls)
            {
                Label l = c as Label;
                if (l != null && l.Font != null && l.Font.Size >= 18f)
                {
                    if (best == null || l.Font.Size > best.Font.Size) best = l;
                }
            }
            return best;
        }

        private static Label FindServiceLabel(Control root, Label locked)
        {
            foreach (Control c in root.Controls)
            {
                Label l = c as Label;
                if (l == null || l == locked) continue;
                string s = (l.Text ?? "").Trim();
                if (s.Length > 0 && !s.StartsWith("MER", StringComparison.OrdinalIgnoreCase) &&
                    !s.StartsWith("Margin", StringComparison.OrdinalIgnoreCase) &&
                    s.IndexOf("receiver details", StringComparison.OrdinalIgnoreCase) < 0 &&
                    s.IndexOf("MODCOD", StringComparison.OrdinalIgnoreCase) < 0 &&
                    l.Font != null && l.Font.Size >= 10f && l.Font.Size < 18f)
                    return l;
            }
            return null;
        }

        private static Label FindDetailsLabel(Control root)
        {
            foreach (Control c in root.Controls)
            {
                Label l = c as Label;
                if (l == null) continue;
                string s = l.Text ?? "";
                if (s.IndexOf("receiver details", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    s.IndexOf("MODCOD", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    s.IndexOf("kS", StringComparison.OrdinalIgnoreCase) >= 0)
                    return l;
            }
            return null;
        }

        private static Label FindLabelStarts(Control root, string text)
        {
            foreach (Control c in root.Controls)
            {
                Label l = c as Label;
                if (l != null && (l.Text ?? "").StartsWith(text, StringComparison.OrdinalIgnoreCase)) return l;
            }
            return null;
        }

        private static Label FindLabelContains(Control root, string text)
        {
            foreach (Control c in root.Controls)
            {
                Label l = c as Label;
                if (l != null && (l.Text ?? "").IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0) return l;
            }
            return null;
        }

        private static Label FindLabelExact(Control root, string text)
        {
            foreach (Control c in root.Controls)
            {
                Label l = c as Label;
                if (l != null && string.Equals((l.Text ?? "").Trim(), text, StringComparison.Ordinal)) return l;
                if (c.HasChildren)
                {
                    Label nested = FindLabelExact(c, text);
                    if (nested != null) return nested;
                }
            }
            return null;
        }

        private static Button FindButtonContains(Control root, string text)
        {
            foreach (Control c in root.Controls)
            {
                Button b = c as Button;
                if (b != null && (b.Text ?? "").IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0) return b;
                if (c.HasChildren)
                {
                    Button nested = FindButtonContains(c, text);
                    if (nested != null) return nested;
                }
            }
            return null;
        }

        private static Button FindButtonExact(Control root, string text)
        {
            foreach (Control c in root.Controls)
            {
                Button b = c as Button;
                if (b != null && string.Equals((b.Text ?? "").Trim(), text, StringComparison.OrdinalIgnoreCase)) return b;
                if (c.HasChildren)
                {
                    Button nested = FindButtonExact(c, text);
                    if (nested != null) return nested;
                }
            }
            return null;
        }

        private static T FindByName<T>(Control root, string name) where T : Control
        {
            if (root == null) return null;
            Control[] found = root.Controls.Find(name, true);
            if (found.Length == 0) return null;
            return found[0] as T;
        }

        private static T FindFirst<T>(Control root) where T : Control
        {
            foreach (Control c in root.Controls)
            {
                T match = c as T;
                if (match != null) return match;
                if (c.HasChildren)
                {
                    T nested = FindFirst<T>(c);
                    if (nested != null) return nested;
                }
            }
            return null;
        }
    }
    // A lightweight, locally drawn bitrate history using actual receiver
    // telemetry. The backend does not expose per-PID TS composition here,
    // so the graph must never synthesize video/audio/overhead percentages.
    internal sealed class TsBitrateGraph : Control
    {
        private readonly Queue<float> history = new Queue<float>();
        private const int MaxSamples = 120;
        /// <summary>"TS BITRATE" for a tuner, "STREAM INPUT" for a URL stream.</summary>
        public string Title = "TS BITRATE · LAST 120 S";

        public TsBitrateGraph()
        {
            DoubleBuffered = true;
            Font = new Font("Segoe UI", 7f);
        }

        public void PushSample(double mbps)
        {
            float value = (float)Math.Max(0.0, Math.Min(100.0, mbps));
            history.Enqueue(value);
            while (history.Count > MaxSamples) history.Dequeue();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            Rectangle area = new Rectangle(7, 14, Math.Max(10, Width - 15),
                Math.Max(12, Height - 19));
            using (Pen grid = new Pen(Color.FromArgb(35, 85, 100)))
            using (Pen trace = new Pen(Color.FromArgb(235, 216, 45), 1.3f))
            using (Brush text = new SolidBrush(Color.FromArgb(190, 216, 230)))
            {
                g.DrawString(Title, Font, text, 7, 1);
                for (int i = 1; i < 4; i++)
                    g.DrawLine(grid, area.Left, area.Top + area.Height * i / 4,
                        area.Right, area.Top + area.Height * i / 4);
                for (int i = 1; i < 8; i++)
                    g.DrawLine(grid, area.Left + area.Width * i / 8, area.Top,
                        area.Left + area.Width * i / 8, area.Bottom);
                float[] values = history.ToArray();
                if (values.Length < 2) return;
                float max = Math.Max(1.0f, values.Max() * 1.15f);
                PointF[] pts = new PointF[values.Length];
                for (int i = 0; i < values.Length; i++)
                    pts[i] = new PointF(area.Right -
                        (values.Length - 1 - i) * area.Width / (float)(MaxSamples - 1),
                        area.Bottom - values[i] / max * area.Height);
                g.DrawLines(trace, pts);
            }
        }
    }

}
