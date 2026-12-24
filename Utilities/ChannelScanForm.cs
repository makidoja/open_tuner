using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace opentuner.Utilities
{
    /// <summary>Edit one receiver's scan list: frequency, LO, SR, RF input, settle and tail per channel.</summary>
    public class ChannelScanForm : Form
    {
        private static readonly Color Back = Color.FromArgb(8, 20, 33), Surface = Color.FromArgb(13, 28, 45),
            Surface2 = Color.FromArgb(18, 38, 60), Line = Color.FromArgb(37, 67, 94), TextC = Color.FromArgb(242, 247, 252),
            Muted = Color.FromArgb(150, 170, 190), Accent = Color.FromArgb(30, 136, 229), Select = Color.FromArgb(28, 70, 120);

        private readonly DataGridView _grid = new DataGridView();
        private readonly CheckBox _atStart = new CheckBox();
        private readonly Func<ScanChannel> _current;
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public List<ScanChannel> Result { get; private set; }
        public bool AtStart { get { return _atStart.Checked; } }

        /// <param name="current">The receiver's tune box now, for ADD CURRENT.</param>
        public ChannelScanForm(int rx, List<ScanChannel> list, bool atStart, Func<ScanChannel> current)
        {
            _current = current;
            Text = "Scan list: RX " + (char)('A' + rx);
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(700, 460);
            MinimumSize = new Size(620, 360);
            BackColor = Back; ForeColor = TextC;
            Font = new Font("Segoe UI", 9f);
            ShowInTaskbar = false;

            var help = new Label
            {
                Text = "SCAN steps through these channels. Settle: seconds to look for a lock before the next channel. " +
                       "Tail: seconds to wait after a locked signal drops before scanning on. TUNE stops the scan.",
                ForeColor = Muted, Location = new Point(12, 10), Size = new Size(676, 36),
                Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right
            };

            _grid.Location = new Point(12, 50);
            _grid.Size = new Size(676, 300);
            _grid.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right | AnchorStyles.Bottom;
            _grid.AllowUserToAddRows = false;
            _grid.AllowUserToResizeRows = false;
            _grid.RowHeadersVisible = false;
            _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            _grid.MultiSelect = false;
            _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            _grid.BackgroundColor = Surface;
            _grid.BorderStyle = BorderStyle.FixedSingle;
            _grid.GridColor = Line;
            _grid.EnableHeadersVisualStyles = false;
            _grid.ColumnHeadersDefaultCellStyle.BackColor = Surface2;
            _grid.ColumnHeadersDefaultCellStyle.ForeColor = TextC;
            _grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Surface2;
            _grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
            _grid.DefaultCellStyle.BackColor = Surface;
            _grid.DefaultCellStyle.ForeColor = TextC;
            _grid.DefaultCellStyle.SelectionBackColor = Select;
            _grid.DefaultCellStyle.SelectionForeColor = TextC;
            _grid.RowTemplate.Height = 26;
            _grid.Columns.Add(TextCol("freq", "Frequency (MHz)", 24));
            _grid.Columns.Add(TextCol("lo", "LO (MHz)", 16));
            _grid.Columns.Add(TextCol("sr", "SR (kS)", 12));
            var rf = new DataGridViewComboBoxColumn { Name = "rf", HeaderText = "RF input", FillWeight = 12, FlatStyle = FlatStyle.Flat, DisplayStyle = DataGridViewComboBoxDisplayStyle.ComboBox };
            rf.Items.AddRange("A", "B");
            rf.DefaultCellStyle.BackColor = Surface2; rf.DefaultCellStyle.ForeColor = TextC;
            _grid.Columns.Add(rf);
            _grid.Columns.Add(TextCol("settle", "Settle (s)", 12));
            _grid.Columns.Add(TextCol("tail", "Tail (s)", 12));
            _grid.EditingControlShowing += (s, e) =>
            {
                e.Control.BackColor = Surface2; e.Control.ForeColor = TextC;
            };
            _grid.DataError += (s, e) => { e.ThrowException = false; };
            foreach (var c in list) AddRow(c);

            int by = 360;
            Button add = Btn("ADD CURRENT", 12, by, 116), addBlank = Btn("ADD", 134, by, 70), del = Btn("REMOVE", 210, by, 84),
                up = Btn("UP", 300, by, 56), down = Btn("DOWN", 362, by, 66);
            add.Click += (s, e) => { var c = _current?.Invoke(); if (c != null) SelectRow(AddRow(c)); };
            addBlank.Click += (s, e) => SelectRow(AddRow(new ScanChannel { FreqMHz = 1255.000M, SrKs = 333 }));
            del.Click += (s, e) => { var r = Row(); if (r >= 0) { _grid.Rows.RemoveAt(r); if (_grid.Rows.Count > 0) SelectRow(Math.Min(r, _grid.Rows.Count - 1)); } };
            up.Click += (s, e) => Move(-1);
            down.Click += (s, e) => Move(1);

            _atStart.Text = "Start scanning when this receiver connects (CONNECT, or when DATV-OT starts and connects)";
            _atStart.Checked = atStart;
            _atStart.ForeColor = TextC;
            _atStart.AutoSize = true;
            _atStart.Location = new Point(12, 398);
            _atStart.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;

            Button save = Btn("SAVE", 0, 0, 90), cancel = Btn("CANCEL", 0, 0, 90);
            save.BackColor = Accent; save.FlatAppearance.BorderColor = Accent;
            save.Location = new Point(ClientSize.Width - 200, 422); cancel.Location = new Point(ClientSize.Width - 102, 422);
            save.Anchor = cancel.Anchor = AnchorStyles.Right | AnchorStyles.Bottom;
            foreach (var b in new[] { add, addBlank, del, up, down }) b.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
            save.Click += (s, e) => { if (Collect()) { DialogResult = DialogResult.OK; Close(); } };
            cancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            AcceptButton = null; CancelButton = cancel;

            Controls.AddRange(new Control[] { help, _grid, add, addBlank, del, up, down, _atStart, save, cancel });
        }

        private static DataGridViewTextBoxColumn TextCol(string name, string header, float weight)
        {
            return new DataGridViewTextBoxColumn { Name = name, HeaderText = header, FillWeight = weight, SortMode = DataGridViewColumnSortMode.NotSortable };
        }

        private Button Btn(string text, int x, int y, int w)
        {
            var b = new Button { Text = text, Location = new Point(x, y), Size = new Size(w, 30), FlatStyle = FlatStyle.Flat, BackColor = Surface2, ForeColor = TextC, Font = new Font("Segoe UI Semibold", 8.5f) };
            b.FlatAppearance.BorderColor = Line;
            return b;
        }

        private int AddRow(ScanChannel c)
        {
            return _grid.Rows.Add(c.FreqMHz.ToString("0.000", Inv), c.LoMHz.ToString("0.###", Inv), c.SrKs.ToString(Inv),
                c.Rf == 1 ? "B" : "A", c.SettleS.ToString(Inv), c.TailS.ToString(Inv));
        }

        private int Row() { return _grid.CurrentRow != null ? _grid.CurrentRow.Index : -1; }

        private void SelectRow(int r)
        {
            if (r < 0 || r >= _grid.Rows.Count) return;
            _grid.ClearSelection();
            _grid.Rows[r].Selected = true;
            _grid.CurrentCell = _grid.Rows[r].Cells[0];
        }

        private void Move(int by)
        {
            int r = Row(), to = r + by;
            if (r < 0 || to < 0 || to >= _grid.Rows.Count) return;
            _grid.EndEdit();
            var row = _grid.Rows[r];
            _grid.Rows.RemoveAt(r);
            _grid.Rows.Insert(to, row);
            SelectRow(to);
        }

        private bool Collect()
        {
            _grid.EndEdit();
            var list = new List<ScanChannel>();
            for (int i = 0; i < _grid.Rows.Count; i++)
            {
                var row = _grid.Rows[i];
                decimal f, lo; int sr, settle, tail;
                string Cell(string n) { return Convert.ToString(row.Cells[n].Value, Inv)?.Trim().Replace(',', '.') ?? ""; }
                if (!decimal.TryParse(Cell("freq"), NumberStyles.Number, Inv, out f) || f < 50 || f > 15000) return Bad(i, "frequency in MHz, e.g. 1255.000");
                if (Cell("lo").Length == 0) lo = 0;
                else if (!decimal.TryParse(Cell("lo"), NumberStyles.Number, Inv, out lo) || lo < 0 || lo > 15000) return Bad(i, "LO in MHz (0 for none, 9750 for QO-100)");
                if (!int.TryParse(Cell("sr"), NumberStyles.Integer, Inv, out sr) || sr < 33 || sr > 30000) return Bad(i, "symbol rate in kS, e.g. 333 or 1500");
                if (!int.TryParse(Cell("settle"), NumberStyles.Integer, Inv, out settle) || settle < 1 || settle > 600) return Bad(i, "settle period in seconds (1 to 600)");
                if (!int.TryParse(Cell("tail"), NumberStyles.Integer, Inv, out tail) || tail < 0 || tail > 3600) return Bad(i, "tail period in seconds (0 to 3600)");
                list.Add(new ScanChannel { FreqMHz = f, LoMHz = lo, SrKs = sr, Rf = Cell("rf") == "B" ? 1 : 0, SettleS = settle, TailS = tail });
            }
            Result = list;
            return true;
        }

        private bool Bad(int row, string what)
        {
            SelectRow(row);
            MessageBox.Show(this, "Channel " + (row + 1) + ": enter the " + what + ".", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }
    }
}
