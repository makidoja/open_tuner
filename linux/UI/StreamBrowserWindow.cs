using System;
using System.Collections.Generic;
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
    /// BATC stream browser (v1.8.0): BATC's live stream list with search, live and group filters,
    /// favourites and recently played, plus any URL typed in; plays into a receiver window when
    /// the receiver type is Network streams.
    /// </summary>
    public sealed class StreamBrowserWindow : Window
    {
        private readonly LinuxSettings _s;
        private readonly NetworkStreamSource _net;
        private readonly Func<bool> _canPlay;
        private readonly Action<int, StreamEntry> _playIn;
        private readonly Action<int> _stopIn;
        private readonly Action _switchToTuner;
        private readonly Button _tuner = LTheme.Button("BACK TO TUNER");
        private readonly Button _ytdlp = LTheme.Button("GET YT-DLP");
        private readonly TextBox _search = LTheme.TextBox();
        private readonly ComboBox _group = LTheme.Combo();
        private readonly CheckBox _liveOnly = LTheme.Check("Live now only");
        private readonly Button _refresh = LTheme.Button("REFRESH");
        private readonly TextBlock _status = LTheme.Label("", 12, false, LTheme.Muted);
        private readonly ListBox _list = new ListBox();
        private readonly ComboBox _window = LTheme.Combo();
        private readonly Button _play = LTheme.Button("PLAY", true);
        private readonly Button _stop = LTheme.Button("STOP");
        private readonly Button _fav = LTheme.Button("★ FAVOURITE");
        private readonly TextBox _url = LTheme.TextBox();
        private readonly TextBox _urlName = LTheme.TextBox();
        private readonly Button _playUrl = LTheme.Button("PLAY URL");
        private readonly TextBlock _windows = LTheme.Label("", 12, false, LTheme.Text);
        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        private List<BatcStream> _shown = new List<BatcStream>();

        public StreamBrowserWindow(LinuxSettings settings, NetworkStreamSource net, Func<bool> canPlay, Action<int, StreamEntry> playIn = null, Action<int> stopIn = null, Action switchToTuner = null)
        {
            _s = settings; _net = net; _canPlay = canPlay; _switchToTuner = switchToTuner;
            _playIn = playIn ?? ((rx, e) => _net.Play(rx, e));
            _stopIn = stopIn ?? (rx => _net.StopWindow(rx));
            Title = "BATC streams and network streams";
            Icon = LTheme.AppIcon();
            Width = 980; Height = 640; MinWidth = 760; MinHeight = 460;
            Background = LTheme.B(LTheme.Bg);

            // ---- filters
            _search.Watermark = "Search callsign or description";
            _search.Width = 260;
            foreach (string g in new[] { "All", "Repeaters", "Members", "Events", "Favourites", "Recent" }) _group.Items.Add(g);
            _group.Width = 150;
            int gi = new[] { "All", "Repeaters", "Members", "Events", "Favourites", "Recent" }.ToList().IndexOf(_s.StreamGroup);
            _group.SelectedIndex = gi >= 0 ? gi : 0;
            _liveOnly.IsChecked = _s.StreamLiveOnly;
            _status.VerticalAlignment = VerticalAlignment.Center;
            var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(12, 12, 12, 8) };
            top.Children.Add(_search); top.Children.Add(_group); top.Children.Add(_liveOnly); top.Children.Add(_refresh); top.Children.Add(_status);

            // ---- controls
            for (int i = 0; i < LinuxSettings.MaxReceivers; i++) _window.Items.Add("RX " + (char)('A' + i));
            _window.SelectedIndex = 0;
            _window.Width = 110;
            var row1 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row1.Children.Add(LTheme.Label("Play in", 12, false, LTheme.Muted));
            row1.Children.Add(_window); row1.Children.Add(_play); row1.Children.Add(_stop); row1.Children.Add(_fav); row1.Children.Add(_tuner); row1.Children.Add(_ytdlp);
            foreach (var c in row1.Children) c.VerticalAlignment = VerticalAlignment.Center;
            _url.Watermark = "rtmp://, srt://, rtsp://, http(s):// (HLS), udp://@:port or a file";
            _url.Width = 470;
            _urlName.Watermark = "Name";
            _urlName.Width = 180;
            var row2 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row2.Children.Add(LTheme.Label("URL", 12, false, LTheme.Muted));
            row2.Children.Add(_url); row2.Children.Add(_urlName); row2.Children.Add(_playUrl);
            foreach (var c in row2.Children) c.VerticalAlignment = VerticalAlignment.Center;
            var bottom = new StackPanel { Spacing = 10, Margin = new Thickness(12, 8, 12, 12) };
            bottom.Children.Add(row1); bottom.Children.Add(row2); bottom.Children.Add(_windows);

            _list.Background = LTheme.B(LTheme.Surface);
            _list.Margin = new Thickness(12, 0, 12, 0);

            var dock = new DockPanel();
            DockPanel.SetDock(top, Dock.Top); dock.Children.Add(top);
            DockPanel.SetDock(bottom, Dock.Bottom); dock.Children.Add(bottom);
            dock.Children.Add(_list);
            Content = dock;

            // ---- behaviour
            _search.TextChanged += (o, e) => Fill();
            _group.SelectionChanged += (o, e) => { _s.StreamGroup = (string)_group.SelectedItem ?? "All"; Fill(); };
            _liveOnly.IsCheckedChanged += (o, e) => { _s.StreamLiveOnly = _liveOnly.IsChecked == true; Fill(); };
            _refresh.Click += async (o, e) => await RefreshList(true);
            _list.SelectionChanged += (o, e) =>
            {
                var picked = Selected();      // the chosen stream's address goes into the URL box
                if (picked != null) { _url.Text = picked.Group == "URL" ? picked.Description : picked.Url; _urlName.Text = picked.Title; }
                UpdateButtons();
            };
            _list.DoubleTapped += (o, e) => PlaySelected();
            // Recent: remove entries by hand (right-click, or the Delete key).
            var miRemove = new MenuItem { Header = "Remove from Recent" };
            miRemove.Click += (o, e) => RemoveSelectedRecent();
            var miClear = new MenuItem { Header = "Clear all of Recent" };
            miClear.Click += (o, e) => { _net.RemoveRecent(null); Fill(); };
            var recentMenu = new ContextMenu();
            recentMenu.Items.Add(miRemove);
            recentMenu.Items.Add(miClear);
            recentMenu.Opening += (o, e) =>
            {
                if ((string)_group.SelectedItem != "Recent") { e.Cancel = true; return; }
                miRemove.IsEnabled = Selected() != null;
                miClear.IsEnabled = _s.StreamRecent.Count > 0;
            };
            _list.ContextMenu = recentMenu;
            _list.KeyDown += (o, e) => { if (e.Key == Avalonia.Input.Key.Delete) { RemoveSelectedRecent(); e.Handled = true; } };
            _play.Click += (o, e) => PlaySelected();
            _stop.Click += (o, e) => { _stopIn(TargetWindow()); ShowWindows(); };
            _tuner.Click += (o, e) => { _switchToTuner?.Invoke(); ShowWindows(); };
            ToolTip.SetTip(_ytdlp, "YouTube, Twitch and similar pages need yt-dlp to find the stream. Downloads it (about 35 MB) from github.com/yt-dlp.");
            _ytdlp.IsVisible = !WebStream.Available;
            _ytdlp.Click += async (o, e) =>
            {
                _ytdlp.IsEnabled = false;
                _ytdlp.Content = "DOWNLOADING…";
                string err = await WebStream.DownloadAsync();
                _ytdlp.IsEnabled = true;
                _ytdlp.Content = "GET YT-DLP";
                _ytdlp.IsVisible = !WebStream.Available;
                Note(err == null ? "yt-dlp is ready: YouTube and Twitch pages can be played." : "yt-dlp download failed: " + err);
            };
            _fav.Click += (o, e) => { var st = Selected(); if (st != null) { _net.ToggleFavourite(StreamUrl(st)); Fill(); } };
            _playUrl.Click += (o, e) => PlayTypedUrl();
            _url.KeyDown += (o, e) => { if (e.Key == Avalonia.Input.Key.Enter) PlayTypedUrl(); };
            _timer.Tick += async (o, e) => await RefreshList(false);
            _net.AssignmentsChanged += OnAssignments;
            Opened += async (o, e) => { Fill(); ShowWindows(); await RefreshList(false); _timer.Start(); };
            Closed += (o, e) => { _timer.Stop(); _net.AssignmentsChanged -= OnAssignments; };
        }

        private void OnAssignments() { Dispatcher.UIThread.Post(ShowWindows); }

        private async System.Threading.Tasks.Task RefreshList(bool force)
        {
            _refresh.IsEnabled = false;
            _status.Text = "Updating...";
            bool ok = await BatcDirectory.RefreshAsync(force);
            _refresh.IsEnabled = true;
            Fill();
            if (!ok) _status.Text = "BATC list not reached: " + BatcDirectory.LastError;
        }

        /// <summary>A typed URL keeps its address in Description; a BATC stream in Url.</summary>
        private static string StreamUrl(BatcStream st) { return st.Group == "URL" ? st.Description : st.Url; }

        /// <summary>The name a typed URL was played under (Recent), for its favourite.</summary>
        private string RecentTitle(string url)
        {
            var r = _s.StreamRecent?.FirstOrDefault(e => string.Equals(e.Url, url, StringComparison.OrdinalIgnoreCase));
            return r != null && !string.IsNullOrWhiteSpace(r.Title) ? r.Title : null;
        }

        private static string UrlTitle(string url)
        {
            string u = (url ?? "").TrimEnd('/');
            int slash = u.LastIndexOf('/');
            return slash >= 0 && slash < u.Length - 1 ? u.Substring(slash + 1) : u;
        }

        private void Fill()
        {
            string q = (_search.Text ?? "").Trim();
            string group = (string)_group.SelectedItem ?? "All";
            List<BatcStream> all = BatcDirectory.Streams;
            Func<string, BatcStream> byUrl = u => all.FirstOrDefault(a => string.Equals(a.Url, u, StringComparison.OrdinalIgnoreCase));

            IEnumerable<BatcStream> items;
            if (group == "Recent")
                items = _s.StreamRecent.Select(r => byUrl(r.Url) ?? new BatcStream { Title = r.Title, Description = r.Url, Group = "URL" });
            else if (group == "Favourites")
                items = _s.StreamFavourites.Select(u => byUrl(u) ?? new BatcStream { Title = RecentTitle(u) ?? UrlTitle(u), Description = u, Group = "URL" });
            else
            {
                items = all;
                if (group != "All") { string want = group.TrimEnd('s'); items = items.Where(a => a.Group == want); }
                if (_liveOnly.IsChecked == true) items = items.Where(a => a.Live);
            }
            if (q.Length > 0)
                items = items.Where(a => a.Title.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                         a.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                         (a.Description ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
            _shown = items.ToList();

            var rows = new List<Control>();
            foreach (var st in _shown)
            {
                var g = new Grid { ColumnDefinitions = new ColumnDefinitions("24,150,90,56,*") };
                Action<int, string, Color> cell = (col, text, colour) =>
                {
                    var t = new TextBlock { Text = text, Foreground = LTheme.B(colour), FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                    Grid.SetColumn(t, col); g.Children.Add(t);
                };
                Color c = st.Live ? LTheme.Green : LTheme.Text;
                cell(0, _net.IsFavourite(StreamUrl(st)) ? "★" : "", LTheme.Amber);
                cell(1, st.Title, c);
                cell(2, st.Group, LTheme.Muted);
                cell(3, st.Group != "URL" && st.Live ? "LIVE" : "", LTheme.Green);
                cell(4, st.ShortDescription, LTheme.Muted);
                rows.Add(g);
            }
            _list.ItemsSource = rows;

            int total = all.Count, live = all.Count(a => a.Live);
            DateTime when = BatcDirectory.FetchedUtc;
            _status.Text = group == "Recent"
                ? (_s.StreamRecent.Count == 0 ? "Nothing played yet" : "Right-click (or Delete) removes a stream from Recent")
                : total == 0 ? "No list yet" : total + " streams, " + live + " live" + (when > DateTime.MinValue ? " · " + when.ToLocalTime().ToString("HH:mm") : " (cached)");
            UpdateButtons();
        }

        private BatcStream Selected()
        {
            int i = _list.SelectedIndex;
            return i >= 0 && i < _shown.Count ? _shown[i] : null;
        }

        private void UpdateButtons()
        {
            bool can = _canPlay();
            var st = Selected();
            // Not connected: PLAY chooses what the window plays; it starts at CONNECT.
            _play.IsEnabled = st != null;
            _play.Content = can ? "PLAY" : "CHOOSE";
            _stop.IsEnabled = true;
            _playUrl.IsEnabled = true;
            _playUrl.Content = can ? "PLAY URL" : "CHOOSE URL";
            _window.IsEnabled = true;
            _fav.IsEnabled = st != null;
            _tuner.IsVisible = _switchToTuner != null && _s.StreamMode;
            _fav.Content = st != null && _net.IsFavourite(StreamUrl(st)) ? "☆ UNFAVOURITE" : "★ FAVOURITE";
        }

        private int TargetWindow()
        {
            int w = Math.Max(0, _window.SelectedIndex);
            return Math.Min(w, Math.Max(1, _s.ScreenWindows) - 1);
        }

        private void Note(string text)
        {
            _windows.Text = text;
            _windows.Foreground = LTheme.B(LTheme.Amber);
        }

        /// <summary>A YouTube / Twitch page needs yt-dlp: say so instead of failing quietly.</summary>
        private bool NeedsYtDlp(string url)
        {
            if (!WebStream.IsWebPage(url) || WebStream.Available) return false;
            _ytdlp.IsVisible = true;
            Note("This is a web page (YouTube, Twitch …): DATV-OT needs yt-dlp to find its stream. Press GET YT-DLP, then PLAY again.");
            return true;
        }

        private void RemoveSelectedRecent()
        {
            if ((string)_group.SelectedItem != "Recent") return;
            var st = Selected();
            if (st == null) return;
            _net.RemoveRecent(StreamUrl(st));
            Fill();
        }

        private void PlaySelected()
        {
            var st = Selected();
            if (st == null || NeedsYtDlp(StreamUrl(st))) return;
            _playIn(TargetWindow(), new StreamEntry(st.Title, StreamUrl(st)));
            ShowWindows();
        }

        private void PlayTypedUrl()
        {
            string url = (_url.Text ?? "").Trim();
            if (url.Length == 0 || NeedsYtDlp(url)) return;
            string name = (_urlName.Text ?? "").Trim();
            _playIn(TargetWindow(), new StreamEntry(name.Length > 0 ? name : UrlTitle(url), url));
            ShowWindows();
        }

        /// <summary>The main window changed a window's stream.</summary>
        public void Refresh() { ShowWindows(); }

        /// <summary>Opened from a window (its letter, or its "Choose a stream"): play in that window.</summary>
        public void SelectWindow(int rx)
        {
            if (rx >= 0 && rx < _window.ItemCount) _window.SelectedIndex = rx;
        }

        private void ShowWindows()
        {
            bool can = _canPlay();
            var lines = new List<string>();
            for (int i = 0; i < _s.ScreenWindows; i++)
            {
                string what;
                if (!_s.IsStreamWindow(i)) what = "receiver (live off air)";
                else
                {
                    var a = _net.Assigned(i);
                    what = a == null ? "stream: —" : a.Title + "   (" + (can ? _net.State(i) : "plays at CONNECT") + ")";
                }
                lines.Add("RX " + (char)('A' + i) + ":  " + what);
            }
            string tip = _s.StreamMode ? ""
                : "\nPLAY in a receiver window shows the stream there; STOP gives the window back to the receiver. " +
                  "Extra stream windows beside the receivers: SETTINGS → Stream windows.";
            _windows.Text = string.Join("\n", lines) + tip;
            _windows.Foreground = LTheme.B(LTheme.Text);
            UpdateButtons();
        }
    }
}
