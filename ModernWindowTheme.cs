using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace opentuner
{
    internal static class ModernWindowTheme
    {
        private static readonly Color Bg = Color.FromArgb(7, 17, 29);
        private static readonly Color Surface = Color.FromArgb(13, 28, 45);
        private static readonly Color Surface2 = Color.FromArgb(18, 38, 60);
        private static readonly Color Border = Color.FromArgb(37, 67, 94);
        private static readonly Color Accent = Color.FromArgb(28, 139, 253);
        private static readonly Color Text = Color.FromArgb(242, 247, 252);
        private static readonly Color Muted = Color.FromArgb(142, 165, 190);

        private static readonly HashSet<IntPtr> StyledForms = new HashSet<IntPtr>();
        private static readonly HashSet<IntPtr> StyledTabs = new HashSet<IntPtr>();
        private static readonly HashSet<ComboBox> StyledCombos = new HashSet<ComboBox>();
        private static readonly HashSet<Control> HookedContainers = new HashSet<Control>();
        private static readonly Dictionary<ComboBox, Button> ModernComboButtons = new Dictionary<ComboBox, Button>();
        private static readonly ToolStripRenderer DarkRenderer = new ToolStripProfessionalRenderer(new DarkColorTable());
        private static bool enabled;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        public static void EnableGlobalStyling()
        {
            if (enabled) return;
            enabled = true;

            ToolStripManager.Renderer = DarkRenderer;

            // Style each window as it is about to be shown (WM_SHOWWINDOW comes before its first paint), so
            // it opens dark: styling it at the next idle let it show white first, then flash to dark.
            try
            {
                _showHookProc = ShowHook;
                _showHook = SetWindowsHookEx(WH_CALLWNDPROC, _showHookProc, IntPtr.Zero, GetCurrentThreadId());
            }
            catch { _showHook = IntPtr.Zero; }

            // And any window that slipped past (shown before this, or on another path).
            Application.Idle += delegate
            {
                try
                {
                    foreach (Form form in Application.OpenForms)
                        StyleForm(form);
                }
                catch
                {
                }
            };
        }

        private static void StyleForm(Form form)
        {
            if (form == null || form.IsDisposed || !form.IsHandleCreated)
                return;

            if (StyledForms.Contains(form.Handle))
                return;
            IntPtr handle = form.Handle;
            StyledForms.Add(handle);
            form.HandleDestroyed += delegate { StyledForms.Remove(handle); };   // a later window may get the same handle

            if (form is ModernConceptForm)
            {
                ApplyDarkTitleBar(form);
                StyleModernInputsRecursive(form.Controls);
                HookDynamicControls(form);
            }
            else
            {
                Apply(form);
                // Styled before it shows: its controls all report hidden then, so the pick-from-list
                // selectors (which only replace visible combos) are done again once it is shown.
                // (Visible already reads true while it is being shown, so always.)
                form.Shown += delegate { try { ModernSelectorFixPass.StyleDialogListSelectors(form); } catch { } };
            }
            // Rounded buttons, fields and selectors (as the Linux version) on every window.
            ModernRoundedStyle.AttachForm(form);
        }

        private const int WH_CALLWNDPROC = 4;
        private const int WM_SHOWWINDOW = 0x0018;
        private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
        private static HookProc _showHookProc;   // kept: the hook calls it for the life of the app
        private static IntPtr _showHook;

        [StructLayout(LayoutKind.Sequential)]
        private struct CWPSTRUCT { public IntPtr lParam; public IntPtr wParam; public int message; public IntPtr hwnd; }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, int dwThreadId);
        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll")]
        private static extern int GetCurrentThreadId();

        private static IntPtr ShowHook(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0)
            {
                try
                {
                    var msg = (CWPSTRUCT)Marshal.PtrToStructure(lParam, typeof(CWPSTRUCT));
                    if (msg.message == WM_SHOWWINDOW && msg.wParam != IntPtr.Zero && !StyledForms.Contains(msg.hwnd))
                    {
                        // Not the main window: its own passes build the toolbar first (styled
                        // early, its LNB selectors were copied into a second set).
                        Form form = Control.FromHandle(msg.hwnd) as Form;
                        if (form != null && !(form is ModernConceptForm)) StyleForm(form);
                    }
                }
                catch { }
            }
            return CallNextHookEx(_showHook, code, wParam, lParam);
        }

        public static void Apply(Form form)
        {
            if (form == null) return;

            form.BackColor = Bg;
            form.ForeColor = Text;
            form.Font = new Font("Segoe UI", 9f);
            ApplyDarkTitleBar(form);
            StyleChildren(form.Controls);
            HookDynamicControls(form);
        }

        public static void ThemeComboBox(ComboBox cb)
        {
            if (cb == null || cb.IsDisposed || StyledCombos.Contains(cb)) return;

            Form owner = cb.FindForm();
            // The LNB, SR and RF selectors have their own buttons (ModernSelectorFixPass): a second proxy
            // here was put at the front of the toolbar (BringToFront), the stray "LNB B / LNB A" on the left.
            if (owner is ModernConceptForm && cb.Name != null &&
                (cb.Name.StartsWith("ModernLnb", StringComparison.Ordinal) || cb.Name.StartsWith("ModernSrCombo", StringComparison.Ordinal) ||
                 cb.Name.StartsWith("ModernRfInput", StringComparison.Ordinal)))
                return;
            if (owner is ModernConceptForm && cb.Visible)
            {
                ThemeModernComboAsButton(cb);
                return;
            }

            StyledCombos.Add(cb);
            cb.BackColor = Surface2;
            cb.ForeColor = Text;
            cb.FlatStyle = FlatStyle.Flat;
            cb.DrawMode = DrawMode.OwnerDrawFixed;
            cb.ItemHeight = Math.Max(18, cb.Font.Height + 4);
            cb.DrawItem -= DrawComboItem;
            cb.DrawItem += DrawComboItem;
        }

        private static void ThemeModernComboAsButton(ComboBox cb)
        {
            if (cb == null || cb.IsDisposed || cb.Parent == null || ModernComboButtons.ContainsKey(cb)) return;

            StyledCombos.Add(cb);

            Button proxy = new Button
            {
                Bounds = cb.Bounds,
                Anchor = cb.Anchor,
                Dock = cb.Dock,
                FlatStyle = FlatStyle.Flat,
                BackColor = Surface2,
                ForeColor = Text,
                Font = cb.Font,
                TextAlign = ContentAlignment.MiddleLeft,
                Cursor = Cursors.Hand,
                Padding = new Padding(5, 0, 4, 0),
                TabStop = cb.TabStop,
                Enabled = cb.Enabled
            };
            proxy.FlatAppearance.BorderColor = Border;
            proxy.FlatAppearance.BorderSize = 1;

            Action refreshText = delegate
            {
                string value = cb.SelectedItem != null ? cb.GetItemText(cb.SelectedItem) : cb.Text;
                proxy.Text = (value ?? string.Empty) + "  ▼";
            };
            refreshText();

            proxy.Click += delegate
            {
                if (cb.Items.Count == 0) return;

                ContextMenuStrip menu = new ContextMenuStrip
                {
                    Font = cb.Font,
                    ShowImageMargin = false,
                    MinimumSize = new Size(proxy.Width, 0)
                };
                ThemeContextMenu(menu);

                for (int i = 0; i < cb.Items.Count; i++)
                {
                    int index = i;
                    ToolStripMenuItem item = new ToolStripMenuItem(cb.GetItemText(cb.Items[i]))
                    {
                        ForeColor = Text,
                        BackColor = Surface,
                        Checked = i == cb.SelectedIndex
                    };
                    item.Click += delegate
                    {
                        cb.SelectedIndex = index;
                        refreshText();
                    };
                    menu.Items.Add(item);
                }

                ThemeContextMenu(menu);
                menu.Closed += delegate { menu.Dispose(); };
                menu.Show(proxy, new Point(0, proxy.Height));
            };

            cb.SelectedIndexChanged += delegate { if (!proxy.IsDisposed) refreshText(); };
            cb.TextChanged += delegate { if (!proxy.IsDisposed) refreshText(); };
            cb.LocationChanged += delegate { if (!proxy.IsDisposed && cb.Dock == DockStyle.None) proxy.Location = cb.Location; };
            cb.SizeChanged += delegate { if (!proxy.IsDisposed && cb.Dock == DockStyle.None) proxy.Size = cb.Size; };
            cb.EnabledChanged += delegate { if (!proxy.IsDisposed) proxy.Enabled = cb.Enabled; };

            cb.Parent.Controls.Add(proxy);
            proxy.BringToFront();
            ModernComboButtons[cb] = proxy;
            cb.Visible = false;
        }

        public static void ThemeContextMenu(ContextMenuStrip menu)
        {
            if (menu == null) return;
            menu.RenderMode = ToolStripRenderMode.Professional;
            menu.Renderer = DarkRenderer;
            menu.BackColor = Surface;
            menu.ForeColor = Text;
            foreach (ToolStripItem item in menu.Items)
            {
                item.BackColor = Surface;
                item.ForeColor = Text;
            }
        }

        private static void DrawComboItem(object sender, DrawItemEventArgs e)
        {
            ComboBox cb = sender as ComboBox;
            if (cb == null) return;

            bool hasItem = e.Index >= 0 && e.Index < cb.Items.Count;
            bool selected = hasItem && (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            bool editPortion = (e.State & DrawItemState.ComboBoxEdit) == DrawItemState.ComboBoxEdit || !hasItem;

            Color back = selected && !editPortion ? Accent : Surface2;
            Color fore = Text;

            using (Brush b = new SolidBrush(back))
                e.Graphics.FillRectangle(b, e.Bounds);

            string text;
            if (hasItem)
                text = cb.GetItemText(cb.Items[e.Index]);
            else if (cb.SelectedItem != null)
                text = cb.GetItemText(cb.SelectedItem);
            else
                text = cb.Text ?? string.Empty;

            Rectangle r = new Rectangle(e.Bounds.X + 5, e.Bounds.Y,
                Math.Max(1, e.Bounds.Width - 8), e.Bounds.Height);

            TextRenderer.DrawText(e.Graphics, text, cb.Font, r, fore,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            if (selected && !editPortion)
                e.DrawFocusRectangle();
        }

        private static void StyleModernInputsRecursive(Control.ControlCollection controls)
        {
            foreach (Control control in controls)
            {
                ComboBox cb = control as ComboBox;
                if (cb != null)
                    ThemeComboBox(cb);
                else if (control is NumericUpDown)
                {
                    NumericUpDown n = (NumericUpDown)control;
                    n.BackColor = Surface2;
                    n.ForeColor = Text;
                    n.BorderStyle = BorderStyle.FixedSingle;
                }

                if (control.HasChildren)
                    StyleModernInputsRecursive(control.Controls);
            }
        }

        private static void HookDynamicControls(Control parent)
        {
            if (parent == null || parent.IsDisposed || !HookedContainers.Add(parent))
                return;

            parent.ControlAdded += DynamicControlAdded;

            foreach (Control child in parent.Controls)
                HookDynamicControls(child);
        }

        private static void DynamicControlAdded(object sender, ControlEventArgs e)
        {
            try
            {
                Control control = e.Control;
                if (control == null) return;

                Form owner = control.FindForm();
                if (owner is ModernConceptForm)
                {
                    ComboBox modernCombo = control as ComboBox;
                    if (modernCombo != null)
                        ThemeComboBox(modernCombo);
                    else if (control is NumericUpDown)
                    {
                        NumericUpDown n = (NumericUpDown)control;
                        n.BackColor = Surface2;
                        n.ForeColor = Text;
                        n.BorderStyle = BorderStyle.FixedSingle;
                    }
                }
                else
                {
                    StyleControl(control);
                }

                HookDynamicControls(control);
                if (control.HasChildren)
                {
                    if (owner is ModernConceptForm)
                        StyleModernInputsRecursive(control.Controls);
                    else
                        StyleChildren(control.Controls);
                }
            }
            catch
            {
            }
        }

        private static void ApplyDarkTitleBar(Form form)
        {
            try
            {
                int useDark = 1;
                int result = DwmSetWindowAttribute(form.Handle, 20, ref useDark, sizeof(int));
                if (result != 0)
                    DwmSetWindowAttribute(form.Handle, 19, ref useDark, sizeof(int));
            }
            catch
            {
            }
        }

        private static void StyleChildren(Control.ControlCollection controls)
        {
            foreach (Control control in controls)
            {
                StyleControl(control);
                HookDynamicControls(control);
                if (control.HasChildren)
                    StyleChildren(control.Controls);
            }
        }

        private static void StyleControl(Control control)
        {
            if (control == null) return;

            if (control is Button)
            {
                Button b = (Button)control;
                b.UseVisualStyleBackColor = false;
                b.FlatStyle = FlatStyle.Flat;
                b.BackColor = Surface2;
                b.ForeColor = Text;
                b.FlatAppearance.BorderColor = Border;
                b.FlatAppearance.BorderSize = 1;
                return;
            }

            if (control is TextBoxBase)
            {
                TextBoxBase tb = (TextBoxBase)control;
                tb.BackColor = Surface2;
                tb.ForeColor = Text;
                tb.BorderStyle = BorderStyle.FixedSingle;
                return;
            }

            if (control is ComboBox)
            {
                ThemeComboBox((ComboBox)control);
                return;
            }

            if (control is NumericUpDown)
            {
                NumericUpDown n = (NumericUpDown)control;
                n.BackColor = Surface2;
                n.ForeColor = Text;
                n.BorderStyle = BorderStyle.FixedSingle;
                return;
            }

            if (control is ListBox)
            {
                ListBox lb = (ListBox)control;
                lb.BackColor = Surface2;
                lb.ForeColor = Text;
                lb.BorderStyle = BorderStyle.FixedSingle;
                return;
            }

            if (control is CheckedListBox)
            {
                CheckedListBox clb = (CheckedListBox)control;
                clb.BackColor = Surface2;
                clb.ForeColor = Text;
                clb.BorderStyle = BorderStyle.FixedSingle;
                return;
            }

            if (control is ListView)
            {
                ListView lv = (ListView)control;
                lv.BackColor = Surface2;
                lv.ForeColor = Text;
                lv.BorderStyle = BorderStyle.FixedSingle;
                return;
            }

            if (control is TreeView)
            {
                TreeView tv = (TreeView)control;
                tv.BackColor = Surface2;
                tv.ForeColor = Text;
                tv.BorderStyle = BorderStyle.FixedSingle;
                return;
            }

            if (control is DataGridView)
            {
                DataGridView grid = (DataGridView)control;
                grid.BackgroundColor = Surface;
                grid.BorderStyle = BorderStyle.None;
                grid.GridColor = Border;
                grid.EnableHeadersVisualStyles = false;
                grid.DefaultCellStyle.BackColor = Surface2;
                grid.DefaultCellStyle.ForeColor = Text;
                grid.DefaultCellStyle.SelectionBackColor = Accent;
                grid.DefaultCellStyle.SelectionForeColor = Color.White;
                grid.ColumnHeadersDefaultCellStyle.BackColor = Surface;
                grid.ColumnHeadersDefaultCellStyle.ForeColor = Text;
                grid.RowHeadersDefaultCellStyle.BackColor = Surface;
                grid.RowHeadersDefaultCellStyle.ForeColor = Text;
                return;
            }

            if (control is TabControl)
            {
                TabControl tabs = (TabControl)control;
                tabs.BackColor = Bg;
                tabs.ForeColor = Text;
                tabs.DrawMode = TabDrawMode.OwnerDrawFixed;
                if (tabs.IsHandleCreated && !StyledTabs.Contains(tabs.Handle))
                {
                    tabs.DrawItem += DrawTab;
                    StyledTabs.Add(tabs.Handle);
                }
                return;
            }

            if (control is TabPage)
            {
                control.BackColor = Bg;
                control.ForeColor = Text;
                return;
            }

            if (control is GroupBox)
            {
                control.BackColor = Surface;
                control.ForeColor = Text;
                return;
            }

            if (control is Panel || control is SplitContainer || control is TableLayoutPanel || control is FlowLayoutPanel)
            {
                control.BackColor = Bg;
                control.ForeColor = Text;
                return;
            }

            if (control is ToolStrip)
            {
                ToolStrip strip = (ToolStrip)control;
                strip.Renderer = DarkRenderer;
                strip.BackColor = Surface;
                strip.ForeColor = Text;
                foreach (ToolStripItem item in strip.Items)
                {
                    item.BackColor = Surface;
                    item.ForeColor = Text;
                }
                return;
            }

            if (control is Label)
            {
                Label label = (Label)control;
                label.BackColor = Color.Transparent;
                bool looksLikeLink = label.Cursor == Cursors.Hand || label.ForeColor == Color.Blue || label.ForeColor == Color.RoyalBlue;
                label.ForeColor = looksLikeLink ? Accent : Text;
                return;
            }

            if (control is LinkLabel)
            {
                LinkLabel link = (LinkLabel)control;
                link.BackColor = Color.Transparent;
                link.LinkColor = Accent;
                link.ActiveLinkColor = Color.White;
                link.VisitedLinkColor = Accent;
                return;
            }

            if (control is CheckBox || control is RadioButton)
            {
                control.BackColor = Color.Transparent;
                control.ForeColor = Text;
                return;
            }

            if (control is TrackBar)
            {
                control.BackColor = Surface;
                control.ForeColor = Text;
                return;
            }

            if (!(control is PictureBox))
                control.ForeColor = Text;
        }

        private static void DrawTab(object sender, DrawItemEventArgs e)
        {
            try
            {
                TabControl tabs = sender as TabControl;
                if (tabs == null || e.Index < 0 || e.Index >= tabs.TabPages.Count) return;

                Rectangle r = e.Bounds;
                bool selected = e.Index == tabs.SelectedIndex;
                using (Brush back = new SolidBrush(selected ? Surface2 : Surface))
                    e.Graphics.FillRectangle(back, r);
                using (Pen pen = new Pen(Border))
                    e.Graphics.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
                TextRenderer.DrawText(e.Graphics, tabs.TabPages[e.Index].Text, tabs.Font, r,
                    selected ? Color.White : Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
            catch
            {
            }
        }

        private sealed class DarkColorTable : ProfessionalColorTable
        {
            public override Color ToolStripGradientBegin { get { return Surface; } }
            public override Color ToolStripGradientMiddle { get { return Surface; } }
            public override Color ToolStripGradientEnd { get { return Surface; } }
            public override Color MenuStripGradientBegin { get { return Surface; } }
            public override Color MenuStripGradientEnd { get { return Surface; } }
            public override Color ToolStripDropDownBackground { get { return Surface; } }
            public override Color ImageMarginGradientBegin { get { return Surface; } }
            public override Color ImageMarginGradientMiddle { get { return Surface; } }
            public override Color ImageMarginGradientEnd { get { return Surface; } }
            public override Color MenuItemSelected { get { return Surface2; } }
            public override Color MenuItemBorder { get { return Border; } }
            public override Color MenuItemSelectedGradientBegin { get { return Surface2; } }
            public override Color MenuItemSelectedGradientEnd { get { return Surface2; } }
            public override Color MenuItemPressedGradientBegin { get { return Surface2; } }
            public override Color MenuItemPressedGradientMiddle { get { return Surface2; } }
            public override Color MenuItemPressedGradientEnd { get { return Surface2; } }
            public override Color SeparatorDark { get { return Border; } }
            public override Color SeparatorLight { get { return Border; } }
        }
    }
}
