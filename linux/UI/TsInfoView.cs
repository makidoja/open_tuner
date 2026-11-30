using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using OpenTuner.Linux.Core;

namespace OpenTuner.Linux.UI
{
    /// <summary>
    /// TS Info tab: measured transport stream bitrate (total and without null
    /// packets) over the last two minutes, plus the stream details.
    /// </summary>
    public sealed class TsInfoView : Control
    {
        private double[] _total = new double[0], _useful = new double[0];
        private double _kbps, _usefulKbps, _nullPct = double.NaN;
        private ReceiverStatus _st = new ReceiverStatus();
        private static readonly Color TotalColour = Color.FromRgb(28, 139, 253);
        private static readonly Color UsefulColour = Color.FromRgb(60, 200, 90);

        public TsInfoView() { ClipToBounds = true; }

        public void UpdateStats(TsStats s)
        {
            _total = s.History();
            _useful = s.UsefulHistory();
            _kbps = s.Kbps; _usefulKbps = s.UsefulKbps; _nullPct = s.NullPercent;
            InvalidateVisual();
        }

        public void UpdateStatus(ReceiverStatus st) { _st = st; InvalidateVisual(); }

        private static FormattedText T(string s, double size, bool semi, Color c) { return LTheme.T(s, size, semi, c); }
        private static string Or(string s) { return string.IsNullOrWhiteSpace(s) ? "—" : s.Trim(); }

        public override void Render(DrawingContext g)
        {
            g.FillRectangle(LTheme.B(Color.FromRgb(10, 23, 38)), new Rect(Bounds.Size));
            double fs = Math.Max(8.5, Math.Min(11.5, (Bounds.Height - 10) / 7 / 1.45));
            double labelW = T("Video / audio", fs, false, LTheme.Muted).Width + 10;
            double textW = Math.Min(labelW + 150, Bounds.Width * 0.45);
            var graph = new Rect(textW + 16, 8, Math.Max(40, Bounds.Width - textW - 26), Math.Max(30, Bounds.Height - 30));

            // ---- text column
            string[,] rows =
            {
                { "TS bitrate", _kbps > 0 ? _kbps.ToString("0", CultureInfo.InvariantCulture) + " kb/s" : "—" },
                { "Without nulls", _kbps > 0 ? _usefulKbps.ToString("0", CultureInfo.InvariantCulture) + " kb/s" : "—" },
                { "Null packets", double.IsNaN(_nullPct) ? "—" : _nullPct.ToString("0", CultureInfo.InvariantCulture) + " %" },
                { "Service", Or(_st.Service) },
                { "Provider", Or(_st.Provider) },
                { "Video / audio", Or(_st.VideoType) + " / " + Or(_st.AudioType) },
                { "TS to", string.IsNullOrEmpty(_st.TsAddress) ? "—" : _st.TsAddress + ":" + _st.TsPort }
            };
            double y = 6;
            using (g.PushClip(new Rect(0, 0, textW + 8, Bounds.Height)))
            for (int i = 0; i < rows.GetLength(0); i++)
            {
                var label = T(rows[i, 0], fs, false, LTheme.Muted);
                var value = T(rows[i, 1], fs, true, LTheme.Text);
                if (y + label.Height > Bounds.Height) break;
                g.DrawText(label, new Point(10, y));
                g.DrawText(value, new Point(10 + labelW, y));
                y += label.Height + 1;
            }

            // ---- graph
            g.FillRectangle(LTheme.B(Color.FromRgb(7, 19, 31)), graph);
            g.DrawRectangle(new Pen(LTheme.B(Color.FromRgb(40, 70, 95)), 1), graph);
            double max = 100;
            foreach (double v in _total) max = Math.Max(max, v);
            max = Math.Ceiling(max * 1.15 / 100) * 100;
            var grid = new Pen(new SolidColorBrush(Color.FromArgb(50, 142, 165, 190)), 1, DashStyle.Dot);
            for (int i = 1; i < 4; i++)
            {
                double gy = graph.Bottom - graph.Height * i / 4;
                g.DrawLine(grid, new Point(graph.Left, gy), new Point(graph.Right, gy));
                var l = T((max * i / 4).ToString("0", CultureInfo.InvariantCulture), 9, false, LTheme.Muted);
                g.DrawText(l, new Point(graph.Left + 3, gy - l.Height));
            }
            Line(g, graph, _total, max, TotalColour);
            Line(g, graph, _useful, max, UsefulColour);
            var key1 = T("■ TS kb/s", 10, true, TotalColour);
            var key2 = T("■ without nulls", 10, true, UsefulColour);
            var span = T("last 2 minutes", 10, false, LTheme.Muted);
            g.DrawText(key1, new Point(graph.Left, graph.Bottom + 3));
            g.DrawText(key2, new Point(graph.Left + key1.Width + 12, graph.Bottom + 3));
            g.DrawText(span, new Point(graph.Right - span.Width, graph.Bottom + 3));
        }

        private static void Line(DrawingContext g, Rect r, double[] data, double max, Color c)
        {
            if (data.Length < 2) return;
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                int n = TsStats.HistorySeconds;
                int offset = n - data.Length;
                for (int i = 0; i < data.Length; i++)
                {
                    double x = r.Left + (offset + i) / (double)(n - 1) * r.Width;
                    double y = r.Bottom - Math.Min(1, data[i] / max) * r.Height;
                    if (i == 0) ctx.BeginFigure(new Point(x, y), false); else ctx.LineTo(new Point(x, y));
                }
                ctx.EndFigure(false);
            }
            g.DrawGeometry(null, new Pen(new SolidColorBrush(c), 1.6), geo);
        }
    }
}
