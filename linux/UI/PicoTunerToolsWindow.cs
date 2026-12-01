using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OpenTuner.Linux.Core;

namespace OpenTuner.Linux.UI
{
    /// <summary>
    /// PicoTuner (WH firmware) tools, as the Windows broadcast listener: lists
    /// every PicoTuner heard on UDP 9997 with its address and UDP base port,
    /// changes the base port (bip=), resets, reboots or enters BOOTSEL, and
    /// assigns a unit to PicoTuner 1 (RX A/B) or 2 (RX C/D) in Settings.
    /// It uses the app's own 9997 listener, so nothing else binds that port.
    /// </summary>
    public sealed class PicoTunerToolsWindow : Window
    {
        private readonly PicoTunerIp _pico;
        private readonly Func<int, int> _configuredPort;            // unit -> base port now in Settings
        private readonly Action<int, string, int> _assign;           // unit, address, base port
        private readonly ComboBox _devices;
        private readonly TextBlock _address, _basePort, _status;
        private readonly TextBox _newPort;
        private readonly Button _reset, _reboot, _bootsel, _change, _use1, _use2;
        private readonly ListBox _log;
        private readonly DispatcherTimer _refresh;
        private List<DetectedPicoTuner> _list = new List<DetectedPicoTuner>();

        public PicoTunerToolsWindow(PicoTunerIp pico, Func<int, int> configuredPort, Action<int, string, int> assign)
        {
            _pico = pico;
            _configuredPort = configuredPort;
            _assign = assign;
            Title = "OpenTuner (M0CKE) - PicoTuner tools";
            Icon = LTheme.AppIcon();
            Width = 720; Height = 600;
            MinWidth = 560; MinHeight = 420;
            Background = LTheme.B(LTheme.Bg);
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var intro = LTheme.Label("PicoTuners running the WH (Winter Hill) firmware broadcast on UDP 9997 every few seconds. " +
                "Each one needs its own UDP base port: even, ending 00 to 14, and at least 100 apart (for example 9900 and 10000).", 12);
            intro.TextWrapping = TextWrapping.Wrap;

            var grid = new LTheme.FieldGrid(170);
            _devices = LTheme.Combo();
            _devices.SelectionChanged += (s, e) => ShowSelected(true);
            grid.Add("PicoTuner", _devices);
            _address = LTheme.Label("—", 13, true);
            grid.Add("IP address", _address);
            _basePort = LTheme.Label("—", 13, true);
            grid.Add("UDP base port", _basePort);

            _newPort = LTheme.TextBox(); _newPort.Width = 110; _newPort.HorizontalAlignment = HorizontalAlignment.Left;
            _change = LTheme.Button("SET BASE PORT"); _change.Width = 140; _change.Height = 30;
            _change.Click += async (s, e) => await ChangeBasePort();
            var portRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            portRow.Children.Add(_newPort); portRow.Children.Add(_change);
            grid.Add("New base port", portRow);

            _use1 = LTheme.Button("USE AS PICOTUNER 1  (RX A / B)"); _use1.Height = 30;
            _use2 = LTheme.Button("USE AS PICOTUNER 2  (RX C / D)"); _use2.Height = 30;
            _use1.Click += (s, e) => Assign(0);
            _use2.Click += (s, e) => Assign(1);
            var useRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            useRow.Children.Add(_use1); useRow.Children.Add(_use2);
            grid.Add("Settings", useRow);

            _reset = LTheme.Button("RESET"); _reboot = LTheme.Button("REBOOT"); _bootsel = LTheme.Button("BOOTSEL (firmware update)");
            foreach (var b in new[] { _reset, _reboot, _bootsel }) b.Height = 30;
            _reset.Click += (s, e) => Send("[to@wh] reset=147", "Reset sent");
            _reboot.Click += async (s, e) => { if (await Confirm("Reboot this PicoTuner?")) Send("[to@wh] reboot=258", "Reboot sent"); };
            _bootsel.Click += async (s, e) =>
            {
                if (await Confirm("Put this PicoTuner into BOOTSEL mode?\n\nIt appears as a USB drive (RPI-RP2) for a firmware update " +
                    "and stops receiving until new firmware is copied or it is power cycled."))
                    Send("[to@wh] bootsel=369", "BOOTSEL sent");
            };
            var cmdRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            cmdRow.Children.Add(_reset); cmdRow.Children.Add(_reboot); cmdRow.Children.Add(_bootsel);
            grid.Add("Commands", cmdRow);

            _status = LTheme.Label("", 12, true, LTheme.Accent);
            _status.TextWrapping = TextWrapping.Wrap;

            _log = new ListBox
            {
                Background = LTheme.B(Color.FromRgb(7, 19, 31)),
                Foreground = LTheme.B(LTheme.Muted),
                FontFamily = new FontFamily("monospace"),
                FontSize = 11
            };

            var close = LTheme.Button("CLOSE", true); close.Width = 110; close.Height = 34;
            close.Click += (s, e) => Close();
            var footer = new DockPanel { Margin = new Thickness(16, 8, 16, 14) };
            close.HorizontalAlignment = HorizontalAlignment.Right;
            footer.Children.Add(close);
            DockPanel.SetDock(footer, Dock.Bottom);

            var top = new StackPanel { Spacing = 10, Margin = new Thickness(16, 14, 16, 8) };
            top.Children.Add(intro);
            top.Children.Add(LTheme.Card(grid.Grid));
            top.Children.Add(_status);
            top.Children.Add(LTheme.Label("BROADCASTS (UDP 9997)", 12, true, LTheme.Muted));
            DockPanel.SetDock(top, Dock.Top);

            var logBorder = new Border { Child = _log, Margin = new Thickness(16, 0, 16, 0), BorderBrush = LTheme.B(LTheme.Border), BorderThickness = new Thickness(1) };
            var root = new DockPanel();
            root.Children.Add(footer);
            root.Children.Add(top);
            root.Children.Add(logBorder);
            Content = root;

            _pico.StartDiscovery();
            _pico.Broadcast += OnBroadcast;
            Closed += (s, e) => { _pico.Broadcast -= OnBroadcast; _refresh.Stop(); };
            _refresh = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _refresh.Tick += (s, e) => RefreshDevices();
            _refresh.Start();
            RefreshDevices();
            if (_list.Count == 0) _status.Text = "Waiting for a PicoTuner broadcast…  (check it is powered, on the network, and UDP 9997 is open)";
        }

        private void OnBroadcast(string ip, int basePort, string text)
        {
            Dispatcher.UIThread.Post(() =>
            {
                string time = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                foreach (string raw in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    _log.Items.Add(time + "  [" + ip + "]  " + raw.Trim());
                    if (_log.Items.Count > 600) _log.Items.RemoveAt(0);
                }
                _log.ScrollIntoView(_log.Items.Count - 1);
                RefreshDevices();
            });
        }

        private DetectedPicoTuner Selected => _devices.SelectedIndex >= 0 && _devices.SelectedIndex < _list.Count ? _list[_devices.SelectedIndex] : null;

        private string Describe(DetectedPicoTuner d)
        {
            string role = "";
            if (d.BasePort > 0 && d.BasePort == _configuredPort(0)) role = "  →  PicoTuner 1 (RX A/B)";
            else if (d.BasePort > 0 && d.BasePort == _configuredPort(1)) role = "  →  PicoTuner 2 (RX C/D)";
            bool stale = (DateTime.UtcNow - d.LastSeenUtc).TotalSeconds > 20;
            return d.Address + "  (UDP " + (d.BasePort > 0 ? d.BasePort.ToString(CultureInfo.InvariantCulture) : "?") + ")" + role + (stale ? "  — not heard recently" : "");
        }

        private void RefreshDevices()
        {
            string keep = Selected?.Address;
            _list = _pico.DetectedDevices();
            var items = new List<string>();
            int select = _list.Count > 0 ? 0 : -1;
            for (int i = 0; i < _list.Count; i++)
            {
                items.Add(Describe(_list[i]));
                if (_list[i].Address == keep) select = i;
            }
            bool same = _devices.ItemCount == items.Count;
            for (int i = 0; same && i < items.Count; i++) same = (string)_devices.Items[i] == items[i];
            if (!same)
            {
                _devices.Items.Clear();
                foreach (var t in items) _devices.Items.Add(t);
                _devices.SelectedIndex = select;
                if (_list.Count > 0 && _status.Text.StartsWith("Waiting", StringComparison.Ordinal)) _status.Text = "";
            }
            ShowSelected(false);
        }

        private void ShowSelected(bool fillEditor)
        {
            var d = Selected;
            _address.Text = d == null ? "—" : d.Address;
            _basePort.Text = d == null ? "—" : d.BasePort > 0 ? d.BasePort.ToString(CultureInfo.InvariantCulture) : "not in the broadcast";
            bool ready = d != null && d.BasePort > 0;
            _reset.IsEnabled = _reboot.IsEnabled = _bootsel.IsEnabled = _change.IsEnabled = _use1.IsEnabled = _use2.IsEnabled = ready;
            if (ready && (fillEditor || string.IsNullOrWhiteSpace(_newPort.Text)))
                _newPort.Text = d.BasePort.ToString(CultureInfo.InvariantCulture);
        }

        private void Send(string command, string done)
        {
            var d = Selected;
            if (d == null || d.BasePort <= 0) return;
            _status.Text = _pico.SendControl(d.Address, d.BasePort, command)
                ? done + " to " + d.Address + " (UDP " + ((d.BasePort / 100) * 100 + 20) + ")."
                : "Could not send to " + d.Address + " — see the log.";
        }

        private async Task ChangeBasePort()
        {
            var d = Selected;
            if (d == null || d.BasePort <= 0) return;
            int port;
            if (!int.TryParse((_newPort.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out port) || !PicoTunerIp.ValidPicoBasePort(port))
            {
                _status.Text = "Enter an even base port ending in 00 to 14, for example 9900 or 10000.";
                return;
            }
            if (port == d.BasePort) { _status.Text = "That is already its base port."; return; }
            foreach (var other in _list)
            {
                if (other.Address == d.Address || other.BasePort <= 0) continue;
                if (Math.Abs(other.BasePort - port) < 100)
                {
                    _status.Text = "UDP " + port + " overlaps the PicoTuner at " + other.Address + " (UDP " + other.BasePort + "). Keep them at least 100 apart.";
                    return;
                }
            }
            if (!await Confirm("Change the base port of " + d.Address + " from " + d.BasePort + " to " + port + "?\n\n" +
                "Then use \"Use as PicoTuner 1 / 2\" so Settings match.")) return;
            Send("[to@wh] bip=" + port.ToString(CultureInfo.InvariantCulture), "Base port " + port + " sent");
            _status.Text += "  Its next broadcast should show the new port.";
        }

        private void Assign(int unit)
        {
            var d = Selected;
            if (d == null || d.BasePort <= 0) return;
            int otherPort = _configuredPort(1 - unit);
            if (unit == 1 && Math.Abs(otherPort - d.BasePort) < 100)
            {
                _status.Text = "PicoTuner 1 is set to UDP " + otherPort + ". Give this unit a base port at least 100 away first (for example " +
                    (otherPort + 100) + "), then assign it.";
                return;
            }
            _assign(unit, d.Address, d.BasePort);
            _status.Text = d.Address + " (UDP " + d.BasePort + ") set as PicoTuner " + (unit + 1) + (unit == 1 ? " for RX C / D" : " for RX A / B") +
                ". Press SAVE in Settings to keep it.";
            RefreshDevices();
        }

        private async Task<bool> Confirm(string text)
        {
            var dlg = new Window
            {
                Title = "PicoTuner tools",
                Width = 460, SizeToContent = SizeToContent.Height, CanResize = false,
                Background = LTheme.B(LTheme.Bg),
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var msg = LTheme.Label(text, 13);
            msg.TextWrapping = TextWrapping.Wrap;
            var yes = LTheme.Button("YES", true); yes.Width = 100; yes.Height = 32;
            var no = LTheme.Button("NO"); no.Width = 100; no.Height = 32;
            yes.Click += (s, e) => dlg.Close(true);
            no.Click += (s, e) => dlg.Close(false);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(no); buttons.Children.Add(yes);
            var stack = new StackPanel { Spacing = 16, Margin = new Thickness(18) };
            stack.Children.Add(msg); stack.Children.Add(buttons);
            dlg.Content = stack;
            return await dlg.ShowDialog<bool>(this);
        }

        /// <summary>Screenshot helper: show two detected units.</summary>
        public void Demo()
        {
            foreach (var t in new[] { "192.168.1.91", "192.168.1.92" })
                _pico.InjectBroadcast(t,
                    "PicoTuner WH\nIP address: " + t + "\nBase IP port " + (t.EndsWith("1", StringComparison.Ordinal) ? 9900 : 10000));
        }
    }
}
