using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OpenTuner.Linux.Core;

namespace OpenTuner.Linux.UI
{
    /// <summary>
    /// Last heard and MER history (after DH1RK's OpenReceiver; as the Windows app): each receiver's MER over the last
    /// 10 minutes, and the stations heard. Opened from HEARD on the spectrum, or a click on a receiver's MER.
    /// </summary>
    public sealed class LastHeardWindow : Window
    {
        private static LastHeardWindow _open;

        public static void ShowFor(Window owner)
        {
            if (_open != null) { _open.Activate(); return; }
            _open = new LastHeardWindow();
            _open.Closed += (s, e) => _open = null;
            if (owner != null) _open.Show(owner); else _open.Show();
        }

        private readonly HistoryChart _chart = new HistoryChart();
        private readonly StackPanel _rows = new StackPanel();
        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        private string _signature = "";

        private static readonly string[] Headers = { "Last heard", "Callsign", "Frequency", "SR", "RX", "Best MER", "First heard" };
        private const string Columns = "120,*,100,60,40,80,120";

        private LastHeardWindow()
        {
            Title = "DATV-OT - Last heard and MER history";
            Width = 900; Height = 620; MinWidth = 700; MinHeight = 400;   // never narrower than the columns
            Background = LTheme.B(LTheme.Bg);
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            _chart.Height = 230;
            var clear = LTheme.Button("CLEAR LIST");
            clear.Click += async (s, e) =>
            {
                if (await Dialogs.Confirm(this, "Last heard", "Clear the Last heard list?")) { LastHeard.Clear(); Fill(true); }
            };
            var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Margin = new Thickness(10, 8) };
            bar.Children.Add(LTheme.Label("LAST HEARD", 12, true, LTheme.Muted));
            bar.Children.Add(clear);

            var header = Row(Headers, LTheme.Muted, true);
            var list = new ScrollViewer { Content = _rows };
            var dock = new DockPanel();
            DockPanel.SetDock(_chart, Dock.Top); dock.Children.Add(_chart);
            DockPanel.SetDock(bar, Dock.Top); dock.Children.Add(bar);
            DockPanel.SetDock(header, Dock.Top); dock.Children.Add(header);
            dock.Children.Add(list);
            Content = dock;

            _timer.Tick += (s, e) => { _chart.InvalidateVisual(); Fill(false); };
            Opened += (s, e) => { Fill(true); _timer.Start(); };
            Closed += (s, e) => _timer.Stop();
        }

        private static Grid Row(string[] cells, Color colour, bool semi)
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns), Margin = new Thickness(10, 2) };
            for (int i = 0; i < cells.Length; i++)
            {
                var t = LTheme.Label(cells[i], 12, semi, colour);
                if (i >= 2 && i <= 5) t.HorizontalAlignment = HorizontalAlignment.Right;
                t.Margin = new Thickness(0, 0, 10, 0);
                Grid.SetColumn(t, i);
                g.Children.Add(t);
            }
            return g;
        }

        private void Fill(bool force)
        {
            var stations = LastHeard.Stations();
            string sig = stations.Length + "|" + (stations.Length > 0 ? stations[0].LastHeard.Ticks + stations[0].Callsign : "");
            if (!force && sig == _signature) return;
            _signature = sig;
            _rows.Children.Clear();
            foreach (var s in stations)
            {
                _rows.Children.Add(Row(new[]
                {
                    When(s.LastHeard), s.Callsign,
                    s.FrequencyMHz.ToString("0.000", CultureInfo.InvariantCulture),
                    s.SymbolRateKs.ToString(CultureInfo.InvariantCulture),
                    s.Receiver.ToString(CultureInfo.InvariantCulture),
                    s.BestMer.ToString("0.0", CultureInfo.InvariantCulture) + " dB",
                    When(s.FirstHeard)
                }, LTheme.Text, false));
            }
        }

        private static string When(DateTime utc)
        {
            DateTime local = utc.ToLocalTime();
            return local.Date == DateTime.Today ? local.ToString("HH:mm:ss") : local.ToString("dd MMM HH:mm");
        }

        /// <summary>MER of each receiver over the last 10 minutes (gaps where it had no lock).</summary>
        private sealed class HistoryChart : Control
        {
            public override void Render(DrawingContext g)
            {
                double w = Bounds.Width, h = Bounds.Height;
                g.FillRectangle(LTheme.B(LTheme.Surface), new Rect(0, 0, w, h));
                var plot = new Rect(44, 24, Math.Max(20, w - 56), Math.Max(20, h - 48));
                DateTime now = DateTime.UtcNow;
                var all = Enumerable.Range(0, LinuxSettings.MaxReceivers).Select(LastHeard.HistoryOf).ToArray();
                double top = 15;
                foreach (var hist in all) foreach (var s in hist) if (s.Locked) top = Math.Max(top, s.Mer + 2);
                top = Math.Ceiling(top / 5) * 5;

                var grid = new Pen(new SolidColorBrush(Color.FromRgb(40, 70, 95)), 1, new DashStyle(new double[] { 1, 3 }, 0));
                Text(g, "MER (dB), last 10 minutes", plot.Left, 4, LTheme.Muted);
                for (int db = 0; db <= top; db += 5)
                {
                    double y = plot.Bottom - db / top * plot.Height;
                    g.DrawLine(grid, new Point(plot.Left, y), new Point(plot.Right, y));
                    Text(g, db.ToString(CultureInfo.InvariantCulture), 8, y - 8, LTheme.Muted);
                }
                for (int m = 0; m <= 10; m += 2)
                {
                    double x = plot.Right - m / 10.0 * plot.Width;
                    g.DrawLine(grid, new Point(x, plot.Top), new Point(x, plot.Bottom));
                    Text(g, m == 0 ? "now" : "-" + m + " min", x - 16, plot.Bottom + 4, LTheme.Muted);
                }
                g.DrawRectangle(null, new Pen(LTheme.B(LTheme.Border), 1), plot);

                for (int rx = 0; rx < LinuxSettings.MaxReceivers; rx++)
                {
                    Color c = QuickTuneView.ReceiverColour(rx);
                    var pen = new Pen(new SolidColorBrush(c), 1.6);
                    var run = new List<Point>();
                    foreach (var s in all[rx])
                    {
                        double x = plot.Right - (now - s.At).TotalSeconds / LastHeard.HistorySeconds * plot.Width;
                        if (!s.Locked) { DrawRun(g, pen, run); run.Clear(); continue; }
                        run.Add(new Point(x, plot.Bottom - Math.Max(0, Math.Min(top, s.Mer)) / top * plot.Height));
                    }
                    DrawRun(g, pen, run);
                    var last = all[rx].Length > 0 ? all[rx][all[rx].Length - 1] : default;
                    Text(g, "RX" + (char)('A' + rx) + (all[rx].Length > 0 && last.Locked ? " " + last.Mer.ToString("0.0", CultureInfo.InvariantCulture) : " —"),
                        plot.Left + 190 + rx * 80, 4, c);
                }
            }

            private static void DrawRun(DrawingContext g, Pen pen, List<Point> run)
            {
                for (int i = 1; i < run.Count; i++) g.DrawLine(pen, run[i - 1], run[i]);
                if (run.Count == 1) g.DrawEllipse(null, pen, run[0], 1, 1);
            }

            private static void Text(DrawingContext g, string s, double x, double y, Color c)
            {
                var ft = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(FontFamily.Default), 11, new SolidColorBrush(c));
                g.DrawText(ft, new Point(x, y));
            }
        }
    }
}
