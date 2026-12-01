using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OpenTuner.Linux.Core;

namespace OpenTuner.Linux.UI
{
    /// <summary>Receiver, player and app settings. Returns true when saved.</summary>
    public sealed class SettingsWindow : Window
    {
        private readonly LinuxSettings _s;
        private readonly TextBox _host, _port, _localIp, _media, _host2, _port2;
        private readonly TextBlock _error;
        private readonly ComboBox _receivers, _player;
        private readonly CheckBox _discover, _rememberMute, _autoConnect, _second;
        private readonly PicoTunerIp _pico;

        public SettingsWindow(LinuxSettings settings, PicoTunerIp pico = null)
        {
            _s = settings;
            _pico = pico;
            Title = "OpenTuner (M0CKE) - Settings";
            Icon = LTheme.AppIcon();
            Width = 660; Height = 760;
            MinWidth = 560; MinHeight = 400;
            // Never taller than the screen: SAVE / CANCEL are pinned at the bottom either way.
            Opened += (s, e) =>
            {
                var screen = Screens?.ScreenFromWindow(this) ?? Screens?.Primary;
                if (screen == null) return;
                double h = screen.WorkingArea.Height / screen.Scaling - 60;
                if (Height > h) { Height = Math.Max(MinHeight, h); Position = new PixelPoint(Position.X, screen.WorkingArea.Y + 10); }
            };
            Background = LTheme.B(LTheme.Bg);
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var receiver = new LTheme.FieldGrid(220);
            _host = LTheme.TextBox(); _host.Text = _s.Host;
            receiver.Add("PicoTuner / WinterHill address", _host);
            _discover = LTheme.Check("Find the PicoTuner automatically (UDP 9997 broadcasts)");
            _discover.IsChecked = _s.AutoDiscover;
            receiver.Add("", _discover);
            _port = LTheme.TextBox(); _port.Text = _s.BasePort.ToString(CultureInfo.InvariantCulture);
            receiver.Add("UDP base port", _port);
            _receivers = LTheme.Combo();
            _receivers.Items.Add("1"); _receivers.Items.Add("2");
            _receivers.SelectedIndex = _s.Receivers == 1 ? 0 : 1;
            receiver.Add("Receivers", _receivers);
            _localIp = LTheme.TextBox(); _localIp.Text = _s.LocalIp;
            _localIp.Watermark = "automatic: " + string.Join(", ", PicoTunerIp.LocalAddresses(_s.Host));
            receiver.Add("This PC's address (for the TS)", _localIp);

            // ---- second PicoTuner (Winter Hill mode): RX C and D
            var second = new LTheme.FieldGrid(220);
            _second = LTheme.Check("Use a second PicoTuner for RX C and D (4 receivers)");
            _second.IsChecked = _s.SecondPicoTuner;
            second.Add("", _second);
            _host2 = LTheme.TextBox(); _host2.Text = _s.SecondHost;
            _host2.Watermark = "e.g. 192.168.1.92 (found automatically if blank)";
            second.Add("Second PicoTuner address", _host2);
            _port2 = LTheme.TextBox(); _port2.Text = _s.SecondBasePort.ToString(CultureInfo.InvariantCulture);
            second.Add("Second UDP base port", _port2);
            var secondNote = LTheme.Label("Set the second PicoTuner's own base port to match (default 10000); it must be at least 100 " +
                "away from the first. Firewall: sudo ufw allow 10001,10041:10042/udp", 11);
            secondNote.TextWrapping = TextWrapping.Wrap;
            secondNote.MaxWidth = 370;
            second.Add("", secondNote, 46);
            var tools = LTheme.Button("PICOTUNER TOOLS…  (find units, set base port)"); tools.Height = 30;
            tools.HorizontalAlignment = HorizontalAlignment.Left;
            tools.IsEnabled = _pico != null;
            tools.Click += async (s, e) =>
            {
                var w = new PicoTunerToolsWindow(_pico, unit => CurrentPort(unit), (unit, ip, port) =>
                {
                    if (unit == 0)
                    {
                        _host.Text = ip;
                        _port.Text = port.ToString(CultureInfo.InvariantCulture);
                    }
                    else
                    {
                        _second.IsChecked = true;
                        _host2.Text = ip;
                        _port2.Text = port.ToString(CultureInfo.InvariantCulture);
                    }
                    _error.Text = "";
                });
                await w.ShowDialog(this);
            };
            second.Add("", tools, 40);
            void SyncSecond()
            {
                bool on = _second.IsChecked == true;
                _host2.IsEnabled = _port2.IsEnabled = on;
                _receivers.IsEnabled = !on;
                if (on) _receivers.SelectedIndex = 1;
            }
            _second.IsCheckedChanged += (s, e) => SyncSecond();
            SyncSecond();

            var app = new LTheme.FieldGrid(220);
            _player = LTheme.Combo();
            _player.Items.Add("VLC");
            _player.Items.Add("MPV (H.264 / H.265 / H.266)");
            _player.SelectedIndex = _s.Player == "MPV" ? 1 : 0;
            app.Add("Video player", _player);
            _rememberMute = LTheme.Check("Remember MUTE when OpenTuner is closed");
            _rememberMute.IsChecked = _s.RememberMute;
            app.Add("", _rememberMute);
            _autoConnect = LTheme.Check("Connect when OpenTuner starts");
            _autoConnect.IsChecked = _s.AutoConnect;
            app.Add("", _autoConnect);
            _media = LTheme.TextBox(); _media.Text = _s.MediaPath;
            _media.Watermark = "~/Pictures/OpenTuner";
            app.Add("Snapshots folder", _media);

            var note = LTheme.Label("Video needs VLC (sudo apt install vlc) or MPV (sudo apt install libmpv2) installed. " +
                "Settings are saved in " + LinuxSettings.FilePath + ".", 11.5);
            note.Margin = new Thickness(0, 10, 0, 0);

            var save = LTheme.Button("SAVE", true); save.Width = 110; save.Height = 34;
            var cancel = LTheme.Button("CANCEL"); cancel.Width = 110; cancel.Height = 34;
            save.Click += (s, e) => { if (Apply()) Close(true); };
            cancel.Click += (s, e) => Close(false);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(cancel);
            buttons.Children.Add(save);

            var stack = new StackPanel { Spacing = 10 };
            stack.Children.Add(Section("RECEIVER  (PicoTuner / WinterHill over IP)"));
            stack.Children.Add(LTheme.Card(receiver.Grid));
            stack.Children.Add(Section("SECOND PICOTUNER  (Winter Hill mode, RX C / D)"));
            stack.Children.Add(LTheme.Card(second.Grid));
            stack.Children.Add(Section("APPLICATION"));
            stack.Children.Add(LTheme.Card(app.Grid));
            stack.Children.Add(note);
            _error = LTheme.Label("", 12, true, LTheme.Red);
            _error.TextWrapping = TextWrapping.Wrap;
            var footer = new Border
            {
                Background = LTheme.B(LTheme.Surface),
                BorderBrush = LTheme.B(LTheme.Border),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(16, 10),
                Child = new DockPanel { Children = { buttons, _error } }
            };
            DockPanel.SetDock(buttons, Dock.Right);
            _error.VerticalAlignment = VerticalAlignment.Center;
            _error.Margin = new Thickness(0, 0, 12, 0);
            DockPanel.SetDock(footer, Dock.Bottom);
            var root = new DockPanel();
            root.Children.Add(footer);
            root.Children.Add(new ScrollViewer { Content = stack, Padding = new Thickness(16), HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
            Content = root;
        }

        private int CurrentPort(int unit)
        {
            int p;
            var box = unit == 0 ? _port : _port2;
            if (unit == 1 && _second.IsChecked != true) return -1000;
            return int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out p) ? p : -1000;
        }

        private static TextBlock Section(string text)
        {
            return new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = LTheme.B(LTheme.Muted), Margin = new Thickness(2, 4, 0, 0) };
        }

        private bool Apply()
        {
            int port;
            if (!int.TryParse(_port.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out port) || port < 1024 || port > 65000)
            {
                _error.Text = "The UDP base port must be a number between 1024 and 65000.";
                _port.Focus();
                return false;
            }
            bool dual = _second.IsChecked == true;
            int port2 = _s.SecondBasePort;
            string host2 = (_host2.Text ?? "").Trim();
            if (dual)
            {
                if (!int.TryParse(_port2.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out port2) || port2 < 1024 || port2 > 65000)
                {
                    _error.Text = "The second base port must be a number between 1024 and 65000.";
                    _port2.Focus();
                    return false;
                }
                if (!LinuxSettings.BasePortsCompatible(port, port2))
                {
                    _error.Text = "The two base ports must be at least 100 apart (for example 9900 and 10000).";
                    _port2.Focus();
                    return false;
                }
                System.Net.IPAddress ip;
                if (host2.Length > 0 && !System.Net.IPAddress.TryParse(host2, out ip))
                {
                    _error.Text = "The second PicoTuner address must be an IP address (or blank to find it automatically).";
                    _host2.Focus();
                    return false;
                }
                if (host2.Length > 0 && host2 == (_host.Text ?? "").Trim())
                {
                    _error.Text = "The second PicoTuner needs a different address from the first.";
                    _host2.Focus();
                    return false;
                }
            }
            _s.SecondPicoTuner = dual;
            _s.SecondHost = host2;
            _s.SecondBasePort = port2;
            _s.Host = (_host.Text ?? "").Trim();
            _s.AutoDiscover = _discover.IsChecked == true;
            _s.BasePort = port;
            _s.Receivers = _receivers.SelectedIndex == 0 ? 1 : 2;
            _s.LocalIp = (_localIp.Text ?? "").Trim();
            _s.Player = _player.SelectedIndex == 1 ? "MPV" : "VLC";
            _s.RememberMute = _rememberMute.IsChecked == true;
            _s.AutoConnect = _autoConnect.IsChecked == true;
            _s.MediaPath = (_media.Text ?? "").Trim();
            return true;
        }
    }
}
