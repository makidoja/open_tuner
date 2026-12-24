using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OpenTuner.Linux.Core;

namespace OpenTuner.Linux.UI
{
    /// <summary>Edit one receiver's scan list: frequency, LO, SR, RF input, settle and tail per channel.</summary>
    public sealed class ChannelScanWindow : Window
    {
        private sealed class RowCtl
        {
            public TextBox Freq, Lo, Sr, Settle, Tail;
            public ComboBox Rf;
        }

        private const string Columns = "*,90,80,70,72,64,96";
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private readonly List<RowCtl> _rows = new List<RowCtl>();
        private readonly StackPanel _list = new StackPanel { Spacing = 4 };
        private readonly CheckBox _atStart = new CheckBox();
        private readonly TextBlock _error = LTheme.Label("", 12, false, LTheme.Amber);
        private readonly Func<ScanChannel> _current;

        /// <summary>The list saved (null: cancelled).</summary>
        public List<ScanChannel> Result { get; private set; }
        public bool AtStart => _atStart.IsChecked == true;

        public ChannelScanWindow(int rx, List<ScanChannel> list, bool atStart, Func<ScanChannel> current)
        {
            _current = current;
            Title = "DATV-OT - Scan list: RX " + (char)('A' + rx);
            Width = 760; Height = 520; MinWidth = 680; MinHeight = 360;
            Background = LTheme.B(LTheme.Bg);
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var help = new TextBlock
            {
                Text = "SCAN steps through these channels. Settle: seconds to look for a lock before the next channel. " +
                       "Tail: seconds to wait after a locked signal drops before scanning on. TUNE stops the scan.",
                Foreground = LTheme.B(LTheme.Muted), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 10, 12, 6)
            };
            var header = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns), Margin = new Thickness(12, 4, 12, 2) };
            string[] heads = { "Frequency (MHz)", "LO (MHz)", "SR (kS)", "RF input", "Settle (s)", "Tail (s)", "" };
            for (int i = 0; i < heads.Length; i++)
            {
                var t = LTheme.Label(heads[i], 11, true, LTheme.Muted);
                t.Margin = new Thickness(2, 0);
                Grid.SetColumn(t, i); header.Children.Add(t);
            }
            foreach (var c in list) AddRow(c);
            var scroll = new ScrollViewer { Content = _list, Margin = new Thickness(12, 0, 12, 0) };

            var addCurrent = LTheme.Button("ADD CURRENT");
            addCurrent.Click += (s, e) => { var c = _current?.Invoke(); if (c != null) AddRow(c); };
            var add = LTheme.Button("ADD");
            add.Click += (s, e) => AddRow(new ScanChannel { FreqMHz = 1255.000M, SrKs = 333 });
            var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(12, 8) };
            tools.Children.Add(addCurrent); tools.Children.Add(add);

            _atStart.Content = new TextBlock { Text = "Start scanning when this receiver connects (CONNECT, or when DATV-OT starts and connects)", Foreground = LTheme.B(LTheme.Text) };
            _atStart.IsChecked = atStart;
            _atStart.Margin = new Thickness(12, 0, 12, 4);

            var save = LTheme.Button("SAVE", true);
            save.Click += (s, e) => { if (Collect()) Close(); };
            var cancel = LTheme.Button("CANCEL");
            cancel.Click += (s, e) => { Result = null; Close(); };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12, 6, 12, 12) };
            _error.VerticalAlignment = VerticalAlignment.Center;
            _error.Margin = new Thickness(0, 0, 12, 0);
            buttons.Children.Add(_error); buttons.Children.Add(save); buttons.Children.Add(cancel);

            var dock = new DockPanel();
            DockPanel.SetDock(help, Dock.Top); dock.Children.Add(help);
            DockPanel.SetDock(header, Dock.Top); dock.Children.Add(header);
            DockPanel.SetDock(buttons, Dock.Bottom); dock.Children.Add(buttons);
            DockPanel.SetDock(_atStart, Dock.Bottom); dock.Children.Add(_atStart);
            DockPanel.SetDock(tools, Dock.Bottom); dock.Children.Add(tools);
            dock.Children.Add(scroll);
            Content = dock;
        }

        private void AddRow(ScanChannel c)
        {
            var r = new RowCtl
            {
                Freq = Box(c.FreqMHz.ToString("0.000", Inv)),
                Lo = Box(c.LoMHz.ToString("0.###", Inv)),
                Sr = Box(c.SrKs.ToString(Inv)),
                Settle = Box(c.SettleS.ToString(Inv)),
                Tail = Box(c.TailS.ToString(Inv)),
                Rf = LTheme.Combo()
            };
            r.Rf.Items.Add("A"); r.Rf.Items.Add("B");
            r.Rf.SelectedIndex = c.Rf == 1 ? 1 : 0;
            r.Rf.HorizontalAlignment = HorizontalAlignment.Stretch;
            r.Rf.Margin = new Thickness(2, 0);
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns), Height = 34 };
            Control[] cells = { r.Freq, r.Lo, r.Sr, r.Rf, r.Settle, r.Tail };
            for (int i = 0; i < cells.Length; i++) { Grid.SetColumn(cells[i], i); g.Children.Add(cells[i]); }
            var up = Small("▲"); var down = Small("▼"); var del = Small("✕");
            var ops = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(4, 0, 0, 0) };
            ops.Children.Add(up); ops.Children.Add(down); ops.Children.Add(del);
            Grid.SetColumn(ops, 6); g.Children.Add(ops);
            up.Click += (s, e) => Move(r, g, -1);
            down.Click += (s, e) => Move(r, g, 1);
            del.Click += (s, e) => { int i = _rows.IndexOf(r); if (i >= 0) { _rows.RemoveAt(i); _list.Children.RemoveAt(i); } };
            _rows.Add(r);
            _list.Children.Add(g);
        }

        private void Move(RowCtl r, Grid g, int by)
        {
            int i = _rows.IndexOf(r), to = i + by;
            if (i < 0 || to < 0 || to >= _rows.Count) return;
            _rows.RemoveAt(i); _list.Children.RemoveAt(i);
            _rows.Insert(to, r); _list.Children.Insert(to, g);
        }

        private static TextBox Box(string text)
        {
            var t = LTheme.TextBox();
            t.Text = text;
            t.Margin = new Thickness(2, 0);
            t.VerticalAlignment = VerticalAlignment.Center;
            return t;
        }

        private static Button Small(string text)
        {
            var b = LTheme.Button(text);
            b.MinWidth = 28; b.Width = 28; b.Padding = new Thickness(0);
            b.HorizontalContentAlignment = HorizontalAlignment.Center;
            return b;
        }

        private bool Collect()
        {
            var list = new List<ScanChannel>();
            for (int i = 0; i < _rows.Count; i++)
            {
                var r = _rows[i];
                decimal f, lo; int sr, settle, tail;
                string T(TextBox b) => (b.Text ?? "").Trim().Replace(',', '.');
                if (!decimal.TryParse(T(r.Freq), NumberStyles.Number, Inv, out f) || f < 50 || f > 15000) return Bad(i, "frequency in MHz, e.g. 1255.000");
                if (T(r.Lo).Length == 0) lo = 0;
                else if (!decimal.TryParse(T(r.Lo), NumberStyles.Number, Inv, out lo) || lo < 0 || lo > 15000) return Bad(i, "LO in MHz (0 for none)");
                if (!int.TryParse(T(r.Sr), NumberStyles.Integer, Inv, out sr) || sr < 33 || sr > 9000) return Bad(i, "SR in kS, e.g. 333");
                if (!int.TryParse(T(r.Settle), NumberStyles.Integer, Inv, out settle) || settle < 1 || settle > 600) return Bad(i, "settle in seconds (1 to 600)");
                if (!int.TryParse(T(r.Tail), NumberStyles.Integer, Inv, out tail) || tail < 0 || tail > 3600) return Bad(i, "tail in seconds (0 to 3600)");
                list.Add(new ScanChannel { FreqMHz = f, LoMHz = lo, SrKs = sr, Rf = r.Rf.SelectedIndex == 1 ? 1 : 0, SettleS = settle, TailS = tail });
            }
            Result = list;
            return true;
        }

        private bool Bad(int row, string what)
        {
            _error.Text = "Channel " + (row + 1) + ": enter the " + what + ".";
            return false;
        }
    }
}
