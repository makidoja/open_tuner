using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace opentuner
{
    internal static class ModernFullscreenSupport
    {
        private static readonly Dictionary<int, Form> activeWindows = new Dictionary<int, Form>();

        // Full-screen window that sees ESC and the arrow keys before any child
        // control (or WinForms focus navigation) can consume them.
        private sealed class FullscreenForm : Form, IMessageFilter
        {
            public event Action ExitRequested;
            public event Action<int> MoveRequested;

            private const int WM_RBUTTONUP = 0x0205;
            private const int WM_RBUTTONDOWN = 0x0204;
            private const int WM_CONTEXTMENU = 0x007B;

            [System.Runtime.InteropServices.DllImport("user32.dll")]
            private static extern bool IsChild(IntPtr parent, IntPtr child);

            // Right-click anywhere in the window (including over the video
            // control, which never raises this form's mouse events) closes it.
            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                Application.AddMessageFilter(this);
            }

            protected override void OnFormClosed(FormClosedEventArgs e)
            {
                Application.RemoveMessageFilter(this);
                base.OnFormClosed(e);
            }

            public bool PreFilterMessage(ref Message m)
            {
                if (m.Msg != WM_RBUTTONDOWN && m.Msg != WM_RBUTTONUP && m.Msg != WM_CONTEXTMENU)
                    return false;
                if (IsDisposed || !IsHandleCreated) return false;
                if (m.HWnd != Handle && !IsChild(Handle, m.HWnd)) return false;

                // Close on release; swallow the press and any context menu too.
                if (m.Msg == WM_RBUTTONUP && ExitRequested != null)
                    BeginInvoke((MethodInvoker)delegate { if (!IsDisposed && ExitRequested != null) ExitRequested(); });
                return true;
            }

            protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
            {
                switch (keyData)
                {
                    case Keys.Escape:
                        if (ExitRequested != null) ExitRequested();
                        return true;
                    case Keys.Left:
                        if (MoveRequested != null) MoveRequested(-1);
                        return true;
                    case Keys.Right:
                        if (MoveRequested != null) MoveRequested(1);
                        return true;
                }
                return base.ProcessCmdKey(ref msg, keyData);
            }
        }

        // Screen last used for full screen this session (by device name), so the
        // next full-screen window opens where the user moved the previous one.
        private static string lastScreenName;

        private static Screen InitialScreen(Form owner)
        {
            if (!string.IsNullOrEmpty(lastScreenName))
                foreach (Screen sc in Screen.AllScreens)
                    if (sc.DeviceName == lastScreenName) return sc;
            return Screen.FromControl(owner);
        }

        // A borderless maximised window maximises on the monitor that holds its
        // normal bounds, so restore, move the bounds, then maximise again.
        private static void PlaceOnScreen(Form window, Screen screen)
        {
            window.WindowState = FormWindowState.Normal;
            window.Bounds = screen.Bounds;
            window.WindowState = FormWindowState.Maximized;
            lastScreenName = screen.DeviceName;
        }

        private static void MoveToAdjacentScreen(Form window, int direction)
        {
            Screen[] screens = Screen.AllScreens;
            if (screens.Length < 2) return;
            // Order left-to-right (then top-to-bottom) so arrows match the layout.
            Array.Sort(screens, (a, b) => a.Bounds.X != b.Bounds.X
                ? a.Bounds.X.CompareTo(b.Bounds.X) : a.Bounds.Y.CompareTo(b.Bounds.Y));
            Screen current = Screen.FromControl(window);
            int index = Array.FindIndex(screens, sc => sc.DeviceName == current.DeviceName);
            if (index < 0) index = 0;
            int next = (index + direction + screens.Length) % screens.Length;
            PlaceOnScreen(window, screens[next]);
        }

        public static void Attach(ModernConceptForm form)
        {
            if (form == null) return;

            HookButtons(form);
            form.Shown += delegate { HookButtons(form); };

            // Right-click on a receiver's video opens it in full screen. In full
            // screen, right-click is taken by FullscreenForm and closes it instead.
            MainForm backend = form.Backend;
            if (backend != null)
            {
                backend.BackendVideoRightClick += delegate(int tuner)
                {
                    if (form.IsDisposed) return;
                    form.BeginInvoke((MethodInvoker)delegate
                    {
                        Form existing;
                        if (activeWindows.TryGetValue(tuner, out existing) && existing != null && !existing.IsDisposed)
                            return;
                        if (quadWindow != null && !quadWindow.IsDisposed) return;
                        ToggleFullscreen(form, tuner);
                    });
                };
            }
        }

        private static void HookButtons(ModernConceptForm form)
        {
            try
            {
                Panel[] hosts = form.VideoHosts;
                if (hosts == null) return;

                for (int tuner = 0; tuner < hosts.Length; tuner++)
                {
                    Panel host = hosts[tuner];
                    if (host == null || host.Parent == null) continue;

                    Button button = FindButton(host.Parent, "⛶");
                    if (button == null) continue;
                    if (button.Tag != null && button.Tag.ToString() == "modern-fullscreen-hooked") continue;

                    int capturedTuner = tuner;
                    button.Tag = "modern-fullscreen-hooked";
                    button.Click += delegate { ToggleFullscreen(form, capturedTuner); };
                }
            }
            catch
            {
            }
        }

        private static Button FindButton(Control root, string text)
        {
            foreach (Control control in root.Controls)
            {
                Button button = control as Button;
                if (button != null && button.Text == text)
                    return button;

                Button nested = FindButton(control, text);
                if (nested != null)
                    return nested;
            }
            return null;
        }

        private static Form quadWindow;

        /// <summary>
        /// FULL SCREEN in the toolbar: every receiver's video in one full-screen window
        /// (1, 2 or a 2 x 2 quad). ESC or right-click goes back; ← → moves it to another screen.
        /// </summary>
        public static void ToggleQuad(ModernConceptForm form)
        {
            if (form == null) return;
            if (quadWindow != null && !quadWindow.IsDisposed) { quadWindow.Close(); return; }
            Panel[] hosts = form.VideoHosts;
            if (hosts == null) return;
            // Single-window full screen first, so each video host is in its own place.
            foreach (var w in new List<Form>(activeWindows.Values)) if (w != null && !w.IsDisposed) w.Close();

            int count = Math.Max(1, Math.Min(4, Math.Min(hosts.Length, form.ModernReceiverCount)));
            var moved = new List<Tuple<Panel, Control, int, DockStyle, AnchorStyles, Rectangle>>();

            FullscreenForm fullscreen = new FullscreenForm
            {
                Text = "OpenTuner - Full Screen",
                BackColor = Color.Black,
                FormBorderStyle = FormBorderStyle.None,
                WindowState = FormWindowState.Maximized,
                StartPosition = FormStartPosition.Manual,
                KeyPreview = true,
                ShowInTaskbar = true
            };
            int cols = count == 1 ? 1 : 2;
            int rows = count <= 2 ? 1 : 2;
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Color.Black, ColumnCount = cols, RowCount = rows, Margin = Padding.Empty, Padding = Padding.Empty };
            for (int c = 0; c < cols; c++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / cols));
            for (int r = 0; r < rows; r++) grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / rows));

            Label hint = new Label
            {
                Text = Screen.AllScreens.Length > 1
                    ? "ESC or right-click to exit full screen  •  ← → move to another screen"
                    : "ESC or right-click to exit full screen",
                AutoSize = true,
                BackColor = Color.FromArgb(20, 20, 20),
                ForeColor = Color.White,
                Padding = new Padding(8, 5, 8, 5)
            };
            fullscreen.Controls.Add(hint);
            fullscreen.Controls.Add(grid);
            fullscreen.Resize += delegate
            {
                hint.Location = new Point(Math.Max(8, fullscreen.ClientSize.Width - hint.Width - 12), 12);
                hint.BringToFront();
            };
            // The hint goes after a few seconds so it does not cover the video.
            var hintTimer = new Timer { Interval = 4000 };
            hintTimer.Tick += delegate { hintTimer.Stop(); if (!hint.IsDisposed) hint.Visible = false; };

            for (int i = 0; i < count; i++)
            {
                Panel host = hosts[i];
                if (host == null || host.Parent == null) continue;
                Control parent = host.Parent;
                moved.Add(Tuple.Create(host, parent, parent.Controls.GetChildIndex(host), host.Dock, host.Anchor, host.Bounds));
                parent.Controls.Remove(host);
                host.Dock = DockStyle.Fill;
                host.Margin = new Padding(1);
                grid.Controls.Add(host, i % cols, i / cols);
            }

            fullscreen.ExitRequested += delegate { fullscreen.Close(); };
            fullscreen.MoveRequested += delegate(int direction) { MoveToAdjacentScreen(fullscreen, direction); };
            fullscreen.FormClosed += delegate
            {
                hintTimer.Dispose();
                foreach (var m in moved)
                {
                    try
                    {
                        grid.Controls.Remove(m.Item1);
                        m.Item2.Controls.Add(m.Item1);
                        m.Item2.Controls.SetChildIndex(m.Item1, Math.Min(m.Item3, m.Item2.Controls.Count - 1));
                        m.Item1.Dock = m.Item4;
                        m.Item1.Anchor = m.Item5;
                        m.Item1.Bounds = m.Item6;
                        m.Item1.BringToFront();
                    }
                    catch { }
                }
                quadWindow = null;
            };

            quadWindow = fullscreen;
            Screen target = InitialScreen(form);
            fullscreen.Bounds = target.Bounds;
            lastScreenName = target.DeviceName;
            fullscreen.Show(form);
            fullscreen.Activate();
            hint.BringToFront();
            hintTimer.Start();
        }

        private static void ToggleFullscreen(ModernConceptForm form, int tuner)
        {
            Form existing;
            if (activeWindows.TryGetValue(tuner, out existing) && existing != null && !existing.IsDisposed)
            {
                existing.Close();
                return;
            }

            Panel[] hosts = form.VideoHosts;
            if (hosts == null || tuner < 0 || tuner >= hosts.Length) return;

            Panel host = hosts[tuner];
            if (host == null || host.Parent == null) return;

            Control originalParent = host.Parent;
            int originalIndex = originalParent.Controls.GetChildIndex(host);
            DockStyle originalDock = host.Dock;
            AnchorStyles originalAnchor = host.Anchor;
            Rectangle originalBounds = host.Bounds;

            FullscreenForm fullscreen = new FullscreenForm
            {
                Text = "OpenTuner - Tuner " + (tuner + 1) + " Full Screen",
                BackColor = Color.Black,
                ForeColor = Color.White,
                FormBorderStyle = FormBorderStyle.None,
                WindowState = FormWindowState.Maximized,
                StartPosition = FormStartPosition.Manual,
                KeyPreview = true,
                ShowInTaskbar = true
            };

            Label hint = new Label
            {
                Text = Screen.AllScreens.Length > 1
                    ? "ESC or right-click to exit full screen  •  ← → move to another screen"
                    : "ESC or right-click to exit full screen",
                AutoSize = true,
                BackColor = Color.FromArgb(150, 0, 0, 0),
                ForeColor = Color.White,
                Padding = new Padding(8, 5, 8, 5),
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };

            fullscreen.Controls.Add(hint);
            fullscreen.Resize += delegate
            {
                hint.Location = new Point(
                    Math.Max(8, fullscreen.ClientSize.Width - hint.Width - 12), 12);
                hint.BringToFront();
            };

            // Keys are caught in ProcessCmdKey (see FullscreenForm): arrow keys never
            // reach KeyDown because WinForms uses them for control navigation first.
            fullscreen.ExitRequested += delegate { fullscreen.Close(); };
            fullscreen.MoveRequested += delegate(int direction) { MoveToAdjacentScreen(fullscreen, direction); };
            // ESC only: double-click is used by the player to toggle its info bar.
            // (The host handler was also added again on every open and never removed.)

            // The hint goes after a few seconds so it does not cover the video.
            var singleHintTimer = new Timer { Interval = 4000 };
            singleHintTimer.Tick += delegate { singleHintTimer.Stop(); if (!hint.IsDisposed) hint.Visible = false; };
            fullscreen.Shown += delegate { singleHintTimer.Start(); };

            fullscreen.FormClosed += delegate
            {
                singleHintTimer.Dispose();
                try
                {
                    fullscreen.Controls.Remove(host);
                    originalParent.Controls.Add(host);
                    originalParent.Controls.SetChildIndex(host, Math.Min(originalIndex, originalParent.Controls.Count - 1));
                    host.Dock = originalDock;
                    host.Anchor = originalAnchor;
                    host.Bounds = originalBounds;
                    host.BringToFront();
                }
                catch
                {
                }

                activeWindows.Remove(tuner);
            };

            originalParent.Controls.Remove(host);
            fullscreen.Controls.Add(host);
            host.Dock = DockStyle.Fill;
            host.BringToFront();
            hint.BringToFront();

            activeWindows[tuner] = fullscreen;
            // Open on the main window's screen, or the screen last used for full screen.
            Screen target = InitialScreen(form);
            fullscreen.Bounds = target.Bounds;
            lastScreenName = target.DeviceName;
            fullscreen.Show(form);
            fullscreen.Activate();
        }
    }
}
