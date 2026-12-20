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
            /// <summary>F11 or W: switch between full screen and a resizable window.</summary>
            public event Action ModeToggleRequested;
            /// <summary>True while shown as a normal resizable window (pop-out).</summary>
            public bool Windowed;
            /// <summary>Per-receiver key for the saved window position ("rx0".."rx3", "quad").</summary>
            public string PlaceKey;
            /// <summary>Media-player keys (M, F, Up, Down): handled by the main window's rules.</summary>
            public Func<Keys, bool> Shortcut;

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
                    case Keys.F11:
                    case Keys.W:
                        if (ModeToggleRequested != null) ModeToggleRequested();
                        return true;
                    case Keys.M:
                    case Keys.F:
                    case Keys.C:
                    case Keys.Q:
                    case Keys.Up:
                    case Keys.Down:
                    case Keys.R:
                    case Keys.U:
                    case Keys.S:
                    case Keys.Shift | Keys.R:
                        if (Shortcut != null && Shortcut(keyData)) return true;
                        break;
                    case Keys.B:
                        if (ExitRequested != null) ExitRequested();   // B again: back from the big picture
                        return true;
                    case Keys.Left:
                        if (Windowed) break;
                        if (MoveRequested != null) MoveRequested(-1);
                        return true;
                    case Keys.Right:
                        if (Windowed) break;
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

        // ---- pop-out windows: a normal, resizable window instead of full screen.
        // Size and position are kept per receiver (and for the quad view) across sessions.
        private static readonly string PlacesFile = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenTuner-M0CKE", "popout-windows.txt");
        private static Dictionary<string, Rectangle> places;

        private static Dictionary<string, Rectangle> Places()
        {
            if (places != null) return places;
            places = new Dictionary<string, Rectangle>();
            try
            {
                if (System.IO.File.Exists(PlacesFile))
                    foreach (string line in System.IO.File.ReadAllLines(PlacesFile))
                    {
                        string[] f = line.Split(' ');
                        int x, y, w, h;
                        if (f.Length == 5 && int.TryParse(f[1], out x) && int.TryParse(f[2], out y) &&
                            int.TryParse(f[3], out w) && int.TryParse(f[4], out h) && w >= 160 && h >= 90)
                            places[f[0]] = new Rectangle(x, y, w, h);
                    }
            }
            catch { }
            return places;
        }

        private static void SavePlace(string key, Rectangle r)
        {
            if (string.IsNullOrEmpty(key) || r.Width < 160 || r.Height < 90) return;
            Places()[key] = r;
            try
            {
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PlacesFile));
                var lines = new List<string>();
                foreach (var kv in places)
                    lines.Add(kv.Key + " " + kv.Value.X + " " + kv.Value.Y + " " + kv.Value.Width + " " + kv.Value.Height);
                System.IO.File.WriteAllLines(PlacesFile, lines);
            }
            catch { }
        }

        /// <summary>Saved bounds if they are still on a screen, else 16:9 at half the screen width, centred.</summary>
        private static Rectangle WindowBounds(string key, Screen screen)
        {
            Rectangle r;
            if (Places().TryGetValue(key, out r))
                foreach (Screen sc in Screen.AllScreens)
                    if (sc.WorkingArea.IntersectsWith(new Rectangle(r.X + 40, r.Y + 10, Math.Max(1, r.Width - 80), 30)))
                        return r;
            Rectangle wa = screen.WorkingArea;
            int w = Math.Max(480, wa.Width / 2);
            int h = w * 9 / 16 + 39;
            return new Rectangle(wa.X + (wa.Width - w) / 2, wa.Y + (wa.Height - h) / 2, w, h);
        }

        private static void SetWindowed(FullscreenForm window, bool windowed, string title)
        {
            if (windowed)
            {
                Screen screen = Screen.FromControl(window);
                window.Windowed = true;
                window.WindowState = FormWindowState.Normal;
                window.FormBorderStyle = FormBorderStyle.Sizable;
                window.MinimumSize = new Size(320, 200);
                window.Bounds = WindowBounds(window.PlaceKey, screen);
                window.Text = title + "  (F11 full screen, ESC or right-click puts it back)";
            }
            else
            {
                if (window.Windowed && window.WindowState == FormWindowState.Normal) SavePlace(window.PlaceKey, window.Bounds);
                window.Windowed = false;
                Screen screen = Screen.FromControl(window);
                window.FormBorderStyle = FormBorderStyle.None;
                window.MinimumSize = Size.Empty;
                PlaceOnScreen(window, screen);
                window.Text = title + " Full Screen";
            }
        }

        private static void HookWindowPlace(FullscreenForm window)
        {
            EventHandler keep = delegate
            {
                if (window.Windowed && window.WindowState == FormWindowState.Normal && window.Visible)
                    SavePlace(window.PlaceKey, window.Bounds);
            };
            window.ResizeEnd += keep;
            window.FormClosing += delegate { keep(window, EventArgs.Empty); };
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
                    button.Click += delegate { ToggleFullscreen(form, capturedTuner, (Control.ModifierKeys & Keys.Shift) != 0); };
                    var menu = new ContextMenuStrip();
                    menu.Items.Add("Full screen", null, delegate { OpenOrSwitch(form, capturedTuner, false); });
                    menu.Items.Add("Pop-out window (resizable)", null, delegate { OpenOrSwitch(form, capturedTuner, true); });
                    button.ContextMenuStrip = menu;
                    new ToolTip().SetToolTip(button, "Full screen.  Shift+click or right-click: pop-out window you can resize.  F11 switches between them.");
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
        // ---- media-player shortcuts (M mute, F all receivers full screen, Up/Down volume,
        // double-click on a video: full window and back). They act on the receiver in its own
        // window, else the one under the mouse, else the one last used.

        /// <summary>The receiver whose video is under the mouse pointer, or -1.</summary>
        internal static int TunerUnderMouse(ModernConceptForm form)
        {
            Panel[] hosts = form == null ? null : form.VideoHosts;
            if (hosts == null) return -1;
            Point p = Cursor.Position;
            for (int i = 0; i < hosts.Length; i++)
            {
                Panel h = hosts[i];
                if (h == null || h.IsDisposed || !h.Visible || !h.IsHandleCreated) continue;
                if (h.RectangleToScreen(h.ClientRectangle).Contains(p)) return i;
            }
            return -1;
        }

        /// <summary>Handle M / F / Up / Down; fixedTuner >= 0 for a single receiver's own window.</summary>
        internal static bool HandleShortcut(ModernConceptForm form, Keys key, int fixedTuner)
        {
            if (form == null || form.IsDisposed) return false;
            if (key == Keys.F) { ToggleQuad(form); return true; }
            if (key == Keys.C) { form.ShortcutToggleChat(); return true; }
            if (key == Keys.Q) { form.ShortcutToggleSpectrum(); return true; }
            int tuner = fixedTuner >= 0 ? fixedTuner : TunerUnderMouse(form);
            if (tuner < 0) tuner = form.LastShortcutTuner;
            if (tuner < 0 || tuner >= Math.Max(1, form.ModernReceiverCount)) tuner = 0;
            switch (key)
            {
                case Keys.M: form.ShortcutToggleMute(tuner); return true;
                case Keys.Up: form.ShortcutVolume(tuner, 10); return true;
                case Keys.Down: form.ShortcutVolume(tuner, -10); return true;
                // After DH1RK's OpenReceiver: B big picture, R retune, U UDP on/off, S snapshot.
                case Keys.B: form.LastShortcutTuner = tuner; VideoDoubleClick(form, tuner); return true;
                case Keys.R: form.ShortcutRetune(tuner); return true;
                case Keys.U: ClickButton(ModernReceiverUiPass.UdpButtons, tuner, form); return true;
                case Keys.S: ClickButton(ModernReceiverUiPass.SnapshotButtons, tuner, form); return true;
                case Keys.Shift | Keys.R: ClickButton(ModernReceiverUiPass.RecordButtons, tuner, form); return true;   // record on / off (DH1RK's key)
            }
            return false;
        }

        private static void ClickButton(Button[] buttons, int tuner, ModernConceptForm form)
        {
            form.LastShortcutTuner = tuner;
            if (tuner >= 0 && tuner < buttons.Length && buttons[tuner] != null && !buttons[tuner].IsDisposed && buttons[tuner].Enabled)
                buttons[tuner].PerformClick();
        }

        /// <summary>Double-click on a receiver's video: full window, or back to normal.</summary>
        internal static void VideoDoubleClick(ModernConceptForm form, int tuner)
        {
            if (form == null) return;
            if (quadWindow != null && !quadWindow.IsDisposed) { quadWindow.Close(); return; }
            ToggleFullscreen(form, tuner);
        }

        public static void ToggleQuad(ModernConceptForm form)
        {
            if (form == null) return;
            if (quadWindow != null && !quadWindow.IsDisposed) { quadWindow.Close(); return; }
            Panel[] hosts = form.VideoHosts;
            if (hosts == null) return;
            // Single-window full screen first, so each video host is in its own place.
            foreach (var w in new List<Form>(activeWindows.Values)) if (w != null && !w.IsDisposed) w.Close();

            int count = Math.Max(1, Math.Min(GlobalDefines.MaxReceivers, Math.Min(hosts.Length, form.ModernReceiverCount)));
            var moved = new List<Tuple<Panel, Control, int, DockStyle, AnchorStyles, Rectangle>>();

            FullscreenForm fullscreen = new FullscreenForm
            {
                Text = "DATV-OT - Full Screen",
                PlaceKey = "quad",
                Shortcut = k => HandleShortcut(form, k, -1),
                BackColor = Color.Black,
                FormBorderStyle = FormBorderStyle.None,
                WindowState = FormWindowState.Maximized,
                StartPosition = FormStartPosition.Manual,
                KeyPreview = true,
                ShowInTaskbar = true
            };
            int cols = count == 1 ? 1 : count > 4 ? 4 : 2;
            int rows = count <= 2 ? 1 : 2;
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Color.Black, ColumnCount = cols, RowCount = rows, Margin = Padding.Empty, Padding = Padding.Empty };
            for (int c = 0; c < cols; c++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / cols));
            for (int r = 0; r < rows; r++) grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / rows));

            Label hint = new Label
            {
                Text = Screen.AllScreens.Length > 1
                    ? "ESC or right-click to exit full screen  •  F11 resizable window  •  ← → move to another screen"
                    : "ESC or right-click to exit full screen  •  F11 resizable window",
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
            fullscreen.ModeToggleRequested += delegate
            {
                SetWindowed(fullscreen, !fullscreen.Windowed, "DATV-OT - All receivers");
                if (fullscreen.Windowed) hint.Visible = false;
            };
            HookWindowPlace(fullscreen);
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
                for (int i = 0; i < GlobalDefines.MaxReceivers; i++)
                    try { form.PositionReceiverVideo(i); } catch { }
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

        /// <summary>Open the receiver in full screen or a pop-out window, or switch an open one to that mode.</summary>
        private static void OpenOrSwitch(ModernConceptForm form, int tuner, bool windowed)
        {
            Form existing;
            if (activeWindows.TryGetValue(tuner, out existing) && existing != null && !existing.IsDisposed)
            {
                var fs = existing as FullscreenForm;
                if (fs != null && fs.Windowed != windowed)
                    SetWindowed(fs, windowed, "DATV-OT - RX " + (char)('A' + tuner));
                existing.Activate();
                return;
            }
            ToggleFullscreen(form, tuner, windowed);
        }

        private static void ToggleFullscreen(ModernConceptForm form, int tuner, bool windowed = false)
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
                Text = "DATV-OT - RX " + (char)('A' + tuner) + " Full Screen",
                PlaceKey = "rx" + tuner,
                Shortcut = k => HandleShortcut(form, k, tuner),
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
                    ? "ESC or right-click to exit full screen  •  F11 resizable window  •  ← → move to another screen"
                    : "ESC or right-click to exit full screen  •  F11 resizable window",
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
            string singleTitle = "DATV-OT - RX " + (char)('A' + tuner);
            fullscreen.ModeToggleRequested += delegate
            {
                SetWindowed(fullscreen, !fullscreen.Windowed, singleTitle);
                if (fullscreen.Windowed) hint.Visible = false;
            };
            HookWindowPlace(fullscreen);
            // ESC only: double-click is used by the player to toggle its info bar.
            // (The host handler was also added again on every open and never removed.)

            // The hint goes after a few seconds so it does not cover the video.
            var singleHintTimer = new Timer { Interval = 4000 };
            singleHintTimer.Tick += delegate { singleHintTimer.Stop(); if (!hint.IsDisposed) hint.Visible = false; };
            fullscreen.Shown += delegate { singleHintTimer.Start(); };

            // The receiver's place in the main window says where its video went.
            Label placeholder = new Label
            {
                Text = "RX " + (char)('A' + tuner) + " is in its own window\nclick here to bring it back",
                TextAlign = ContentAlignment.MiddleCenter,
                BackColor = Color.FromArgb(12, 16, 22),
                ForeColor = Color.FromArgb(150, 170, 190),
                Font = new Font("Segoe UI", 10f),
                Dock = originalDock,
                Anchor = originalAnchor,
                Bounds = originalBounds,
                Cursor = Cursors.Hand
            };
            placeholder.Click += delegate { if (!fullscreen.IsDisposed) fullscreen.Close(); };

            fullscreen.FormClosed += delegate
            {
                singleHintTimer.Dispose();
                try
                {
                    originalParent.Controls.Remove(placeholder);
                    placeholder.Dispose();
                }
                catch { }
                try
                {
                    fullscreen.Controls.Remove(host);
                    originalParent.Controls.Add(host);
                    originalParent.Controls.SetChildIndex(host, Math.Min(originalIndex, originalParent.Controls.Count - 1));
                    host.Dock = originalDock;
                    host.Anchor = originalAnchor;
                    host.Bounds = originalBounds;
                    host.BringToFront();
                    // The main window may have changed size meanwhile: lay it out for the card as it is now.
                    form.PositionReceiverVideo(tuner);
                }
                catch
                {
                }

                activeWindows.Remove(tuner);
            };

            originalParent.Controls.Remove(host);
            originalParent.Controls.Add(placeholder);
            originalParent.Controls.SetChildIndex(placeholder, Math.Min(originalIndex, originalParent.Controls.Count - 1));
            placeholder.BringToFront();
            fullscreen.Controls.Add(host);
            host.Dock = DockStyle.Fill;
            host.BringToFront();
            hint.BringToFront();

            activeWindows[tuner] = fullscreen;
            // Open on the main window's screen, or the screen last used for full screen.
            Screen target = InitialScreen(form);
            fullscreen.Bounds = target.Bounds;
            lastScreenName = target.DeviceName;
            if (windowed)
            {
                SetWindowed(fullscreen, true, singleTitle);
                hint.Visible = false;
            }
            fullscreen.Show(form);
            fullscreen.Activate();
        }
    }
}
