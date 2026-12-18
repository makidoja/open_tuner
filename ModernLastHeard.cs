using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using opentuner.MediaSources;
using opentuner.Utilities;

namespace opentuner
{
    /// <summary>
    /// Last heard and MER history (after DH1RK's OpenReceiver): every locked receiver's MER and margin, once a second
    /// for the last 10 minutes, and a list of the stations heard (callsign from the service name, frequency, symbol
    /// rate, receiver, best MER, first and last heard), kept between sessions in settings\last_heard.json.
    /// Shown in the "Last heard" window: the HEARD button on the spectrum, or a click on a receiver's MER.
    /// </summary>
    internal static class ModernLastHeard
    {
        public const int HistorySeconds = 600;
        private const int MaxStations = 300;

        public struct Sample { public DateTime At; public bool Locked; public float Mer, Margin; }

        public class Station
        {
            public string Callsign = "";
            public double FrequencyMHz;
            public int SymbolRateKs;
            public int Receiver;          // 1..4
            public double BestMer;
            public DateTime FirstHeard, LastHeard;   // UTC
        }

        public class Store { public List<Station> Stations = new List<Station>(); }

        private static readonly object sync = new object();
        private static readonly List<Sample>[] history = { new List<Sample>(), new List<Sample>(), new List<Sample>(), new List<Sample>() };
        private static readonly DateTime[] lastSample = new DateTime[4];
        private static Store store;
        private static SettingsManager<Store> manager;
        private static bool dirty;
        private static DateTime lastSave = DateTime.UtcNow;

        public static event Action Changed;

        private static void Load()
        {
            if (store != null) return;
            try
            {
                manager = new SettingsManager<Store>("last_heard");
                store = manager.LoadSettings(new Store()) ?? new Store();
            }
            catch { store = new Store(); }
            if (store.Stations == null) store.Stations = new List<Station>();
            Application.ApplicationExit += delegate { Save(); };   // kept between sessions
        }

        /// <summary>From the receivers' status (about twice a second each).</summary>
        public static void Record(int tuner, OTSourceData data)
        {
            if (tuner < 0 || tuner >= 4 || data == null || data.stream_stats != null) return;
            DateTime now = DateTime.UtcNow;
            bool changed = false;
            lock (sync)
            {
                Load();
                if ((now - lastSample[tuner]).TotalSeconds >= 1)
                {
                    lastSample[tuner] = now;
                    var h = history[tuner];
                    h.Add(new Sample { At = now, Locked = data.demod_locked, Mer = (float)data.mer, Margin = (float)data.db_margin });
                    int old = 0;
                    while (old < h.Count && (now - h[old].At).TotalSeconds > HistorySeconds) old++;
                    if (old > 0) h.RemoveRange(0, old);
                    changed = true;
                }

                string call = (data.service_name ?? "").Trim();
                if (data.demod_locked && call.Length > 0 && data.frequency > 0)
                {
                    double mhz = data.frequency / 1000.0;
                    Station st = store.Stations.FirstOrDefault(s =>
                        string.Equals(s.Callsign, call, StringComparison.OrdinalIgnoreCase) && Math.Abs(s.FrequencyMHz - mhz) < 0.25);
                    if (st == null)
                    {
                        st = new Station { Callsign = call, FirstHeard = now };
                        store.Stations.Add(st);
                        if (store.Stations.Count > MaxStations)
                            store.Stations.Remove(store.Stations.OrderBy(s => s.LastHeard).First());
                    }
                    st.FrequencyMHz = mhz;
                    st.SymbolRateKs = data.symbol_rate;
                    st.Receiver = tuner + 1;
                    st.BestMer = Math.Max(st.BestMer, data.mer);
                    st.LastHeard = now;
                    dirty = true;
                    changed = true;
                }
                if (dirty && (now - lastSave).TotalSeconds > 30) SaveLocked();
            }
            if (changed) { var c = Changed; if (c != null) c(); }
        }

        private static void SaveLocked()
        {
            try { manager?.SaveSettings(store); } catch { }
            dirty = false;
            lastSave = DateTime.UtcNow;
        }

        /// <summary>On closing DATV-OT.</summary>
        public static void Save() { lock (sync) { if (dirty) SaveLocked(); } }

        public static Sample[] History(int tuner)
        {
            lock (sync) return tuner >= 0 && tuner < 4 ? history[tuner].ToArray() : new Sample[0];
        }

        public static Station[] Stations()
        {
            lock (sync) { Load(); return store.Stations.OrderByDescending(s => s.LastHeard).ToArray(); }
        }

        public static void Clear()
        {
            lock (sync) { Load(); store.Stations.Clear(); SaveLocked(); }
            var c = Changed; if (c != null) c();
        }

        private static Form window;

        /// <summary>Opens (or brings forward) the Last heard window.</summary>
        public static void ShowWindow(IWin32Window owner)
        {
            if (window != null && !window.IsDisposed) { window.Activate(); return; }
            window = new LastHeardWindow();
            window.Show(owner);
        }

        // ---------------------------------------------------------------- the window

        private static readonly Color Bg = Color.FromArgb(8, 21, 35), Surface = Color.FromArgb(13, 28, 45),
            Border = Color.FromArgb(37, 67, 94), TextCol = Color.FromArgb(242, 247, 252), Muted = Color.FromArgb(142, 165, 190);
        internal static readonly Color[] RxColours = { Color.FromArgb(40, 222, 126), Color.Gold, Color.FromArgb(255, 142, 72), Color.FromArgb(194, 128, 255) };

        private sealed class LastHeardWindow : Form
        {
            private readonly HistoryChart chart = new HistoryChart();
            private readonly ListView list = new ListView();
            private readonly Timer refresh = new Timer { Interval = 2000 };

            public LastHeardWindow()
            {
                Text = "DATV-OT — Last heard and MER history";
                BackColor = Bg; ForeColor = TextCol;
                Font = new Font("Segoe UI", 9f);
                Size = new Size(900, 620);
                MinimumSize = new Size(560, 400);
                StartPosition = FormStartPosition.CenterParent;
                ShowInTaskbar = false;
                try
                {
                    // The DATV-OT icon (the main window's), not the generic one.
                    Form main = Application.OpenForms.Count > 0 ? Application.OpenForms[0] : null;
                    Icon = main != null && main.Icon != null ? main.Icon : System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                    ShowIcon = true;
                }
                catch { }

                chart.Dock = DockStyle.Top;
                chart.Height = 230;

                var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, BackColor = Bg, Padding = new Padding(8, 4, 8, 0) };
                bar.Controls.Add(new Label { Text = "LAST HEARD", AutoSize = true, ForeColor = Muted, Font = new Font("Segoe UI Semibold", 9f), Margin = new Padding(0, 6, 16, 0) });
                var clear = new Button { Text = "CLEAR LIST", FlatStyle = FlatStyle.Flat, ForeColor = TextCol, BackColor = Surface, AutoSize = true };
                clear.FlatAppearance.BorderColor = Border;
                clear.Click += delegate
                {
                    if (MessageBox.Show(this, "Clear the Last heard list?", "Last heard", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                        ModernLastHeard.Clear();
                };
                bar.Controls.Add(clear);

                list.Dock = DockStyle.Fill;
                list.View = View.Details;
                list.FullRowSelect = true;
                list.BackColor = Surface; list.ForeColor = TextCol;
                list.BorderStyle = BorderStyle.None;
                list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
                list.Columns.Add("Last heard", 130);
                list.Columns.Add("Callsign", 160);
                list.Columns.Add("Frequency", 100, HorizontalAlignment.Right);
                list.Columns.Add("SR", 60, HorizontalAlignment.Right);
                list.Columns.Add("RX", 40, HorizontalAlignment.Center);
                list.Columns.Add("Best MER", 80, HorizontalAlignment.Right);
                list.Columns.Add("First heard", 130);

                Controls.Add(list);
                Controls.Add(bar);
                Controls.Add(chart);

                refresh.Tick += delegate { chart.Invalidate(); FillList(); };
                // Never narrower than the columns need: scaled for the screen's DPI, with the
                // Callsign column taking any spare width.
                int[] baseWidths = list.Columns.Cast<ColumnHeader>().Select(c => c.Width).ToArray();
                bool sizing = false;
                Action fitColumns = () =>
                {
                    if (sizing || list.Columns.Count != baseWidths.Length) return;
                    sizing = true;
                    float k = DeviceDpi / 96f;
                    int sum = 0;
                    for (int i = 0; i < baseWidths.Length; i++)
                    {
                        if (i == 1) continue;
                        list.Columns[i].Width = (int)Math.Round(baseWidths[i] * k);
                        sum += list.Columns[i].Width;
                    }
                    int callMin = (int)Math.Round(baseWidths[1] * k);
                    int avail = list.Width - sum - SystemInformation.VerticalScrollBarWidth - 4;   // room for the scroll bar when the list grows
                    list.Columns[1].Width = Math.Max(callMin, avail);
                    int need = sum + callMin + SystemInformation.VerticalScrollBarWidth + (Width - ClientSize.Width) + 4;
                    if (MinimumSize.Width != need) MinimumSize = new Size(need, MinimumSize.Height);
                    sizing = false;
                };
                list.Resize += delegate { fitColumns(); };
                DpiChanged += delegate { fitColumns(); };
                Shown += delegate { fitColumns(); if (Width < MinimumSize.Width) Width = MinimumSize.Width; FillList(); refresh.Start(); };
                FormClosed += delegate { refresh.Stop(); refresh.Dispose(); };
            }

            private string lastSignature = "";

            private void FillList()
            {
                Station[] stations = ModernLastHeard.Stations();
                string sig = stations.Length + "|" + (stations.Length > 0 ? stations[0].LastHeard.Ticks + stations[0].Callsign : "");
                if (sig == lastSignature) return;
                lastSignature = sig;
                list.BeginUpdate();
                list.Items.Clear();
                foreach (Station s in stations)
                {
                    var item = new ListViewItem(When(s.LastHeard));
                    item.SubItems.Add(s.Callsign);
                    item.SubItems.Add(s.FrequencyMHz.ToString("0.000", CultureInfo.InvariantCulture));
                    item.SubItems.Add(s.SymbolRateKs.ToString(CultureInfo.InvariantCulture));
                    item.SubItems.Add(s.Receiver.ToString(CultureInfo.InvariantCulture));
                    item.SubItems.Add(s.BestMer.ToString("0.0", CultureInfo.InvariantCulture) + " dB");
                    item.SubItems.Add(When(s.FirstHeard));
                    if (s.Receiver >= 1 && s.Receiver <= 4) item.UseItemStyleForSubItems = true;
                    list.Items.Add(item);
                }
                list.EndUpdate();
            }

            private static string When(DateTime utc)
            {
                DateTime local = utc.ToLocalTime();
                return local.Date == DateTime.Today ? local.ToString("HH:mm:ss") : local.ToString("dd MMM HH:mm");
            }
        }

        /// <summary>MER of each receiver over the last 10 minutes (gaps where it had no lock).</summary>
        private sealed class HistoryChart : Control
        {
            private static readonly Font Small = new Font("Segoe UI", 7.5f);
            private static readonly Pen GridPen = new Pen(Color.FromArgb(40, 70, 95)) { DashStyle = DashStyle.Dot };

            public HistoryChart()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                BackColor = Surface;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(BackColor);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var plot = new Rectangle(44, 22, Math.Max(20, Width - 56), Math.Max(20, Height - 44));
                DateTime now = DateTime.UtcNow;

                var all = Enumerable.Range(0, 4).Select(History).ToArray();
                float top = 15;
                foreach (var h in all) foreach (var s in h) if (s.Locked) top = Math.Max(top, s.Mer + 2);
                top = (float)Math.Ceiling(top / 5) * 5;

                TextRenderer.DrawText(g, "MER (dB), last 10 minutes", Small, new Point(plot.Left, 4), Muted);
                for (int db = 0; db <= top; db += 5)
                {
                    float y = plot.Bottom - db / top * plot.Height;
                    g.DrawLine(GridPen, plot.Left, y, plot.Right, y);
                    TextRenderer.DrawText(g, db.ToString(), Small, new Rectangle(0, (int)y - 8, plot.Left - 4, 16), Muted,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                }
                for (int m = 0; m <= 10; m += 2)
                {
                    float x = plot.Right - m / 10f * plot.Width;
                    g.DrawLine(GridPen, x, plot.Top, x, plot.Bottom);
                    TextRenderer.DrawText(g, m == 0 ? "now" : "-" + m + " min", Small, new Rectangle((int)x - 30, plot.Bottom + 3, 60, 16), Muted,
                        TextFormatFlags.HorizontalCenter);
                }
                using (var border = new Pen(Border)) g.DrawRectangle(border, plot);

                int legendX = plot.Left + 170;
                for (int rx = 0; rx < 4; rx++)
                {
                    using (var pen = new Pen(RxColours[rx], 1.6f))
                    {
                        var run = new List<PointF>();
                        foreach (var s in all[rx])
                        {
                            float x = plot.Right - (float)((now - s.At).TotalSeconds / HistorySeconds) * plot.Width;
                            if (!s.Locked) { DrawRun(g, pen, run); run.Clear(); continue; }
                            run.Add(new PointF(x, plot.Bottom - Math.Max(0, Math.Min(top, s.Mer)) / top * plot.Height));
                        }
                        DrawRun(g, pen, run);
                    }
                    var last = all[rx].LastOrDefault();
                    string label = "RX" + (rx + 1) + (all[rx].Length > 0 && last.Locked ? " " + last.Mer.ToString("0.0", CultureInfo.InvariantCulture) : " —");
                    TextRenderer.DrawText(g, label, Small, new Point(legendX + rx * 80, 4), RxColours[rx]);
                }
            }

            private static void DrawRun(Graphics g, Pen pen, List<PointF> run)
            {
                if (run.Count >= 2) g.DrawLines(pen, run.ToArray());
                else if (run.Count == 1) g.DrawEllipse(pen, run[0].X - 1, run[0].Y - 1, 2, 2);
            }
        }
    }
}
