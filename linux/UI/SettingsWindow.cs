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
        private readonly TextBox _host, _port, _localIp, _media;
        private readonly ComboBox _receivers, _player;
        private readonly CheckBox _discover, _rememberMute, _autoConnect;

        public SettingsWindow(LinuxSettings settings)
        {
            _s = settings;
            Title = "OpenTuner (M0CKE) - Settings";
            Icon = LTheme.AppIcon();
            Width = 620; Height = 560;
            CanResize = false;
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
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            buttons.Children.Add(cancel);
            buttons.Children.Add(save);

            var stack = new StackPanel { Spacing = 10 };
            stack.Children.Add(Section("RECEIVER  (PicoTuner / WinterHill over IP)"));
            stack.Children.Add(LTheme.Card(receiver.Grid));
            stack.Children.Add(Section("APPLICATION"));
            stack.Children.Add(LTheme.Card(app.Grid));
            stack.Children.Add(note);
            stack.Children.Add(buttons);
            Content = new ScrollViewer { Content = stack, Padding = new Thickness(16) };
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
                _port.Focus();
                return false;
            }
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
