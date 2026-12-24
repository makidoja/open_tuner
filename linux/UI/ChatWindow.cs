using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using OpenTuner.Linux.Core;
using Serilog;
using SocketIOClient;

namespace OpenTuner.Linux.UI
{
    /// <summary>
    /// BATC QO-100 wideband chat (eshail.batc.org.uk/wb), the same Socket.IO
    /// room the Windows OpenTuner and the BATC web page use. Closing the
    /// window hides it so the connection and history stay.
    /// </summary>
    public sealed class ChatWindow : Window
    {
        private const string Server = "https://eshail.batc.org.uk/";
        private const int MaxLines = 1500;
        private static readonly Color NickColour = Color.FromRgb(251, 222, 45);
        private static readonly Color MsgColour = Color.FromRgb(204, 204, 204);
        private static readonly Color MineColour = Color.FromRgb(77, 208, 255);

        private readonly LinuxSettings _settings;
        private readonly Func<int, ReceiverStatus> _status;
        private readonly Func<int> _receivers;
        private readonly SelectableTextBlock _chat;
        private readonly ScrollViewer _chatScroll;
        private readonly ListBox _users;
        private readonly TextBox _nick, _message, _dish;
        private readonly Button _send, _setNick;
        private readonly TextBlock _connected;
        private readonly Border _connectedPill;
        private readonly Button[] _report = new Button[LinuxSettings.MaxReceivers];
        private SocketIO _client;
        private int _lines;
        private string _rightClickText = "";
        private bool _closingForReal;
        private string _myNick = "";

        public ChatWindow(LinuxSettings settings, Func<int, ReceiverStatus> status, Func<int> receivers)
        {
            _settings = settings;
            _status = status;
            _receivers = receivers;
            Title = ChannelTitle + " Chat";
            Icon = LTheme.AppIcon();
            Width = Math.Max(600, settings.ChatWidth); Height = Math.Max(400, settings.ChatHeight);
            MinWidth = 640; MinHeight = 320;   // FitTopBar raises it to the top bar's width
            SizeChanged += (o, e) => FitTopBar();
            Background = LTheme.B(LTheme.Bg);
            Topmost = settings.ChatStayOnTop;

            // ---- top: nick, connection, stay on top
            _nick = LTheme.TextBox(); _nick.Width = 110; _nick.Text = settings.ChatNick ?? "";
            _nick.Watermark = "callsign";
            _nick.KeyDown += (s, e) => { if (e.Key == Key.Enter) SetNick(); };
            _setNick = LTheme.Button("SET NICK"); _setNick.Width = 70; _setNick.Height = 30; _setNick.Padding = new Thickness(4, 0); _setNick.MinWidth = 0;
            _setNick.Click += (s, e) => SetNick();
            // A pill like the main window's CONNECTED button: green when connected, grey otherwise.
            _connected = LTheme.Label("CONNECTING", 12, true, LTheme.Text);
            _connected.VerticalAlignment = VerticalAlignment.Center;
            _connected.HorizontalAlignment = HorizontalAlignment.Center;
            _connected.Foreground = Brushes.White;
            _connectedPill = new Border
            {
                Child = _connected, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
                Height = 30, MinWidth = 124, Padding = new Thickness(10, 0),
                Background = LTheme.B(Color.FromRgb(75, 84, 95)), BorderBrush = LTheme.B(Color.FromRgb(108, 119, 131))
            };
            // Latching buttons: green (as CONNECTED) when on.
            var autoLogin = Latch("AUTO LOG ON", settings.ChatAutoLogin, on => _settings.ChatAutoLogin = on);
            var hideReports = Latch("HIDE REPORTS", settings.ChatHideReports, SetHideReports);
            ToolTip.SetTip(hideReports, "Leave signal reports (SigReport: ...) out of the chat. Nothing is deleted: switch it off and they are back.");
            var onTop = Latch("STAY ON TOP", settings.ChatStayOnTop, on => { _settings.ChatStayOnTop = on; Topmost = on; });


            // One line, left to right: nick, set nick, auto log on, stay on top,
            // dish, signal reports, connected. Wraps only if the window is narrow.
            // Left: nick and options. Right (from DISH on): dish, signal reports, connected.
            var leftBar = new StackPanel { Orientation = Orientation.Horizontal };
            var rightBar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var top = new DockPanel { Margin = new Thickness(10, 8, 10, 6) };
            _leftBar = leftBar; _rightBar = rightBar;
            DockPanel.SetDock(rightBar, Dock.Right);
            top.Children.Add(rightBar);
            top.Children.Add(leftBar);
            Panel target = leftBar;
            void Add(Control c, double gap = 10) { c.VerticalAlignment = VerticalAlignment.Center; c.Margin = new Thickness(0, 2, gap, 2); target.Children.Add(c); }
            // Channel: the QO-100 wideband chat or any BATC stream's chat.
            _channel = LTheme.Button(ChannelTitle + "  ▾"); _channel.Height = 30;
            ToolTip.SetTip(_channel, "Chat channel: the QO-100 wideband chat or a BATC stream's chat");
            _channel.Click += async (s, e) => await ShowChannels();
            Add(LTheme.Label("CHAT:", 12, true, LTheme.Muted), 6);
            Add(_channel, 10);
            Add(LTheme.Label("NICK:", 12, true, LTheme.Muted), 6);
            Add(_nick, 4); Add(_setNick, 10);
            Add(autoLogin, 6);
            Add(hideReports, 10);
            // SETTINGS: the signal report text (its {placeholders}) and the chat's text size.
            var chatSettings = LTheme.Button("SETTINGS"); chatSettings.Height = 30; chatSettings.Padding = new Thickness(8, 0); chatSettings.MinWidth = 0;
            ToolTip.SetTip(chatSettings, "Chat settings: the signal report text, the chat's text size");
            chatSettings.Click += async (s, e) => await ShowSettings();
            _dish = LTheme.TextBox(); _dish.Width = 70; _dish.Text = settings.ChatDish ?? ""; _dish.Watermark = "e.g. 1.2";
            _dish.LostFocus += (s, e) => _settings.ChatDish = (_dish.Text ?? "").Trim();
            target = rightBar;
            Add(LTheme.Label("DISH (m):", 12, true, LTheme.Muted), 6);
            Add(_dish, 10);
            for (int rx = 0; rx < LinuxSettings.MaxReceivers; rx++)
            {
                int r = rx;
                // "● A" in the receiver's colour, as on the tiles
                _report[rx] = LTheme.Button("\u25CF " + (char)('A' + rx)); _report[rx].Foreground = LTheme.B(QuickTuneView.ReceiverColour(rx));
                _report[rx].Width = 42; _report[rx].FontSize = 11; _report[rx].Height = 30; _report[rx].Padding = new Thickness(2, 0); _report[rx].MinWidth = 0;
                ToolTip.SetTip(_report[rx], "Put a signal report for RX " + (char)('A' + rx) + " in the message box (and the clipboard)");
                _report[rx].Click += async (s, e) => await SignalReport(r);
                if (rx == 0) Add(LTheme.Label("SIG REPORT:", 12, true, LTheme.Muted), 6);
                Add(_report[rx], rx == LinuxSettings.MaxReceivers - 1 ? 10 : 4);
            }
            Add(onTop, 6);
            Add(chatSettings, 6);      // far right, before CONNECTED
            Add(_connectedPill, 0);

            // ---- users | transcript
            _users = new ListBox
            {
                Background = LTheme.B(LTheme.Surface), Foreground = LTheme.B(MsgColour),
                FontWeight = FontWeight.SemiBold, FontSize = 12.5, Width = 180
            };
            ToolTip.SetTip(_users, "Double-click a name to mention them");
            // Single-spaced names (the Fluent list item is padded for touch).
            _users.Styles.Add(new Avalonia.Styling.Style(x => x.OfType<ListBoxItem>())
            {
                Setters =
                {
                    new Avalonia.Styling.Setter(ListBoxItem.PaddingProperty, new Thickness(8, 2)),
                    new Avalonia.Styling.Setter(Layoutable.MinHeightProperty, 0d)
                }
            });
            _users.DoubleTapped += (s, e) =>
            {
                var who = _users.SelectedItem as string;
                if (string.IsNullOrEmpty(who) || !_message.IsEnabled) return;
                _message.Text = ((_message.Text ?? "").TrimEnd() + " @" + who + " ").TrimStart();
                _message.Focus();
                _message.CaretIndex = _message.Text.Length;
            };
            _chat = new SelectableTextBlock
            {
                FontFamily = new FontFamily("monospace"), FontSize = Math.Max(9, settings.ChatFontSize),
                Foreground = LTheme.B(MsgColour), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 6),
                Inlines = new InlineCollection()
            };
            _chatScroll = new ScrollViewer { Content = _chat, Background = LTheme.B(Color.FromRgb(7, 19, 31)), HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };

            // Right click on the transcript: Copy / Select all. Opened by hand on
            // the right button, because the text block takes the click (and
            // would clear the highlighted text) before a ContextMenu can open.
            var copyItem = new MenuItem { Header = "Copy" };
            copyItem.Click += async (s, e) => await CopyText(_rightClickText);
            var selectAllChat = new MenuItem { Header = "Select all" };
            selectAllChat.Click += (s, e) => _chat.SelectAll();
            var chatMenu = new ContextMenu { Items = { copyItem, selectAllChat } };
            _chatScroll.AddHandler(PointerPressedEvent, (s, e) =>
            {
                if (!e.GetCurrentPoint(_chatScroll).Properties.IsRightButtonPressed) return;
                _rightClickText = _chat.SelectedText;   // keep the highlight
                e.Handled = true;
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
            _chatScroll.AddHandler(PointerReleasedEvent, (s, e) =>
            {
                if (e.InitialPressMouseButton != MouseButton.Right) return;
                e.Handled = true;
                copyItem.IsEnabled = !string.IsNullOrEmpty(_rightClickText);
                chatMenu.Open(_chatScroll);
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);

            // ---- message entry
            _message = LTheme.TextBox();
            var paste = new MenuItem { Header = "Paste" };
            paste.Click += (s, e) => { _message.Focus(); _message.Paste(); };
            var copyMsg = new MenuItem { Header = "Copy" };
            copyMsg.Click += (s, e) => _message.Copy();
            var cut = new MenuItem { Header = "Cut" };
            cut.Click += (s, e) => _message.Cut();
            var selectAllMsg = new MenuItem { Header = "Select all" };
            selectAllMsg.Click += (s, e) => _message.SelectAll();
            _message.ContextFlyout = null;
            var messageMenu = new ContextMenu { Items = { paste, copyMsg, cut, selectAllMsg } };
            _message.AddHandler(PointerPressedEvent, (s, e) =>
            {
                if (e.GetCurrentPoint(_message).Properties.IsRightButtonPressed) e.Handled = true;
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
            _message.AddHandler(PointerReleasedEvent, (s, e) =>
            {
                if (e.InitialPressMouseButton != MouseButton.Right) return;
                e.Handled = true;
                bool hasSelection = !string.IsNullOrEmpty(_message.SelectedText);
                copyMsg.IsEnabled = cut.IsEnabled = hasSelection;
                messageMenu.Open(_message);
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
            _message.Watermark = "Set your nick to chat";
            _message.KeyDown += (s, e) => { if (e.Key == Key.Enter) SendMessage(); };
            _send = LTheme.Button("SEND", true); _send.Width = 90; _send.Height = 32; _send.IsEnabled = false;
            _send.Click += (s, e) => SendMessage();
            var entry = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            DockPanel.SetDock(_send, Dock.Right); _send.Margin = new Thickness(8, 0, 0, 0);
            entry.Children.Add(_send); entry.Children.Add(_message);

            var right = new DockPanel();
            DockPanel.SetDock(entry, Dock.Bottom);
            right.Children.Add(entry);
            right.Children.Add(new Border { Child = _chatScroll, BorderBrush = LTheme.B(LTheme.Border), BorderThickness = new Thickness(1) });

            var body = new DockPanel { Margin = new Thickness(10, 0, 10, 10) };
            var usersBorder = new Border { Child = _users, BorderBrush = LTheme.B(LTheme.Border), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 8, 0) };
            DockPanel.SetDock(usersBorder, Dock.Left);
            body.Children.Add(usersBorder);
            body.Children.Add(right);

            var root = new DockPanel();
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top); root.Children.Add(body);
            Content = root;

            Opened += (s, e) => UpdateReportButtons();
            Activated += (s, e) => UpdateReportButtons();
        }

        private async Task CopyText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            try { if (Clipboard != null) await Clipboard.SetTextAsync(text); }
            catch (Exception ex) { Log.Warning(ex, "[BATC-CHAT] Copy failed"); }
        }

        private static Control Centre(Control c) { c.VerticalAlignment = VerticalAlignment.Center; return c; }

        private void UpdateReportButtons()
        {
            int n = _receivers();
            for (int rx = 0; rx < LinuxSettings.MaxReceivers; rx++) _report[rx].IsVisible = rx < n;
            FitTopBar();
        }

        private StackPanel _leftBar, _rightBar;

        /// <summary>
        /// One line when both groups fit; otherwise dish, the RX A-H report buttons and "connected"
        /// go on a line of their own under the nick and options (8 report buttons are ~500 px),
        /// rather than squeezing the left group. The window is never narrower than the wider group.
        /// </summary>
        private void FitTopBar()
        {
            if (_leftBar == null) return;
            var inf = new Size(double.PositiveInfinity, double.PositiveInfinity);
            _leftBar.Measure(inf); _rightBar.Measure(inf);
            double left = _leftBar.DesiredSize.Width, right = _rightBar.DesiredSize.Width;
            double inner = (Bounds.Width > 0 ? Bounds.Width : Width) - 20;
            bool stacked = left + right + 12 > inner;
            DockPanel.SetDock(_rightBar, stacked ? Dock.Bottom : Dock.Right);
            _rightBar.HorizontalAlignment = stacked ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            _rightBar.Margin = new Thickness(0, stacked ? 4 : 0, 0, 0);
            MinWidth = Math.Max(640, Math.Max(left, right) + 30);
        }

        /// <summary>The signal report text, with its {placeholders}, an example and DEFAULT; the text size.</summary>
        private async System.Threading.Tasks.Task ShowSettings()
        {
            var w = new Window
            {
                Title = "BATC Chat - Settings", Width = 760, SizeToContent = SizeToContent.Height, CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = LTheme.B(LTheme.Bg), Icon = LTheme.AppIcon()
            };
            var template = LTheme.TextBox();
            template.Text = string.IsNullOrWhiteSpace(_settings.ChatSigReport) ? LinuxSettings.DefaultSigReport : _settings.ChatSigReport;
            template.TextWrapping = TextWrapping.Wrap; template.MinHeight = 52;
            var help = new TextBlock
            {
                FontFamily = new FontFamily("monospace"), FontSize = 12, Foreground = LTheme.B(LTheme.Text), LineHeight = 18,
                Text = "{SN}     service (callsign)           {SP}     provider\n" +
                       "{DBM}    D margin                      {MER}    MER (dB)\n" +
                       "{MODCOD} modulation / FEC              {SR}     symbol rate (kS)\n" +
                       "{FREQ}   frequency (MHz)               {TSERR}  TS errors since tuning\n" +
                       "{CODEC}  codecs short, e.g. H.265/AAC   {VCODEC} video   {ACODEC} audio\n\n" +
                       "Anything else is sent as typed. The dish size (DISH box) is added on the end as \"Dish: 1.2m\"."
            };
            var preview = new TextBlock { Foreground = LTheme.B(LTheme.Green), TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };
            var sample = new ReceiverStatus
            {
                ScanState = 2, Service = "M0CKE", Provider = "QO-100", Margin = "4.2", Mer = "9.3", Modcod = "QPSK 2/3",
                VideoType = "H.265", AudioType = "AAC", SymbolRate = 333, FrequencyKHz = 10494750, TsErrors = 0
            };
            void ShowPreview() { preview.Text = BuildReport(template.Text, sample, (_dish.Text ?? "").Trim()); }
            template.TextChanged += (o, e) => ShowPreview();
            ShowPreview();
            var font = new NumericUpDown { Minimum = 8, Maximum = 30, Increment = 1, Value = _settings.ChatFontSize, Width = 120, FormatString = "0" };
            var reset = LTheme.Button("DEFAULT TEXT");
            reset.Click += (o, e) => template.Text = LinuxSettings.DefaultSigReport;
            var save = LTheme.Button("SAVE", true); save.Width = 90;
            var cancel = LTheme.Button("CANCEL"); cancel.Width = 90;
            bool ok = false;
            save.Click += (o, e) => { ok = true; w.Close(); };
            cancel.Click += (o, e) => w.Close();
            var sizeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            sizeRow.Children.Add(Centre(LTheme.Label("Chat text size:", 12, false, LTheme.Text)));
            sizeRow.Children.Add(font);
            var buttons = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            right.Children.Add(save); right.Children.Add(cancel);
            DockPanel.SetDock(right, Dock.Right);
            buttons.Children.Add(right); buttons.Children.Add(new StackPanel { Children = { reset } });
            var stack = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
            stack.Children.Add(LTheme.Label("SIGNAL REPORT TEXT  (the RX A-H buttons)", 11.5, true, LTheme.Muted));
            stack.Children.Add(template);
            stack.Children.Add(help);
            stack.Children.Add(LTheme.Label("EXAMPLE", 11.5, true, LTheme.Muted));
            stack.Children.Add(preview);
            stack.Children.Add(sizeRow);
            stack.Children.Add(buttons);
            w.Content = stack;
            await w.ShowDialog(this);
            if (!ok) return;
            string t = (template.Text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            _settings.ChatSigReport = t.Length == 0 ? LinuxSettings.DefaultSigReport : t;
            _settings.ChatFontSize = (int)(font.Value ?? 12);
            _chat.FontSize = Math.Max(9, _settings.ChatFontSize);
            try { _settings.Save(); } catch (Exception ex) { Log.Warning(ex, "[BATC-CHAT] Could not save the settings"); }
            Log.Information("[BATC-CHAT] Signal report text: {Template}", _settings.ChatSigReport);
        }

        // ------------------------------------------------------------ connection

        // ---- chat channels. A BATC stream's chat uses the same Socket.IO events as the wideband
        // chat; its room is the stream name (batc.org.uk/live/<name>), served from batc.org.uk/live-chat.
        public const string WidebandTitle = "QO-100 Wideband";
        private Button _channel;

        public string ChannelTitle => string.IsNullOrWhiteSpace(_settings.ChatRoom) ? WidebandTitle
            : string.IsNullOrWhiteSpace(_settings.ChatRoomTitle) ? _settings.ChatRoom : _settings.ChatRoomTitle;

        private async System.Threading.Tasks.Task ShowChannels()
        {
            var menu = new MenuFlyout();
            void Item(string text, Action act, bool enabled = true)
            {
                var mi = new MenuItem { Header = text, IsEnabled = enabled };
                if (act != null) mi.Click += (s, e) => act();
                menu.Items.Add(mi);
            }
            // QO-100 wideband first; the live streams in a submenu, so a long list
            // never pushes the wideband entry off the screen.
            Item(WidebandTitle + (string.IsNullOrWhiteSpace(_settings.ChatRoom) ? "   ✓" : ""), () => SwitchRoom("", ""));
            menu.Items.Add(new Separator());
            try { await BatcDirectory.RefreshAsync(false); } catch { }
            var live = BatcDirectory.Streams.FindAll(st => st.Live);
            var sub = new MenuItem { Header = "BATC streams live now (" + live.Count + ")", IsEnabled = live.Count > 0 };
            foreach (var st in live.Take(40))
            {
                var stream = st;
                var mi = new MenuItem { Header = stream.Title + "   (" + stream.Group + ")" };
                mi.Click += (s, e) => SwitchRoom(stream.Name, stream.Title);
                sub.Items.Add(mi);
            }
            menu.Items.Add(sub);
            if (live.Count == 0) Item("(no live streams, or the BATC list could not be read)", null, false);
            Item("Other stream's chat…", async () =>
            {
                var box = LTheme.TextBox(); box.Watermark = "stream name, e.g. gb3fv"; box.Width = 300;
                var ok = LTheme.Button("OK", true);
                var dlg = new Window { Title = "Chat channel", Width = 360, Height = 140, Background = LTheme.B(LTheme.Bg), WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false };
                var panel = new StackPanel { Margin = new Thickness(14), Spacing = 10 };
                panel.Children.Add(LTheme.Label("BATC stream name, as in batc.org.uk/live/<name>:", 12));
                panel.Children.Add(box); panel.Children.Add(ok);
                dlg.Content = panel;
                string chosen = null;
                ok.Click += (s, e) => { chosen = box.Text; dlg.Close(); };
                box.KeyDown += (s, e) => { if (e.Key == Key.Enter) { chosen = box.Text; dlg.Close(); } };
                await dlg.ShowDialog(this);
                string name = (chosen ?? "").Trim();
                int slash = name.LastIndexOf('/');
                if (slash >= 0) name = name.Substring(slash + 1);
                if (name.Length > 0) SwitchRoom(name.ToLowerInvariant(), name.ToUpperInvariant());
            });
            menu.ShowAt(_channel);
        }

        /// <summary>Switch to another channel ("" = QO-100 wideband).</summary>
        public void SwitchRoom(string room, string title)
        {
            _settings.ChatRoom = (room ?? "").Trim();
            _settings.ChatRoomTitle = (title ?? "").Trim();
            _settings.Save();
            var old = _client;
            _client = null;
            if (old != null) { try { old.DisconnectAsync(); } catch { } try { old.Dispose(); } catch { } }
            SetConnected(false);
            ClearChat();
            _channel.Content = ChannelTitle + "  ▾";
            Title = ChannelTitle + " Chat";
            Connect();
        }

        /// <summary>Ask the Socket.IO client for Engine.IO protocol 3 (Socket.IO 2.x servers).</summary>
        internal static void UseEngineIo3(SocketIOOptions options)
        {
            try
            {
                var p = options.GetType().GetProperty("EIO");
                if (p == null || !p.CanWrite) return;
                var t = p.PropertyType;
                p.SetValue(options, t.IsEnum ? Enum.ToObject(t, 3) : Convert.ChangeType(3, t));
            }
            catch (Exception ex) { Log.Warning("[BATC-CHAT] Could not select Engine.IO 3: " + ex.Message); }
        }

        /// <summary>CI check: connect to a chat room ("" or eshail-wb = wideband) and wait for its history.</summary>
        public static int Probe(string room)
        {
            bool wideband = room.Length == 0 || room == "eshail-wb";
            var options = new SocketIOOptions
            {
                Path = wideband ? "/wb/chat/socket.io" : "/live-chat/socket.io",
                Query = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("room", wideband ? "eshail-wb" : room) }
            };
            if (!wideband) UseEngineIo3(options);
            var got = new TaskCompletionSource<string>();
            using var c = new SocketIO(wideband ? Server : "https://batc.org.uk/", options);
            c.On("history", r => got.TrySetResult("history: " + r.ToString().Length + " chars"));
            c.OnError += (s, e) => Console.WriteLine("error: " + e);
            try { c.ConnectAsync().Wait(TimeSpan.FromSeconds(20)); }
            catch (Exception ex) { Console.WriteLine("connect failed: " + (ex.InnerException ?? ex).Message); return 1; }
            Console.WriteLine("connected=" + c.Connected);
            bool ok = got.Task.Wait(TimeSpan.FromSeconds(15));
            Console.WriteLine(ok ? got.Task.Result : "no history received");
            return c.Connected && ok ? 0 : 1;
        }

        public void Connect()
        {
            if (_client != null) return;
            string room = (_settings.ChatRoom ?? "").Trim();
            bool wideband = room.Length == 0 || room == "eshail-wb";
            AddLine("", "", "Connecting to " + ChannelTitle + "…");
            try
            {
                var options = new SocketIOOptions
                {
                    Path = wideband ? "/wb/chat/socket.io" : "/live-chat/socket.io",
                    Query = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("room", wideband ? "eshail-wb" : room) }
                };
                // The stream chats on batc.org.uk run an older Socket.IO 2.x server
                // (Engine.IO 3); the wideband chat runs Engine.IO 4.
                if (!wideband) UseEngineIo3(options);
                _client = new SocketIO(wideband ? Server : "https://batc.org.uk/", options);
                _client.OnConnected += (s, e) => Ui(() =>
                {
                    Log.Information("[BATC-CHAT] Connected");
                    SetConnected(true);
                    if (_settings.ChatAutoLogin) SetNick();
                });
                _client.OnDisconnected += (s, reason) => Ui(() =>
                {
                    Log.Information("[BATC-CHAT] Disconnected: " + reason);
                    SetConnected(false);
                });
                _client.OnError += (s, error) => Log.Warning("[BATC-CHAT] Socket.IO error: " + error);
                _client.On("history", r => { var v = Value(r); Ui(() => { ShowUsers(v); ShowHistory(v); }); });
                _client.On("nicks", r => { var v = Value(r); Ui(() => ShowUsers(v)); });
                _client.On("message", r => { var v = Value(r); Ui(() => ShowMessage(v)); });
                _client.On("viewers", r =>
                {
                    var v = Value(r);
                    JsonElement num;
                    if (v.ValueKind == JsonValueKind.Object && v.TryGetProperty("num", out num))
                        Ui(() => Title = ChannelTitle + " Chat - Viewers: " + num.ToString());
                });
                Log.Information("[BATC-CHAT] Connecting to {Channel}", ChannelTitle);
                _client.ConnectAsync().ContinueWith(t =>
                {
                    if (!t.IsFaulted) return;
                    var ex = t.Exception?.GetBaseException();
                    Log.Error(ex, "[BATC-CHAT] Connection failed");
                    Ui(() => AddLine("", "", "Chat connection failed: " + (ex != null ? ex.Message : "unknown error")));
                });
            }
            catch (Exception ex)
            {
                Log.Error(ex, "[BATC-CHAT] Could not start the chat connection");
                AddLine("", "", "Chat connection failed: " + ex.Message);
            }
        }

        private static JsonElement Value(SocketIOResponse r)
        {
            try { return r.GetValue(0); } catch { return default(JsonElement); }
        }

        private static void Ui(Action a) { Dispatcher.UIThread.Post(a); }

        /// <summary>A latching button: green with white text when on, as the CONNECTED pill.</summary>
        private static Button Latch(string text, bool initial, Action<bool> changed)
        {
            var b = LTheme.Button(text);
            b.Height = 30; b.MinWidth = 0; b.Padding = new Thickness(10, 0);
            bool on = initial;
            void Show()
            {
                LTheme.Paint(b, on ? Color.FromRgb(17, 91, 59) : LTheme.Surface2, on ? Color.FromRgb(38, 140, 86) : LTheme.Border);
                b.Foreground = on ? Brushes.White : LTheme.B(LTheme.Text);
            }
            b.Click += (s, e) => { on = !on; Show(); changed(on); };
            Show();
            return b;
        }

        private void SetConnected(bool on)
        {
            _connected.Text = on ? "CONNECTED" : "NOT CONNECTED";
            _connectedPill.Background = LTheme.B(on ? Color.FromRgb(17, 91, 59) : Color.FromRgb(75, 84, 95));
            _connectedPill.BorderBrush = LTheme.B(on ? Color.FromRgb(38, 140, 86) : Color.FromRgb(108, 119, 131));
            bool canChat = on && _myNick.Length > 0;
            _send.IsEnabled = canChat;   // the box stays usable for typing / pasting
            _message.Watermark = canChat ? "Message (Enter to send)" : on ? "Set your nick to chat" : "Not connected";
        }

        private class NickInfo { [JsonPropertyName("nick")] public string Nick { get; set; } }
        private class ChatMessage { [JsonPropertyName("message")] public string Message { get; set; } }

        private void SetNick()
        {
            string nick = (_nick.Text ?? "").Trim();
            if (nick.Length == 0 || nick.Equals("NONICK", StringComparison.OrdinalIgnoreCase)) { _nick.Focus(); return; }
            _settings.ChatNick = nick;      // keep the user's own capitalisation
            if (_client == null || !_client.Connected) return;
            _client.EmitAsync("setnick", new NickInfo { Nick = nick });
            bool changed = _myNick != nick;
            _myNick = nick;
            SetConnected(true);
            if (changed) AddLine(DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture), "Chat", "You are now known as '" + nick + "'");
            Log.Information("[BATC-CHAT] Nick set to {Nick}", nick);
        }

        private void SendMessage()
        {
            string msg = (_message.Text ?? "").Trim();
            if (msg.Length == 0 || _client == null || !_client.Connected || _myNick.Length == 0) return;
            _client.EmitAsync("message", new ChatMessage { Message = msg });
            _message.Text = "";
        }

        // ------------------------------------------------------------ transcript

        private void ShowUsers(JsonElement v)
        {
            JsonElement nicks;
            if (v.ValueKind != JsonValueKind.Object || !v.TryGetProperty("nicks", out nicks) || nicks.ValueKind != JsonValueKind.Array) return;
            var list = new List<string>();
            foreach (var n in nicks.EnumerateArray()) list.Add(n.ToString());
            list.Sort(StringComparer.OrdinalIgnoreCase);
            _users.ItemsSource = list;
        }

        private void ClearChat()
        {
            _messages.Clear();
            _chat.Inlines?.Clear();
            _lines = 0;
            _users.ItemsSource = null;
        }

        private void ShowHistory(JsonElement v)
        {
            JsonElement history;
            if (v.ValueKind != JsonValueKind.Object || !v.TryGetProperty("history", out history) || history.ValueKind != JsonValueKind.Array) return;
            _messages.Clear();
            _chat.Inlines.Clear();
            _lines = 0;
            foreach (var item in history.EnumerateArray()) ShowMessage(item);
        }

        private void ShowMessage(JsonElement m)
        {
            if (m.ValueKind != JsonValueKind.Object) return;
            AddLine(Time(Prop(m, "time")), Prop(m, "name"), Prop(m, "message"));
        }

        private static string Prop(JsonElement e, string name)
        {
            JsonElement p;
            return e.TryGetProperty(name, out p) ? p.ToString() : "";
        }

        private static string Time(string iso)
        {
            DateTime t;
            return DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t)
                ? t.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture) : "";
        }

        // Every line of this channel, so hidden signal reports come back when they are shown again.
        private readonly List<(string Time, string Nick, string Msg)> _messages = new List<(string, string, string)>();

        /// <summary>A signal report, as sent by OpenTuner, DATV-OT, OpenReceiver and others.</summary>
        internal static bool IsSignalReport(string msg)
        {
            return msg != null && msg.IndexOf("SigReport:", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>HIDE REPORTS: leave signal reports out of the transcript, or show them again.</summary>
        internal void SetHideReports(bool hide)
        {
            _settings.ChatHideReports = hide;
            _chat.Inlines.Clear();
            _lines = 0;
            foreach (var m in _messages) Render(m.Time, m.Nick, m.Msg);
            Dispatcher.UIThread.Post(() => _chatScroll.ScrollToEnd(), DispatcherPriority.Background);
        }

        public void AddLine(string time, string nick, string msg)
        {
            _messages.Add((time, nick, msg));
            if (_messages.Count > MaxLines) _messages.RemoveAt(0);
            Render(time, nick, msg);
        }

        private void Render(string time, string nick, string msg)
        {
            if (_settings.ChatHideReports && IsSignalReport(msg)) return;
            bool atBottom = _chatScroll.Offset.Y >= _chatScroll.Extent.Height - _chatScroll.Viewport.Height - 30;
            var inl = _chat.Inlines;
            if (time.Length > 0) inl.Add(new Run(time + " ") { Foreground = LTheme.B(LTheme.Muted) });
            if (nick.Length > 0)
            {
                bool mine = _myNick.Length > 0 && nick.Equals(_myNick, StringComparison.OrdinalIgnoreCase);
                inl.Add(new Run("<" + nick + "> ") { Foreground = LTheme.B(mine ? MineColour : NickColour), FontWeight = FontWeight.Bold });
            }
            bool mentioned = _myNick.Length > 0 && msg.IndexOf(_myNick, StringComparison.OrdinalIgnoreCase) >= 0 && !nick.Equals(_myNick, StringComparison.OrdinalIgnoreCase);
            inl.Add(new Run(msg) { Foreground = LTheme.B(mentioned ? LTheme.Green : MsgColour) });
            inl.Add(new LineBreak());
            _lines++;
            // Keep the transcript bounded: drop the oldest lines.
            while (_lines > MaxLines && inl.Count > 0)
            {
                int i = 0;
                while (i < inl.Count && !(inl[i] is LineBreak)) i++;
                for (int k = 0; k <= i && inl.Count > 0; k++) inl.RemoveAt(0);
                _lines--;
            }
            if (atBottom) Dispatcher.UIThread.Post(() => _chatScroll.ScrollToEnd(), DispatcherPriority.Background);
        }

        // ------------------------------------------------------------ signal reports

        /// <summary>"SigReport: {SN}/{SP} - {DBM} - ({MER}) - {MODCOD} - {CODEC} - {SR} - {FREQ} - TS err: {TSERR}", as Windows.</summary>
        public static string BuildReport(string template, ReceiverStatus st, string dish)
        {
            if (string.IsNullOrWhiteSpace(template)) template = LinuxSettings.DefaultSigReport;
            string margin = string.IsNullOrWhiteSpace(st.Margin) ? "—" : "D" + st.Margin.Trim();
            string mer = string.IsNullOrWhiteSpace(st.Mer) ? "—" : st.Mer.Trim() + " dB";
            string freq = st.FrequencyKHz > 0 ? (st.FrequencyKHz / 1000.0).ToString("0.000", CultureInfo.InvariantCulture) : "—";
            string report = template
                .Replace("{SN}", (st.Service ?? "").Trim())
                .Replace("{SP}", (st.Provider ?? "").Trim())
                .Replace("{DBM}", margin)
                .Replace("{MER}", mer)
                .Replace("{SR}", st.SymbolRate > 0 ? st.SymbolRate.ToString(CultureInfo.InvariantCulture) : "—")
                .Replace("{FREQ}", freq)
                .Replace("{MODCOD}", ModcodText(st))
                .Replace("{CODEC}", ReceiverPanel.ShortCodec(st).Length > 0 ? ReceiverPanel.ShortCodec(st) : "—")      // "H.265/AAC"
                .Replace("{VCODEC}", ReceiverPanel.Short(st.VideoType).Length > 0 ? ReceiverPanel.Short(st.VideoType) : "—")
                .Replace("{ACODEC}", ReceiverPanel.Short(st.AudioType).Length > 0 ? ReceiverPanel.Short(st.AudioType) : "—")
                .Replace("{TSERR}", st.TsErrors >= 0 ? st.TsErrors.ToString(CultureInfo.InvariantCulture) : "—");
            string d = FormatDish(dish);
            if (report.Contains("{DISH}")) report = report.Replace("{DISH}", d);
            else if (d.Length > 0) report = report.TrimEnd() + " - Dish: " + d;
            return report;
        }

        /// <summary>"QPSK 2/3"; DVB-S (no MODCOD) is QPSK.</summary>
        public static string ModcodText(ReceiverStatus st)
        {
            string m = (st.Modcod ?? "").Trim();
            if (m.Length > 0) return m;
            return st.ScanState == 3 ? "QPSK" : "—";     // 3 = locked DVB-S
        }

        /// <summary>"1.2" -> "1.2m"; text with its own unit is kept as typed.</summary>
        public static string FormatDish(string dish)
        {
            if (string.IsNullOrWhiteSpace(dish)) return "";
            dish = dish.Trim();
            double m;
            return double.TryParse(dish.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out m) ? dish + "m" : dish;
        }

        private async Task SignalReport(int rx)
        {
            var st = _status(rx);
            if (st == null || !st.Locked)
            {
                AddLine("", "", "RX " + (char)('A' + rx) + " is not locked: no signal report.");
                return;
            }
            _settings.ChatDish = (_dish.Text ?? "").Trim();
            string report = BuildReport(_settings.ChatSigReport, st, _settings.ChatDish);
            _message.Text = report;
            try { if (Clipboard != null) await Clipboard.SetTextAsync(report); } catch { }
        }

        // ------------------------------------------------------------ window

        protected override void OnClosing(WindowClosingEventArgs e)
        {
            if (WindowState == WindowState.Normal) { _settings.ChatWidth = (int)Width; _settings.ChatHeight = (int)Height; }
            _settings.ChatDish = (_dish.Text ?? "").Trim();
            if (!_closingForReal)
            {
                // Keep the connection and transcript: just hide.
                e.Cancel = true;
                Hide();
            }
            base.OnClosing(e);
        }

        /// <summary>OpenTuner is closing: disconnect and close.</summary>
        public void Shutdown()
        {
            _closingForReal = true;
            try { _client?.DisconnectAsync(); } catch { }
            try { _client?.Dispose(); } catch { }
            Close();
        }

        /// <summary>Screenshots: sample transcript without a connection.</summary>
        public void Demo()
        {
            _myNick = "M0CKE";
            _nick.Text = "M0CKE";
            SetConnected(true);
            Title = "QO-100 Wideband Chat - Viewers: 87";
            _users.ItemsSource = new List<string> { "G1BVI", "G4EWJ", "M0CKE", "M0DTS", "ZR6TG" };
            AddLine("10:41", "G4EWJ", "Good signal from A71A on 10491.5 this morning");
            AddLine("10:42", "ZR6TG", "Nice, 9.9 dB MER here");
            AddLine("10:43", "M0CKE", "SigReport: A71A/QARS - D5.2 - (9.9 dB) - 1500 - 10491.500 - Dish: 1.2m");
            AddLine("10:44", "G1BVI", "@M0CKE 4 screens working well on the Linux build");
        }
    }
}
