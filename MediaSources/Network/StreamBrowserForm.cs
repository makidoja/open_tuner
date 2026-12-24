using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace opentuner.MediaSources.Network
{
    /// <summary>
    /// BATC stream browser (v1.8.0): the live BATC stream list with search, live / group filters,
    /// favourites and recently played, plus any URL typed in. Plays into a receiver window of
    /// the Network streams source.
    /// </summary>
    public class StreamBrowserForm : Form
    {
        private readonly NetworkStreamSource _source;
        private readonly TextBox _search = new TextBox();
        private readonly ComboBox _group = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly CheckBox _liveOnly = new CheckBox { Text = "Live now only", AutoSize = true };
        private readonly Button _refresh = new Button { Text = "REFRESH" };
        private readonly Label _status = new Label { AutoSize = false };
        private readonly ListView _list = new ListView { View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false };
        private readonly ComboBox _window = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };

        // ---- dark list: header, selected row and scroll bars as the rest of the theme
        private static readonly Color ListBack = Color.FromArgb(13, 28, 45), HeaderBack = Color.FromArgb(18, 38, 60),
            SelectBack = Color.FromArgb(28, 70, 120), GridLine = Color.FromArgb(37, 67, 94), ListText = Color.FromArgb(242, 247, 252),
            LiveText = Color.FromArgb(70, 200, 110);

        [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);

        private void DarkList()
        {
            _list.OwnerDraw = true;
            _list.BackColor = ListBack;
            _list.ForeColor = ListText;
            _list.DrawColumnHeader += (o, e) =>
            {
                using (var b = new SolidBrush(HeaderBack)) e.Graphics.FillRectangle(b, e.Bounds);
                using (var p = new Pen(GridLine)) { e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1); e.Graphics.DrawLine(p, e.Bounds.Right - 1, e.Bounds.Top + 4, e.Bounds.Right - 1, e.Bounds.Bottom - 5); }
                var r = new Rectangle(e.Bounds.X + 6, e.Bounds.Y, e.Bounds.Width - 8, e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, e.Header.Text, _list.Font, r, ListText, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            };
            _list.DrawItem += (o, e) => { e.DrawDefault = false; };
            _list.DrawSubItem += (o, e) =>
            {
                bool selected = e.Item.Selected;
                using (var b = new SolidBrush(selected ? SelectBack : ListBack)) e.Graphics.FillRectangle(b, e.Bounds);
                Color fore = e.Item.ForeColor == Color.ForestGreen ? LiveText : ListText;
                var r = new Rectangle(e.Bounds.X + 6, e.Bounds.Y, Math.Max(0, e.Bounds.Width - 8), e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, e.SubItem.Text, _list.Font, r, fore, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            };
            // The whole row again when the selection moves (owner draw only repaints what changed).
            _list.ItemSelectionChanged += (o, e) => { try { _list.Invalidate(e.Item.Bounds); } catch { } };
            // Dark scroll bars (Windows 10 / 11).
            _list.HandleCreated += (o, e) => { try { SetWindowTheme(_list.Handle, "DarkMode_Explorer", null); } catch { } };
            _buffer.HandleCreated += (o, e) => { try { foreach (Control c in _buffer.Controls) SetWindowTheme(c.Handle, "DarkMode_Explorer", null); } catch { } };
            _buffer.BackColor = HeaderBack; _buffer.ForeColor = ListText;
        }

        /// <summary>Opened from a window (its letter, its stream name, or the selected tile): play in that window.</summary>
        public void SelectWindow(int rx)
        {
            if (rx >= 0 && rx < _window.Items.Count) _window.SelectedIndex = rx;
        }
        private readonly Button _play = new Button { Text = "PLAY" };
        private readonly Button _stop = new Button { Text = "STOP" };
        private readonly Button _fav = new Button { Text = "★ FAVOURITE" };
        private readonly TextBox _url = new TextBox();
        private readonly ComboBox _extra = new ComboBox();
        private readonly TextBox _urlName = new TextBox();
        private readonly Button _playUrl = new Button { Text = "PLAY URL" };
        private readonly Label _windows = new Label { AutoSize = false };
        private readonly NumericUpDown _buffer = new NumericUpDown { Minimum = 200, Maximum = 20000, Increment = 100 };
        private readonly Timer _timer = new Timer { Interval = 60000 };
        private List<BatcStream> _shown = new List<BatcStream>();
        private Panel _bottom;

        /// <summary>Set by the main window: with nothing connected, PLAY switches to Network streams and
        /// connects it (returns null), so a stream plays in one step. Otherwise the reason it can't.</summary>
        public Func<string> ConnectStreams;

        public StreamBrowserForm(NetworkStreamSource source)
        {
            _source = source;
            Text = "BATC streams and network streams";
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            ClientSize = new Size(940, 600);
            MinimumSize = new Size(760, 480);
            Font = new Font("Segoe UI", 9.5f);

            // ---- filters
            var searchLabel = new Label { Text = "Search:", AutoSize = true, Location = new Point(14, 18) };
            _search.SetBounds(74, 14, 220, 26);
            _group.Items.AddRange(new object[] { "All", "Repeaters", "Members", "Events", "Favourites", "Recent" });
            _group.SetBounds(306, 14, 130, 26);
            _liveOnly.Location = new Point(450, 16);
            _refresh.SetBounds(574, 12, 96, 30);
            _status.SetBounds(682, 18, 246, 22);
            _status.ForeColor = Color.Gray;
            _status.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

            // ---- list
            _list.SetBounds(14, 52, 912, 330);
            _list.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            _list.Columns.Add("★", 30);
            _list.Columns.Add("Stream", 140);
            _list.Columns.Add("Group", 86);
            _list.Columns.Add("Live", 56);
            _list.Columns.Add("Description", 580);

            // ---- play controls
            var bottom = _bottom = new Panel { Dock = DockStyle.Bottom, Height = 204 };
            var playIn = new Label { Text = "Play in:", AutoSize = true, Location = new Point(14, 14) };
            _window.SetBounds(74, 10, 110, 26);
            for (int i = 0; i < GlobalDefines.MaxReceivers; i++) _window.Items.Add("RX " + (char)('A' + i));
            _window.SelectedIndex = 0;
            _play.SetBounds(196, 8, 90, 30);
            _stop.SetBounds(294, 8, 90, 30);
            _fav.SetBounds(392, 8, 130, 30);
            var bufferLabel = new Label { Text = "Buffer (ms):", AutoSize = true, Location = new Point(560, 14) };
            _buffer.SetBounds(648, 10, 90, 26);
            _buffer.Value = Math.Max(200, Math.Min(20000, _source.Settings.CachingMs));

            var urlLabel = new Label { Text = "URL:", AutoSize = true, Location = new Point(14, 56) };
            _url.SetBounds(74, 52, 470, 26);
            var nameLabel = new Label { Text = "Name:", AutoSize = true, Location = new Point(556, 56) };
            _urlName.SetBounds(604, 52, 180, 26);
            _playUrl.SetBounds(794, 50, 120, 30);
            var urlHint = new Label
            {
                Text = "Any stream the player opens: rtmp://, srt://, rtsp://, http(s):// (HLS .m3u8), udp://@:port, or a file path.",
                AutoSize = true, Location = new Point(74, 82), ForeColor = Color.Gray
            };
            var extraLabel = new Label { Text = "Stream windows beside the receivers:", AutoSize = true, Location = new Point(14, 112) };
            _extra.DropDownStyle = ComboBoxStyle.DropDownList;
            _extra.Items.AddRange(new object[] { "None", "1", "2" });
            _extra.SetBounds(256, 108, 80, 26);
            _extra.SelectedIndex = Math.Max(0, Math.Min(2, _source.Settings.ExtraWindows));
            var extraHint = new Label
            {
                Text = "With a tuner connected: e.g. 2 receivers + 2 = RX A/B live, RX C/D streams (from the next CONNECT).",
                AutoSize = true, Location = new Point(346, 112), ForeColor = Color.Gray
            };
            _windows.SetBounds(14, 140, 900, 60);
            bottom.Controls.AddRange(new Control[] { playIn, _window, _play, _stop, _fav, bufferLabel, _buffer, urlLabel, _url, nameLabel, _urlName, _playUrl, urlHint, extraLabel, _extra, extraHint, _windows });

            Controls.AddRange(new Control[] { searchLabel, _search, _group, _liveOnly, _refresh, _status, _list, bottom });
            DarkList();

            // ---- state
            var s = _source.Settings;
            _liveOnly.Checked = s.LiveOnly;
            int g = _group.Items.IndexOf(s.GroupFilter == "All" ? "All" : s.GroupFilter);
            _group.SelectedIndex = g >= 0 ? g : 0;

            _search.TextChanged += (o, e) => Fill();
            _group.SelectedIndexChanged += (o, e) => { s.GroupFilter = (string)_group.SelectedItem; Fill(); };
            _liveOnly.CheckedChanged += (o, e) => { s.LiveOnly = _liveOnly.Checked; Fill(); };
            _refresh.Click += async (o, e) => await RefreshList(true);
            _list.DoubleClick += (o, e) => PlaySelected();
            // Recent: remove entries by hand (right-click, or the Delete key).
            var recentMenu = new ContextMenuStrip();
            var miRemove = new ToolStripMenuItem("Remove from Recent", null, (o, e) => RemoveSelectedRecent());
            var miClear = new ToolStripMenuItem("Clear all of Recent", null, (o, e) =>
            {
                if (MessageBox.Show(this, "Remove every stream from Recent?", "Streams", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                { _source.RemoveRecent(null); Fill(); }
            });
            recentMenu.Items.AddRange(new ToolStripItem[] { miRemove, miClear });
            recentMenu.Opening += (o, e) =>
            {
                bool recent = (string)_group.SelectedItem == "Recent";
                if (!recent) { e.Cancel = true; return; }
                miRemove.Enabled = Selected() != null;
                miClear.Enabled = s.Recent.Count > 0;
            };
            _list.ContextMenuStrip = recentMenu;
            _list.MouseDown += (o, e) =>
            {
                // Right-click selects the row under the pointer first.
                if (e.Button != MouseButtons.Right) return;
                var hit = _list.HitTest(e.Location);
                if (hit.Item != null) hit.Item.Selected = true;
            };
            _list.KeyDown += (o, e) => { if (e.KeyCode == Keys.Delete) { RemoveSelectedRecent(); e.Handled = true; } };
            _list.SelectedIndexChanged += (o, e) =>
            {
                // The chosen stream's address goes into the URL box, ready to play or edit.
                var picked = Selected();
                if (picked != null) { _url.Text = StreamUrl(picked); _urlName.Text = picked.Title; }
                UpdateButtons();
            };
            _play.Click += (o, e) => PlaySelected();
            _stop.Click += (o, e) =>
            {
                int rx = Math.Max(0, _window.SelectedIndex);
                if (StreamMix.Active) StreamMix.StopIn(rx); else _source.StopWindow(rx);
                ShowWindows();
            };
            _fav.Click += (o, e) => { var st = Selected(); if (st != null) { _source.ToggleFavourite(StreamUrl(st)); Fill(); } };
            _playUrl.Click += (o, e) => PlayTypedUrl();
            _url.TextChanged += (o, e) => UpdateButtons();
            _buffer.ValueChanged += (o, e) => { s.CachingMs = (int)_buffer.Value; };
            _extra.SelectedIndexChanged += (o, e) => { s.ExtraWindows = Math.Max(0, _extra.SelectedIndex); _source.SaveSettings(); };
            _timer.Tick += async (o, e) => await RefreshList(false);
            _source.AssignmentsChanged += OnAssignmentsChanged;

            opentuner.ModernBranding.UseAppIcon(this);
            // The selectors in the lower panel as the rest of the scheme (rounded, dark), also once shown.
            Shown += (o, e) => { try { opentuner.ModernSelectorFixPass.StyleDialogListSelectors(_bottom); } catch { } };

            Load += async (o, e) =>
            {
                Fill();                 // cached list at once
                ShowWindows();
                await RefreshList(false);
                _timer.Start();
            };
            FormClosed += (o, e) =>
            {
                _timer.Stop();
                _source.AssignmentsChanged -= OnAssignmentsChanged;
                _source.SaveSettings();
            };
        }

        private void OnAssignmentsChanged()
        {
            if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)ShowWindows);
        }

        private bool CanPlay => _source.DeviceConnected;
        /// <summary>Windows on screen: with a tuner, its receivers plus the stream windows.</summary>
        private int WindowCount => StreamMix.Active ? StreamMix.ScreenWindows : Math.Max(1, _source.GetVideoSourceCount());

        private async System.Threading.Tasks.Task RefreshList(bool force)
        {
            _refresh.Enabled = false;
            _status.Text = "Updating...";
            bool ok = await BatcDirectory.RefreshAsync(force);
            if (IsDisposed) return;
            _refresh.Enabled = true;
            Fill();
            if (!ok) _status.Text = "BATC list not reached: " + BatcDirectory.LastError;
        }

        private void Fill()
        {
            var s = _source.Settings;
            string q = _search.Text.Trim();
            string group = (string)_group.SelectedItem ?? "All";
            List<BatcStream> all = BatcDirectory.Streams;

            IEnumerable<BatcStream> items;
            if (group == "Recent")
                items = s.Recent.Select(r => all.FirstOrDefault(a => string.Equals(a.Url, r.Url, StringComparison.OrdinalIgnoreCase))
                                            ?? new BatcStream { Title = r.Title, Name = "", Description = r.Url, Group = "URL" });
            else
            {
                items = all;
                if (group == "Favourites")
                {
                    var favs = s.Favourites.Select(u => all.FirstOrDefault(a => string.Equals(a.Url, u, StringComparison.OrdinalIgnoreCase))
                                                        ?? new BatcStream { Title = RecentTitle(s, u) ?? UrlTitle(u), Name = "", Description = u, Group = "URL" });
                    items = favs;
                }
                else if (group != "All")
                {
                    string want = group.TrimEnd('s');
                    items = items.Where(a => a.Group == want);
                }
                if (_liveOnly.Checked && group != "Favourites") items = items.Where(a => a.Live);
            }
            if (q.Length > 0)
                items = items.Where(a => a.Title.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                         a.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                         (a.Description ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);

            _shown = items.ToList();
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (var st in _shown)
            {
                string url = StreamUrl(st);
                var item = new ListViewItem(new[]
                {
                    _source.IsFavourite(url) ? "★" : "",
                    st.Title,
                    st.Group,
                    st.Group == "URL" ? "" : st.Live ? "LIVE" : "",
                    st.Group == "URL" ? st.Description : st.ShortDescription
                });
                if (st.Live) item.ForeColor = Color.ForestGreen;
                _list.Items.Add(item);
            }
            _list.EndUpdate();

            int total = all.Count, live = all.Count(a => a.Live);
            DateTime when = BatcDirectory.FetchedUtc;
            if (group == "Recent")
            {
                _status.Text = s.Recent.Count == 0 ? "Nothing played yet" : "Right-click (or Delete) removes a stream from Recent";
                UpdateButtons();
                return;
            }
            _status.Text = total == 0 ? "No list yet" :
                total + " streams, " + live + " live" + (when > DateTime.MinValue ? " · " + when.ToLocalTime().ToString("HH:mm") : " (cached)");
            UpdateButtons();
        }

        private static string StreamUrl(BatcStream st) { return st.Group == "URL" ? st.Description : st.Url; }
        /// <summary>The name a typed URL was played under (Recent), for its favourite.</summary>
        private static string RecentTitle(NetworkStreamSettings s, string url)
        {
            var r = s.Recent == null ? null : s.Recent.FirstOrDefault(e => string.Equals(e.Url, url, StringComparison.OrdinalIgnoreCase));
            return r != null && !string.IsNullOrWhiteSpace(r.Title) ? r.Title : null;
        }

        private static string UrlTitle(string url)
        {
            string u = (url ?? "").TrimEnd('/');
            int slash = u.LastIndexOf('/');
            return slash >= 0 && slash < u.Length - 1 ? u.Substring(slash + 1) : u;
        }

        private BatcStream Selected()
        {
            if (_list.SelectedIndices.Count == 0) return null;
            int i = _list.SelectedIndices[0];
            return i >= 0 && i < _shown.Count ? _shown[i] : null;
        }

        private void UpdateButtons()
        {
            bool sel = Selected() != null;
            // Not connected: PLAY connects the stream player (Network streams) and plays.
            _play.Enabled = sel;
            _play.Text = "PLAY";
            _playUrl.Enabled = _url.Text.Trim().Length > 0;
            _playUrl.Text = "PLAY URL";
            _stop.Enabled = true;
            _window.Enabled = true;
            _fav.Enabled = sel;
            var st = Selected();
            _fav.Text = st != null && _source.IsFavourite(StreamUrl(st)) ? "☆ UNFAVOURITE" : "★ FAVOURITE";
        }

        private void RemoveSelectedRecent()
        {
            if ((string)_group.SelectedItem != "Recent") return;
            var st = Selected();
            if (st == null) return;
            _source.RemoveRecent(StreamUrl(st));
            Fill();
        }

        private void PlaySelected()
        {
            var st = Selected();
            if (st == null) return;
            Start(new StreamEntry(st.Title, StreamUrl(st)));
        }

        private void PlayTypedUrl()
        {
            string url = _url.Text.Trim();
            if (url.Length == 0) return;
            string name = _urlName.Text.Trim();
            Start(new StreamEntry(name.Length > 0 ? name : UrlTitle(url), url));
        }

        private async void Start(StreamEntry entry)
        {
            // YouTube / Twitch pages need yt-dlp to find the stream: offer to fetch it once.
            if (WebStream.IsWebPage(entry.Url) && !WebStream.Available)
            {
                var answer = MessageBox.Show(this,
                    "This is a web page (YouTube, Twitch …). DATV-OT needs the free tool yt-dlp to find its stream.\n\n" +
                    "Download yt-dlp now (about 18 MB, from github.com/yt-dlp)?",
                    "Web page stream", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer != DialogResult.Yes) return;
                Cursor = Cursors.WaitCursor;
                string err = await WebStream.DownloadAsync();
                Cursor = Cursors.Default;
                if (err != null)
                {
                    MessageBox.Show(this, "yt-dlp could not be downloaded: " + err, "Web page stream", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }
            int rx = Math.Max(0, _window.SelectedIndex);
            if (rx >= WindowCount && (CanPlay || StreamMix.Active)) { Report("RX " + (char)('A' + rx) + " is not on screen. Choose a window up to RX " + (char)('A' + WindowCount - 1) + "."); return; }
            if (StreamMix.Active) Report(StreamMix.PlayIn(rx, entry));
            else if (CanPlay) Report(_source.Play(rx, entry));
            else
            {
                // Nothing playing streams yet: choose it for the window, then connect the stream player
                // here (it plays what each window is given as it connects). No closing, no CONNECT.
                _source.Assign(rx, entry);
                if (rx >= _source.Settings.Windows) { _source.Settings.Windows = rx < 2 ? 2 : rx < 4 ? 4 : 8; _source.SaveSettings(); }
                string err = ConnectStreams != null ? ConnectStreams() : null;
                if (err == null && ConnectStreams != null && _source.DeviceConnected)
                {
                    // Connected: play the chosen stream (connecting only restored it after a delay,
                    // which was missed: the window stayed Idle), and the browser is done.
                    int playRx = rx;
                    StreamEntry playEntry = entry;
                    NetworkStreamSource src = _source;
                    var once = new Timer { Interval = 1800 };
                    once.Tick += delegate
                    {
                        once.Stop(); once.Dispose();
                        if (!src.DeviceConnected || src.State(playRx) == "Playing" || src.State(playRx) == "Connecting") return;
                        Serilog.Log.Information("Streams: playing {Title} in RX {Rx} after connecting", playEntry.Title, (char)('A' + playRx));
                        string playErr = src.Play(playRx, playEntry);
                        if (playErr != null) MessageBox.Show(playErr, "Network streams", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    };
                    once.Start();
                    Close();
                    return;
                }
                Report(err);
            }
        }

        private void Report(string error)
        {
            if (error != null) MessageBox.Show(this, error, "Network streams", MessageBoxButtons.OK, MessageBoxIcon.Information);
            ShowWindows();
        }

        private void ShowWindows()
        {
            var lines = new List<string>();
            for (int i = 0; i < WindowCount; i++)
            {
                if (StreamMix.Active && !StreamMix.IsStreamWindow(i)) { lines.Add("RX " + (char)('A' + i) + ":  receiver (live off air)"); continue; }
                var a = _source.Assigned(i);
                lines.Add("RX " + (char)('A' + i) + ":  " + (a == null ? "—" : a.Title + "   (" + (CanPlay ? _source.State(i) : "chosen") + ")"));
            }
            if (!CanPlay)
                lines.Add(StreamMix.Active ? "" : "PLAY starts the stream player and plays the stream in the chosen window.");
            // Two windows per line (RX A / B, then RX C / D), then the hint.
            int shown = CanPlay ? lines.Count : lines.Count - 1;
            var rows = new List<string>();
            for (int i = 0; i < shown; i += 2) rows.Add(string.Join("        ", lines.Skip(i).Take(Math.Min(2, shown - i))));
            if (!CanPlay) rows.Add(lines[lines.Count - 1]);
            _windows.Text = string.Join(Environment.NewLine, rows);
            UpdateButtons();
        }
    }
}
