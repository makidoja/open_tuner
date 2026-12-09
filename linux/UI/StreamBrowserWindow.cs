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
        private readonly Action _switchToStreams;
        private readonly Action _switchToTuner;
        private readonly Button _tuner = LTheme.Button("BACK TO TUNER");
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

        public StreamBrowserWindow(LinuxSettings settings, NetworkStreamSource net, Func<bool> canPlay, Action switchToStreams = null, Action switchToTuner = null)
        {
            _s = settings; _net = net; _canPlay = canPlay; _switchToStreams = switchToStreams; _switchToTuner = switchToTuner;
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
            for (int i = 0; i < 4; i++) _window.Items.Add("RX " + (char)('A' + i));
            _window.SelectedIndex = 0;
            _window.Width = 110;
            var row1 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row1.Children.Add(LTheme.Label("Play in", 12, false, LTheme.Muted));
            row1.Children.Add(_window); row1.Children.Add(_play); row1.Children.Add(_stop); row1.Children.Add(_fav); row1.Children.Add(_tuner);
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
            _list.DoubleTapped += (o, e) => PlaySelected(false);
            _play.Click += (o, e) => PlaySelected(true);
            _stop.Click += (o, e) => { _net.StopWindow(_window.SelectedIndex); ShowWindows(); };
            _tuner.Click += (o, e) => { _switchToTuner?.Invoke(); ShowWindows(); };
            _fav.Click += (o, e) => { var st = Selected(); if (st != null) { _net.ToggleFavourite(st.Url); Fill(); } };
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
                items = _s.StreamFavourites.Select(u => byUrl(u) ?? new BatcStream { Title = UrlTitle(u), Description = u, Group = "URL" });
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
                cell(0, _net.IsFavourite(st.Url) ? "★" : "", LTheme.Amber);
                cell(1, st.Title, c);
                cell(2, st.Group, LTheme.Muted);
                cell(3, st.Group != "URL" && st.Live ? "LIVE" : "", LTheme.Green);
                cell(4, st.ShortDescription, LTheme.Muted);
                rows.Add(g);
            }
            _list.ItemsSource = rows;

            int total = all.Count, live = all.Count(a => a.Live);
            DateTime when = BatcDirectory.FetchedUtc;
            _status.Text = total == 0 ? "No list yet" : total + " streams, " + live + " live" + (when > DateTime.MinValue ? " · " + when.ToLocalTime().ToString("HH:mm") : " (cached)");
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
            bool canSwitch = _switchToStreams != null;
            var st = Selected();
            _play.IsEnabled = st != null && (can || canSwitch);
            _play.Content = can || !canSwitch ? "PLAY" : "SWITCH TO STREAMS + PLAY";
            _stop.IsEnabled = can;
            _playUrl.IsEnabled = can || canSwitch;
            _window.IsEnabled = can || canSwitch;
            _fav.IsEnabled = st != null;
            _tuner.IsVisible = _switchToTuner != null && _s.StreamMode;
            _fav.Content = st != null && _net.IsFavourite(st.Url) ? "☆ UNFAVOURITE" : "★ FAVOURITE";
        }

        /// <summary>
        /// Not in Network streams mode: the PLAY button switches the receiver to
        /// Network streams (stopping the tuner) and plays; a double-click only says how,
        /// so a stray double-click never stops a tuner that is receiving.
        /// </summary>
        private bool EnsureStreams(bool mayStopTuner)
        {
            if (_canPlay()) return true;
            if (!mayStopTuner || _switchToStreams == null)
            {
                _windows.Text = "The receiver is not in Network streams mode. Press \"SWITCH TO STREAMS + PLAY\" (this stops the tuner), " +
                                "or choose \"Network streams\" as the receiver in SETTINGS and press CONNECT.";
                _windows.Foreground = LTheme.B(LTheme.Amber);
                return false;
            }
            _switchToStreams();
            if (!_canPlay()) { _windows.Text = "Could not start Network streams."; _windows.Foreground = LTheme.B(LTheme.Amber); return false; }
            return true;
        }

        private int TargetWindow()
        {
            int w = Math.Max(0, _window.SelectedIndex);
            return Math.Min(w, Math.Max(1, _s.ActiveReceivers) - 1);
        }

        private void PlaySelected(bool mayStopTuner)
        {
            var st = Selected();
            if (st == null || !EnsureStreams(mayStopTuner)) return;
            _net.Play(TargetWindow(), new StreamEntry(st.Title, st.Url));
            ShowWindows();
        }

        private void PlayTypedUrl()
        {
            string url = (_url.Text ?? "").Trim();
            if (url.Length == 0 || !EnsureStreams(true)) return;
            string name = (_urlName.Text ?? "").Trim();
            _net.Play(TargetWindow(), new StreamEntry(name.Length > 0 ? name : UrlTitle(url), url));
            ShowWindows();
        }

        private void ShowWindows()
        {
            if (!_canPlay())
            {
                _windows.Text = _switchToStreams != null
                    ? "The tuner is in use. Select a stream and press \"SWITCH TO STREAMS + PLAY\" to change the receiver to Network streams (SETTINGS → Receiver changes it back)."
                    : "Browse now. To play, choose \"Network streams\" as the receiver in SETTINGS and press CONNECT.";
                _windows.Foreground = LTheme.B(LTheme.Muted);
                UpdateButtons();
                return;
            }
            var lines = new List<string>();
            for (int i = 0; i < _s.ActiveReceivers; i++)
            {
                var a = _net.Assigned(i);
                lines.Add("RX " + (char)('A' + i) + ":  " + (a == null ? "—" : a.Title + "   (" + _net.State(i) + ")"));
            }
            _windows.Text = string.Join("\n", lines);
            _windows.Foreground = LTheme.B(LTheme.Text);
            UpdateButtons();
        }
    }
}
